using System.Net.Http.Json;
using System.Text.Json;

namespace AudioLan;

public record PeersResp(AudioState Local, List<PeerView> Paired, List<Found> Found, List<ListenState>? Listening, List<Found>? BtFound = null);

// Cliente del propio agente local (la ventana habla con el agente por HTTP en localhost).
public class ApiClient
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public int Port { get; }
    public ApiClient(int port, string token)
    {
        Port = port;
        http.BaseAddress = new Uri($"http://127.0.0.1:{port}");
        http.DefaultRequestHeaders.Add("X-Token", token);
    }

    static string Base(string? host) => host is null ? "/api" : "/api/remote/" + Uri.EscapeDataString(host);

    public async Task<PeersResp?> PeersAsync()
    {
        try { return await http.GetFromJsonAsync<PeersResp>("/api/peers", Web); }
        catch { return null; }
    }

    public async Task PostAsync(string? host, string path, object? body = null)
    {
        try { (await http.PostAsJsonAsync($"{Base(host)}/{path}", body ?? new { }, Web)).Dispose(); }
        catch { }
    }

    public async Task<(bool Ok, string Msg)> AddAsync(string url, string token)
    {
        try
        {
            using var r = await http.PostAsJsonAsync("/api/peers", new { url, token }, Web);
            return r.IsSuccessStatusCode ? (true, "") : (false, (await r.Content.ReadAsStringAsync()).Trim('"'));
        }
        catch (Exception e) { return (false, e.Message); }
    }

    public async Task ListenAsync(string host) => await PostAsync(null, "listen", new { host });
    public async Task StopListenAsync(string? host = null) => await PostAsync(null, "listen/stop", new { host });

    public async Task<AudioState?> StateAsync(string? host)
    {
        try { return await http.GetFromJsonAsync<AudioState>($"{Base(host)}/state", Web); } catch { return null; }
    }

    public async Task<AudioSettings?> GetSettingsAsync(string? host = null)
    {
        try { return await http.GetFromJsonAsync<AudioSettings>($"{Base(host)}/settings", Web); } catch { return null; }
    }

    public async Task SetSettingsAsync(AudioSettings s, string? host = null)
    {
        try { (await http.PostAsJsonAsync($"{Base(host)}/settings", s, Web)).Dispose(); } catch { }
    }

    public async Task<List<AppSession>?> AppsAsync(string? host)
    {
        try { return await http.GetFromJsonAsync<List<AppSession>>($"{Base(host)}/apps", Web); } catch { return null; }
    }

    public async Task<UpdateInfo?> CheckUpdateAsync()
    {
        try { return await http.GetFromJsonAsync<UpdateInfo>("/api/update/check", Web); } catch { return null; }
    }

    public async Task<(bool Ok, string Msg)> ApplyUpdateAsync(string host)
    {
        try
        {
            using var slow = new HttpClient { Timeout = TimeSpan.FromMinutes(11), BaseAddress = http.BaseAddress };
            slow.DefaultRequestHeaders.Add("X-Token", http.DefaultRequestHeaders.GetValues("X-Token").First());
            using var r = await slow.PostAsJsonAsync("/api/update/apply", new { host }, Web);
            return r.IsSuccessStatusCode ? (true, "") : (false, (await r.Content.ReadAsStringAsync()).Trim('"'));
        }
        catch (Exception e) { return (false, e.Message); }
    }

    public async Task RemoveAsync(string host)
    {
        try { (await http.DeleteAsync("/api/peers/" + Uri.EscapeDataString(host))).Dispose(); } catch { }
    }
}
