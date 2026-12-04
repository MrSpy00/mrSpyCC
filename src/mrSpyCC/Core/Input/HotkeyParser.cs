using System;
using System.Windows.Input;

namespace mrSpyCC.Core.Input;

/// <summary>
/// "Ctrl+Alt+L" biçimindeki metinleri WPF ModifierKeys + Key çiftine çevirir.
/// </summary>
public static class HotkeyParser
{
    public static bool TryParse(string? text, out ModifierKeys modifiers, out Key key)
    {
        modifiers = ModifierKeys.None;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string[] parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= ModifierKeys.Control;
                    continue;
                case "alt":
                    modifiers |= ModifierKeys.Alt;
                    continue;
                case "shift":
                    modifiers |= ModifierKeys.Shift;
                    continue;
                case "win":
                case "windows":
                    modifiers |= ModifierKeys.Windows;
                    continue;
            }

            // Asıl tuş her zaman son sırada olmalı
            if (i != parts.Length - 1) return false;
            if (!TryParseKey(part, out key)) return false;
        }

        return key != Key.None;
    }

    private static bool TryParseKey(string token, out Key key)
    {
        key = Key.None;

        if (token.Length == 1 && char.IsDigit(token[0]))
        {
            key = Key.D0 + (token[0] - '0');
            return true;
        }

        // Enum.TryParse sayısal dizeleri de kabul ettiği için harf ile başlamalı
        if (token.Length == 0 || !char.IsLetter(token[0])) return false;
        if (!Enum.TryParse(token, ignoreCase: true, out key)) return false;

        // Saf değiştirici tuşlar kısayol olarak kullanılamaz
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
            or Key.None or Key.System)
        {
            key = Key.None;
            return false;
        }

        return true;
    }

    public static string Format(ModifierKeys modifiers, Key key)
    {
        var parts = new System.Text.StringBuilder();
        if ((modifiers & ModifierKeys.Control) != 0) parts.Append("Ctrl+");
        if ((modifiers & ModifierKeys.Alt) != 0) parts.Append("Alt+");
        if ((modifiers & ModifierKeys.Shift) != 0) parts.Append("Shift+");
        if ((modifiers & ModifierKeys.Windows) != 0) parts.Append("Win+");

        if (key is >= Key.D0 and <= Key.D9)
        {
            parts.Append((char)('0' + (key - Key.D0)));
        }
        else
        {
            parts.Append(key.ToString());
        }

        return parts.ToString();
    }

    public static bool IsModifierOnly(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or
        Key.System or Key.None;
}
