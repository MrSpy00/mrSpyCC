using System;
using System.Collections.Generic;

namespace mrSpyCC.Core.Input;

/// <summary>
/// Global kısayol eylem kimlikleri, etiketleri ve fabrika varsayılanları.
/// </summary>
public static class HotkeyActions
{
    public const string ToggleLights = "toggle_lights";
    public const string BrightnessUp = "brightness_up";
    public const string BrightnessDown = "brightness_down";
    public const string NextEffect = "next_effect";
    public const string PrevEffect = "prev_effect";

    public static readonly (string Id, string Label, string Default)[] All =
    [
        (ToggleLights,   "Işıkları Aç / Kapat",        "Ctrl+Alt+L"),
        (BrightnessUp,   "Parlaklığı Artır (+10%)",    "Ctrl+Alt+Up"),
        (BrightnessDown, "Parlaklığı Azalt (-10%)",    "Ctrl+Alt+Down"),
        (NextEffect,     "Sonraki Efekti Seç",         "Ctrl+Alt+Right"),
        (PrevEffect,     "Önceki Efekti Seç",          "Ctrl+Alt+Left"),
    ];

    public static string LabelFor(string actionId)
    {
        foreach (var entry in All)
        {
            if (entry.Id.Equals(actionId, StringComparison.OrdinalIgnoreCase))
                return entry.Label;
        }
        return actionId;
    }

    public static Dictionary<string, string> CreateDefaults()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in All)
        {
            map[entry.Id] = entry.Default;
        }
        return map;
    }
}
