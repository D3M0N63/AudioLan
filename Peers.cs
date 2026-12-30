using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AudioLan;

public record Peer(string Host, string Url, string Token, string? Bt = null);   // Bt: dirección Bluetooth si el equipo se vinculó por Bluetooth (Url apunta entonces al puerto local del túnel)
public record Found(string Host, string Url);

public class PeerStore
{
    readonly string file;
    readonly object gate = new();
    List<Peer> peers = new();

    public PeerStore(string dataDir)
    {
        file = Path.Combine(dataDir, "peers.json");
        if (File.Exists(file))
            peers = JsonSerializer.Deserialize<List<Peer>>(File.ReadAllText(file)) ?? new();
    }

    public List<Peer> All() { lock (gate) return peers.ToList(); }
    public Peer? Get(string host) { lock (gate) return peers.FirstOrDefault(p => p.Host.Equals(host, StringComparison.OrdinalIgnoreCase)); }

    public void Upsert(Peer p)
    {
        lock (gate)
        {
            peers.RemoveAll(x => x.Host.Equals(p.Host, StringComparison.OrdinalIgnoreCase));
            peers.Add(p);
            Save();
        }
    }

    public void Remove(string host)
    {
        lock (gate) { peers.RemoveAll(x => x.Host.Equals(host, StringComparison.OrdinalIgnoreCase)); Save(); }
    }

    // Si un PC cambia de IP (DHCP), actualiza su URL automáticamente.
    public void UpdateUrl(string host, string url)
    {
        lock (gate)
        {
            var i = peers.FindIndex(x => x.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && peers[i].Bt is null && !peers[i].IsWeb() && peers[i].Url != url) { peers[i] = peers[i] with { Url = url }; Save(); }
        }
    }

    // El puerto local del túnel Bluetooth cambia en cada arranque.
    public void SetUrl(string host, string url)
    {
        lock (gate)
        {
            var i = peers.FindIndex(x => x.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && peers[i].Url != url) { peers[i] = peers[i] with { Url = url }; Save(); }
        }
    }

    void Save() => File.WriteAllText(file, JsonSerializer.Serialize(peers));
}

public class Discovery : BackgroundService
{
    public const int UdpPort = 5056;
    readonly int httpPort;
    readonly PeerStore store;
    readonly ConcurrentDictionary<string, (string Url, DateTime Seen)> seen = new(StringComparer.OrdinalIgnoreCase);

    public Discovery(int httpPort, PeerStore store) { this.httpPort = httpPort; this.store = store; }

    public List<Found> Active() => seen
        .Where(kv => DateTime.UtcNow - kv.Value.Seen < TimeSpan.FromSeconds(15))
        .Select(kv => new Found(kv.Key, kv.Value.Url)).ToList();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, UdpPort));

        var self = Environment.MachineName;
        var hello = Encoding.UTF8.GetBytes($"AUDIOLAN1|{self}|{httpPort}");

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await udp.SendAsync(hello, new IPEndPoint(IPAddress.Broadcast, UdpPort), ct); } catch { }
                try { await Task.Delay(3000, ct); } catch { }
            }
        }, ct);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var r = await udp.ReceiveAsync(ct);
                var parts = Encoding.UTF8.GetString(r.Buffer).Split('|');
                if (parts.Length != 3 || parts[0] != "AUDIOLAN1" || !int.TryParse(parts[2], out var port)) continue;
                var host = parts[1];
                if (host.Equals(self, StringComparison.OrdinalIgnoreCase)) continue;
                var url = $"http://{r.RemoteEndPoint.Address}:{port}";
                seen[host] = (url, DateTime.UtcNow);
                store.UpdateUrl(host, url);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }
}
