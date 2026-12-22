using System.Text.Json;

namespace AudioLan;

public record AudioSettings(string Latency, double Gain, bool MuteSource = true, Dictionary<string, string>? Keys = null, bool? Unattended = null, bool? AudioServer = null, bool? HideBanner = null, bool? AllHeadphones = null);

public static class SettingsStore
{
    static string file = "";
    public static AudioSettings Current { get; private set; } = new("normal", 1.0, true);
    public static event Action? Changed;

    public static void Init(string dir)
    {
        file = Path.Combine(dir, "settings.json");
        try { if (File.Exists(file)) Current = Sanitize(JsonSerializer.Deserialize<AudioSettings>(File.ReadAllText(file)) ?? Current); } catch { }
    }

    static AudioSettings Sanitize(AudioSettings s) =>
        new(s.Latency is "low" or "normal" or "stable" ? s.Latency : "normal", Math.Clamp(s.Gain, 1.0, 3.0), s.MuteSource, s.Keys, s.Unattended, s.AudioServer, s.HideBanner, s.AllHeadphones);

    public static void Set(AudioSettings s)
    {
        s = s with { Keys = s.Keys ?? Current.Keys, Unattended = s.Unattended ?? Current.Unattended, AudioServer = s.AudioServer ?? Current.AudioServer, HideBanner = s.HideBanner ?? Current.HideBanner, AllHeadphones = s.AllHeadphones ?? Current.AllHeadphones };      // quien no envía atajos no los borra
        Current = Sanitize(s);
        try { File.WriteAllText(file, JsonSerializer.Serialize(Current)); } catch { }
        Changed?.Invoke();
    }

    // (colchón previo ms, latencia WASAPI ms, tope de acumulación ms)
    public static (int Pre, int Wasapi, int Max) Profile(string latency) => latency switch
    {
        "low" => (30, 30, 140),
        "stable" => (140, 90, 500),
        _ => (70, 50, 260)
    };
}
