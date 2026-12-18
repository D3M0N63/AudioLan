using System.Text.Json;

namespace AudioLan;

// Nombre personalizado de ESTA PC. Se publica en /api/state, así que todas las PCs y celulares vinculados la ven con ese nombre.
// El nombre real (el que anuncia en la red y con el que se vincula) no cambia.
public static class Aliases
{
    public const int MaxLength = 40;
    static string file = "";
    static string? own;
    public static event Action? Changed;

    public static string? Own => own;

    public static void Init(string dir)
    {
        file = Path.Combine(dir, "alias.txt");
        try
        {
            if (File.Exists(file)) own = Clean(File.ReadAllText(file));
            else
            {
                // 1.18.0 guardaba alias locales por equipo; si había uno para esta PC, se conserva.
                var old = Path.Combine(dir, "aliases.json");
                if (File.Exists(old) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(old)) is { } m
                    && m.FirstOrDefault(kv => kv.Key.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)).Value is { } a)
                    own = Clean(a);
                if (own is not null) File.WriteAllText(file, own);
                try { File.Delete(old); } catch { }          // solo se migra una vez
            }
        }
        catch { }
    }

    public static string? Clean(string? s)
    {
        s = (s ?? "").Trim();
        if (s.Length > MaxLength) s = s[..MaxLength].TrimEnd();
        return s.Length == 0 || s.Equals(Environment.MachineName, StringComparison.Ordinal) ? null : s;
    }

    // Vacío o igual al nombre real lo quita.
    public static void SetOwn(string? alias)
    {
        own = Clean(alias);
        try { if (own is null) File.Delete(file); else File.WriteAllText(file, own); } catch { }
        Changed?.Invoke();
    }
}
