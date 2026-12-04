using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using mrSpyCC.Core.Input;

namespace mrSpyCC.Core.Config;

public static class ConfigManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ConfigFilePath
    {
        get
        {
            // Taşınabilirlik: config HER ZAMAN uygulamanın gerçek dizininde olmalı.
            // Environment.ProcessPath, "dotnet mrSpyCC.dll" ile çalıştırıldığında dotnet.exe'yi
            // döndürür ve config'i C:\Program Files\dotnet içine yazar. Bu yüzden önce
            // gerçek assembly konumunu (AppContext.BaseDirectory) kullanırız.
            string dir = ResolvePortableDirectory();
            return Path.Combine(dir, "mrspycc_config.json");
        }
    }

    private static string ResolvePortableDirectory()
    {
        // 1. Single-file publish: exe'nin bulunduğu klasör
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath))
        {
            string processName = Path.GetFileNameWithoutExtension(processPath);
            bool isDotnetHost = processName.Equals("dotnet", StringComparison.OrdinalIgnoreCase);

            if (!isDotnetHost)
            {
                string? processDir = Path.GetDirectoryName(processPath);
                if (!string.IsNullOrEmpty(processDir) && !IsDotnetInstallDirectory(processDir))
                {
                    return processDir;
                }
            }
        }

        // 2. dotnet host veya tanınmayan konum: assembly dizini
        string baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrEmpty(baseDir) && !IsDotnetInstallDirectory(baseDir))
        {
            return baseDir;
        }

        // 3. Son çare: kullanıcı profilinde kalıcı bir klasör
        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "mrSpyCC");
        try { Directory.CreateDirectory(fallback); } catch { }
        return fallback;
    }

    private static bool IsDotnetInstallDirectory(string directory)
    {
        // dotnet kurulum/çalışma zamanı klasörlerine yazmayı engelle
        if (directory.Contains(@"\Program Files\dotnet", StringComparison.OrdinalIgnoreCase)) return true;
        if (directory.Contains(@"\Program Files (x86)\dotnet", StringComparison.OrdinalIgnoreCase)) return true;
        return File.Exists(Path.Combine(directory, "dotnet.exe"));
    }

    public static AppConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                string json = File.ReadAllText(ConfigFilePath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg != null)
                {
                    // Eski sürüm config dosyalarında bu alanlar yok → varsayılanlarla onar
                    cfg.FavoriteEffectIds ??= ["wave", "reactive", "fluid", "black_hole"];
                    if (cfg.Hotkeys == null || cfg.Hotkeys.Count == 0)
                    {
                        cfg.Hotkeys = HotkeyActions.CreateDefaults();
                    }
                    else
                    {
                        // Eksik eylem kimliklerini varsayılanla tamamla (yeni sürümde eklenen eylemler)
                        var defaults = HotkeyActions.CreateDefaults();
                        foreach (var kv in defaults)
                        {
                            if (!cfg.Hotkeys.ContainsKey(kv.Key))
                            {
                                cfg.Hotkeys[kv.Key] = kv.Value;
                            }
                        }
                    }
                    if (cfg.LastNonZeroBrightness <= 0) cfg.LastNonZeroBrightness = 100;

                    // Profil listesi boşsa varsayılan profilleri geri yükle, kullanıcı kısayollarını koru
                    if (cfg.Profiles == null || cfg.Profiles.Count == 0)
                    {
                        cfg.Profiles = CreateDefaultConfig().Profiles;
                        cfg.ActiveProfile = cfg.Profiles[0].Name;
                    }

                    return cfg;
                }
            }
        }
        catch
        {
            // Bozuk config → varsayılana dön
        }

        return CreateDefaultConfig();
    }

    public static void SaveConfig(AppConfig config)
    {
        try
        {
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(ConfigFilePath, json);
        }
        catch
        {
            // Silently ignore or log
        }
    }

    public static AppConfig CreateDefaultConfig()
    {
        return new AppConfig
        {
            ActiveProfile = "Oyun Modu",
            MinimizeToTray = true,
            AutoStartWithWindows = false,
            FavoriteEffectIds = ["wave", "reactive", "fluid", "black_hole"],
            Profiles =
            [
                new ProfileModel
                {
                    Name = "Oyun Modu",
                    EffectId = "wave",
                    Brightness = 100,
                    WaveSpeed = 1.6,
                    WaveAngle = 45.0,
                    WavePalette = 1 // Cyberpunk
                },
                new ProfileModel
                {
                    Name = "Reaktif Su Dalgası",
                    EffectId = "reactive",
                    Brightness = 100,
                    ReactiveMode = 1, // Ripple
                    ReactiveColor = "#00F0FF",
                    ReactiveDuration = 1.0
                },
                new ProfileModel
                {
                    Name = "Müzik / Visualizer",
                    EffectId = "audio_visualizer",
                    Brightness = 100,
                    VisualizerMode = 0,
                    VisualizerSensitivity = 1.8,
                    VisualizerPalette = 1
                },
                new ProfileModel
                {
                    Name = "Gece / Gizlilik",
                    EffectId = "breathing",
                    Brightness = 35,
                    BreathingSpeed = 0.6,
                    BreathingMultiColor = false,
                    BreathingColor = "#7C3AED"
                },
                new ProfileModel
                {
                    Name = "Siber Karadelik",
                    EffectId = "black_hole",
                    Brightness = 95,
                    CustomDescription = "Merkez tekillik kütleçekim çekimi ve süpernova patlama döngüsü."
                },
                new ProfileModel
                {
                    Name = "Sıvı & Plazma Deneyi",
                    EffectId = "fluid",
                    Brightness = 90,
                    CustomDescription = "Akışkanlar mekaniği, viskozite ve dalga simülasyonu."
                }
            ]
        };
    }
}
