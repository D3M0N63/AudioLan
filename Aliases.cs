using System.Text.Json;

namespace AudioLan;

// Nombres personalizados de las PCs: se guardan solo en este equipo y solo cambian cómo las ve esta app.
// El nombre real (el que anuncia la PC en la red) no se toca, así que no afecta a vinculaciones ni a otras PCs.
public static class Aliases
{
    public const int MaxLength = 40;
    static readonly object gate = new();
    static string file = "";
    static Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
    public static event Action? Changed;

    public static void Init(string dir)
    {
        file = Path.Combine(dir, "aliases.json");
        try
        {
            if (File.Exists(file))
                map = new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? new(), StringComparer.OrdinalIgnoreCase);
        }
        catch { }
    }

    // El nombre a mostrar: el alias si hay, y si no el nombre real.
    public static string Display(string host) { lock (gate) return map.TryGetValue(host, out var a) && a.Length > 0 ? a : host; }
    public static bool Has(string host) { lock (gate) return map.ContainsKey(host); }

    // Un alias vacío o igual al nombre real lo quita.
    public static void Set(string host, string? alias)
    {
        alias = (alias ?? "").Trim();
        if (alias.Length > MaxLength) alias = alias[..MaxLength];
        lock (gate)
        {
            if (alias.Length == 0 || alias.Equals(host, StringComparison.Ordinal)) map.Remove(host); else map[host] = alias;
            try { if (file.Length > 0) File.WriteAllText(file, JsonSerializer.Serialize(map)); } catch { }
        }
        Changed?.Invoke();
    }
}
