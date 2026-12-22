using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Windows.Media.Control;

namespace AudioLan;

public record MediaInfo(string? App, string? Title, string? Artist, string Status, string? Album = null, double? Position = null, double? Duration = null)
{
    // «Spotify.exe», «chrome.exe» o «Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic» -> un nombre legible.
    public static string? FriendlyApp(string? app)
    {
        if (string.IsNullOrWhiteSpace(app)) return null;
        var n = app.Split('!')[^1].Split('\\')[^1];
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        n = n.Split('_')[0]; if (n.Contains('.')) n = n.Split('.')[^1];
        if (n.Length == 0) return app;
        return n.ToLowerInvariant() switch { "zunemusic" => "Reproductor multimedia", "chrome" => "Chrome", "msedge" => "Edge", "firefox" => "Firefox", "zunevideo" => "Películas y TV", _ => char.ToUpperInvariant(n[0]) + n[1..] };
    }
}
public record AppSession(string Id, string Name, int Volume, bool Muted, bool Playing);
public record AudioState(string Host, int Volume, bool Muted, MediaInfo? Media, bool AudioServer = false, string? Alias = null);

public static class AudioControl
{
    static readonly MMDeviceEnumerator Enumerator = new();

    static MMDevice Device() => Enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

    public static (int volume, bool muted) GetVolume()
    {
        using var d = Device();
        return ((int)Math.Round(d.AudioEndpointVolume.MasterVolumeLevelScalar * 100), d.AudioEndpointVolume.Mute);
    }

    public static void SetVolume(int percent)
    {
        using var d = Device();
        d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(percent, 0, 100) / 100f;
    }

    public static void SetMute(bool muted)
    {
        using var d = Device();
        d.AudioEndpointVolume.Mute = muted;
    }

    // ---- Volumen por aplicación (mezclador de Windows) ----
    static readonly Dictionary<string, string> nameCache = new();

    static (string Key, string Name) Identify(AudioSessionControl s)
    {
        if (s.IsSystemSoundsSession) return ("system", "Sonidos del sistema");
        var pid = (int)s.GetProcessID;
        try
        {
            using var p = Process.GetProcessById(pid);
            var key = p.ProcessName.ToLowerInvariant();
            lock (nameCache)
            {
                if (!nameCache.TryGetValue(key, out var name))
                {
                    name = p.ProcessName;
                    try { var fd = p.MainModule?.FileVersionInfo.FileDescription; if (!string.IsNullOrWhiteSpace(fd)) name = fd.Trim(); } catch { }
                    nameCache[key] = name;
                }
                return (key, name);
            }
        }
        catch { return ("pid:" + pid, "Proceso " + pid); }
    }

    static IEnumerable<(AudioSessionControl S, string Key, string Name)> Sessions(MMDevice d)
    {
        var sm = d.AudioSessionManager;
        sm.RefreshSessions();
        var col = sm.Sessions;
        for (int i = 0; i < col.Count; i++)
        {
            var s = col[i];
            if (s.State == AudioSessionState.AudioSessionStateExpired) continue;
            if (!s.IsSystemSoundsSession && s.GetProcessID == 0) continue;
            var (k, n) = Identify(s);
            yield return (s, k, n);
        }
    }

    public static List<AppSession> GetApps()
    {
        using var d = Device();
        return Sessions(d).GroupBy(x => x.Key).Select(g => new AppSession(
                g.Key, g.First().Name,
                (int)Math.Round(g.Max(x => x.S.SimpleAudioVolume.Volume) * 100),
                g.All(x => x.S.SimpleAudioVolume.Mute),
                g.Any(x => x.S.State == AudioSessionState.AudioSessionStateActive)))
            .OrderByDescending(a => a.Playing).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static void SetAppVolume(string id, int percent)
    {
        using var d = Device();
        foreach (var x in Sessions(d).Where(x => x.Key == id)) x.S.SimpleAudioVolume.Volume = Math.Clamp(percent, 0, 100) / 100f;
    }

    public static void SetAppMute(string id, bool muted)
    {
        using var d = Device();
        foreach (var x in Sessions(d).Where(x => x.Key == id)) x.S.SimpleAudioVolume.Mute = muted;
    }

    static async Task<GlobalSystemMediaTransportControlsSession?> SessionAsync()
    {
        var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        return mgr.GetCurrentSession();
    }

    // El servicio multimedia de Windows a veces deja de contestar. No debe arrastrar al panel: se espera poco y, mientras la consulta
    // anterior siga colgada, no se lanza otra.
    static readonly TimeSpan MediaWait = TimeSpan.FromMilliseconds(1500);
    static Task<MediaInfo?>? mediaQuery;
    static readonly object mediaGate = new();

    public static async Task<MediaInfo?> GetMediaAsync()
    {
        Task<MediaInfo?> t;
        lock (mediaGate)
        {
            if (mediaQuery is null || mediaQuery.IsCompleted) mediaQuery = Task.Run(QueryMediaAsync);
            t = mediaQuery;
        }
        try { return await t.WaitAsync(MediaWait); }
        catch { return null; }
    }

    static async Task<MediaInfo?> QueryMediaAsync()
    {
        var s = await SessionAsync();
        if (s is null) return null;
        var props = await s.TryGetMediaPropertiesAsync();
        var status = s.GetPlaybackInfo().PlaybackStatus.ToString();
        double? pos = null, dur = null;
        try
        {
            var tl = s.GetTimelineProperties();
            var span = (tl.EndTime - tl.StartTime).TotalSeconds;
            if (span > 0 && span < 86400) { dur = Math.Round(span); pos = Math.Round(Math.Clamp((tl.Position - tl.StartTime).TotalSeconds, 0, span)); }
        }
        catch { }
        return new MediaInfo(s.SourceAppUserModelId, props.Title, props.Artist, status, string.IsNullOrWhiteSpace(props.AlbumTitle) ? null : props.AlbumTitle, pos, dur);
    }

    public static async Task<bool> MediaCommandAsync(string cmd)
    {
        try { return await Task.Run(() => SendMediaAsync(cmd)).WaitAsync(MediaWait); }
        catch { return false; }
    }

    static async Task<bool> SendMediaAsync(string cmd)
    {
        var s = await SessionAsync();
        if (s is null) return false;
        return cmd switch
        {
            "play" => await s.TryPlayAsync(),
            "pause" => await s.TryPauseAsync(),
            "toggle" => await s.TryTogglePlayPauseAsync(),
            "next" => await s.TrySkipNextAsync(),
            "prev" => await s.TrySkipPreviousAsync(),
            _ => false
        };
    }

    public static async Task<AudioState> GetStateAsync()
    {
        var (v, m) = GetVolume();
        return new AudioState(Environment.MachineName, v, m, await GetMediaAsync(), SettingsStore.Current.AudioServer == true, Aliases.Own);
    }
}
