using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace AudioLan;

// Combinaciones de teclas como texto ("Ctrl+Alt+PageUp"): formato, lectura y forma legible.
public static class HotkeyCombo
{
    public static string Format(Keys mods, Keys key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(Keys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(Keys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(Keys.Shift)) parts.Add("Shift");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    // Devuelve los modificadores de RegisterHotKey (Alt=1, Ctrl=2, Shift=4) y el código de tecla virtual.
    public static bool TryParse(string combo, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        var parts = combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        foreach (var p in parts[..^1])
        {
            switch (p.ToLowerInvariant())
            {
                case "ctrl": mods |= 2; break;
                case "alt": mods |= 1; break;
                case "shift": mods |= 4; break;
                default: return false;
            }
        }
        if (!Enum.TryParse<Keys>(parts[^1], true, out var k) || k == Keys.None) return false;
        vk = (uint)(k & Keys.KeyCode);
        return (mods & 3) != 0 && vk != 0;       // exige Ctrl o Alt para no robar teclas normales
    }

    public static string Pretty(string combo)
    {
        var parts = combo.Split('+').Select(p => p switch
        {
            "PageUp" or "Prior" => "RePág", "PageDown" or "Next" => "AvPág", "Space" => "Espacio",
            "Return" => "Enter", "Back" => "Retroceso", "Oemcomma" => ",", "OemPeriod" => ".", "Oemplus" => "+", "OemMinus" => "-",
            "Up" => "↑", "Down" => "↓", "Left" => "←", "Right" => "→",
            _ when Regex.IsMatch(p, @"^D\d$") => p[1..],
            _ => p
        });
        return string.Join(" + ", parts);
    }
}
