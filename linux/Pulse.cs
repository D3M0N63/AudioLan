using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AudioLan;

// Control del sonido y de la música con las herramientas estándar de Debian:
//   pactl (pulseaudio-utils) -> volumen, silencio y volumen por aplicación; también con PipeWire (pipewire-pulse)
//   playerctl                -> reproductores compatibles con MPRIS (Spotify, VLC, navegadores...)
public static class Pulse
{
    public static ProcessStartInfo Psi(string exe, params string[] args)
    {
        var p = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = false, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) p.ArgumentList.Add(a);
        p.Environment["LC_ALL"] = "C"; p.Environment["LANG"] = "C";       // salida sin traducir, fácil de leer
        return p;
    }

    public static string? Run(string exe, params string[] args)
    {
        try
        {
            using var p = Process.Start(Psi(exe, args));
            if (p is null) return null;
            var err = p.StandardError.ReadToEndAsync();
            var o = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(3000)) { try { p.Kill(true); } catch { } return null; }
            return p.ExitCode == 0 ? o.GetAwaiter().GetResult() : null;
        }
        catch { return null; }
    }

    // ---- Volumen general (salida predeterminada) ----
    public static (int Volume, bool Muted) GetVolume()
    {
        int v = ParseVolume(Run("pactl", "get-sink-volume", "@DEFAULT_SINK@") ?? "") ?? 0;
        bool m = ParseMute(Run("pactl", "get-sink-mute", "@DEFAULT_SINK@") ?? "");
        return (v, m);
    }

    public static void SetVolume(int percent) => Run("pactl", "set-sink-volume", "@DEFAULT_SINK@", $"{Math.Clamp(percent, 0, 100)}%");
    public static void SetMute(bool muted) => Run("pactl", "set-sink-mute", "@DEFAULT_SINK@", muted ? "1" : "0");

    // "Volume: front-left: 42598 /  65% / -11.23 dB, front-right: ..." -> 65
    public static int? ParseVolume(string text)
    {
        var m = Regex.Match(text, @"(\d+)%");
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    public static bool ParseMute(string text) => Regex.IsMatch(text, @"Mute:\s*yes", RegexOptions.IgnoreCase);

    // ---- Volumen por aplicación ----
    record SinkInput(int Index, string Key, string Name, int Volume, bool Muted, bool Playing);

    // Entrada de `pactl -f json list sink-inputs`.
    static List<SinkInput> ParseInputs(string json)
    {
        var list = new List<SinkInput>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var props = e.TryGetProperty("properties", out var pr) ? pr : default;
                string P(string k) => props.ValueKind == JsonValueKind.Object && props.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var name = P("application.name"); var bin = P("application.process.binary");
                if (name == "") name = P("media.name"); if (name == "") name = bin;
                var key = (bin != "" ? bin : name).ToLowerInvariant();
                if (key == "") continue;
                int vol = 0;
                if (e.TryGetProperty("volume", out var vv) && vv.ValueKind == JsonValueKind.Object)
                    foreach (var ch in vv.EnumerateObject())
                        if (ch.Value.TryGetProperty("value_percent", out var vp) && ParseVolume(vp.GetString() ?? "") is { } x) { vol = Math.Max(vol, x); }
                bool muted = e.TryGetProperty("mute", out var mu) && mu.ValueKind == JsonValueKind.True;
                bool corked = e.TryGetProperty("corked", out var co) && co.ValueKind == JsonValueKind.True;
                list.Add(new SinkInput(e.GetProperty("index").GetInt32(), key, name, vol, muted, !corked));
            }
        }
        catch { }
        return list;
    }

    // Una fila por programa (un programa puede tener varias entradas de sonido).
    public static List<AppSession> ParseApps(string json) =>
        ParseInputs(json).GroupBy(i => i.Key)
            .Select(g => new AppSession(g.Key, g.First().Name, g.Max(i => i.Volume), g.All(i => i.Muted), g.Any(i => i.Playing)))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public static List<AppSession> GetApps() => ParseApps(Run("pactl", "-f", "json", "list", "sink-inputs") ?? "[]");

    static IEnumerable<int> IndexesOf(string key) =>
        ParseInputs(Run("pactl", "-f", "json", "list", "sink-inputs") ?? "[]").Where(i => i.Key == key).Select(i => i.Index);

    public static void SetAppVolume(string key, int percent)
    {
        foreach (var i in IndexesOf(key)) Run("pactl", "set-sink-input-volume", i.ToString(), $"{Math.Clamp(percent, 0, 100)}%");
    }

    public static void SetAppMute(string key, bool muted)
    {
        foreach (var i in IndexesOf(key)) Run("pactl", "set-sink-input-mute", i.ToString(), muted ? "1" : "0");
    }

    // ---- Música (MPRIS) ----
    // Formato pedido a playerctl: reproductor<TAB>estado<TAB>artista<TAB>álbum<TAB>posición(µs)<TAB>duración(µs)<TAB>título
    public const string MediaFormat = "{{playerName}}\t{{status}}\t{{artist}}\t{{album}}\t{{position}}\t{{mpris:length}}\t{{title}}";

    public static MediaInfo? ParseMedia(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var p = line.TrimEnd('\r', '\n').Split('\t', 7);
        if (p.Length < 7) return null;
        var title = p[6].Trim(); var artist = p[2].Trim(); var album = p[3].Trim();
        double? dur = long.TryParse(p[5].Trim(), out var d) && d > 0 && d < 86_400_000_000L ? Math.Round(d / 1e6) : null;
        double? pos = dur is not null && long.TryParse(p[4].Trim(), out var ps) && ps >= 0 ? Math.Min(dur.Value, Math.Round(ps / 1e6)) : null;
        return new MediaInfo(Pretty(p[0]), title == "" ? null : title, artist == "" ? null : artist, p[1].Trim() is "Playing" ? "Playing" : p[1].Trim() is "Paused" ? "Paused" : "Stopped",
            album == "" ? null : album, pos, dur);
    }

    static string Pretty(string player)
    {
        var n = player.Split('.')[0];
        return n.Length == 0 ? player : char.ToUpperInvariant(n[0]) + n[1..];
    }

    public static MediaInfo? GetMedia() => ParseMedia(Run("playerctl", "metadata", "--format", MediaFormat));

    public static bool MediaCommand(string cmd)
    {
        var c = cmd switch { "play" => "play", "pause" => "pause", "toggle" => "play-pause", "next" => "next", "prev" => "previous", _ => null };
        return c is not null && Run("playerctl", c) is not null;
    }

    public static AudioState GetState()
    {
        var (v, m) = GetVolume();
        return new AudioState(Environment.MachineName, v, m, GetMedia(), SettingsStore.Current.AudioServer == true, Aliases.Own);
    }
}
