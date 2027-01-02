using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace AudioLan;

// Acceso desde otra red: el control (HTTP) ya viaja bien por un túnel HTTPS (Cloudflare Tunnel, etc.), pero el audio (5058) y el escritorio (5059)
// son TCP crudo y esos túneles solo publican HTTPS. Aquí van dentro de un WebSocket sobre el mismo túnel: /tunnel/audio y /tunnel/desktop.
// Servidor: cada WebSocket se une con el puerto local. Cliente: cada PC vinculada por una dirección https:// recibe un puerto local que reenvía por WebSocket.
public static class WebTunnel
{
    public static bool IsWeb(this Peer p) => p.Bt is null && p.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    // Un equipo por Bluetooth o por túnel tarda más que uno de la red local y recibe audio comprimido.
    public static bool IsSlow(this Peer p) => p.Bt is not null || p.IsWeb();
    public static bool IsWebUrl(string url) => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    static int PortOf(string svc) => svc switch { "audio" => AudioSender.Port, "desktop" => DesktopServer.ListenPort, _ => 0 };

    // ---------- Servidor ----------
    public static void Map(WebApplication app, string token)
    {
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
        app.Map("/tunnel/{svc}", async (HttpContext ctx, string svc) =>
        {
            var given = ctx.Request.Headers["X-Token"].FirstOrDefault() ?? ctx.Request.Query["token"].FirstOrDefault() ?? "";
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token))) { ctx.Response.StatusCode = 401; return; }
            int port = PortOf(svc);
            if (port == 0) { ctx.Response.StatusCode = 404; return; }
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            using var tcp = new TcpClient { NoDelay = true };
            // Sin colas largas entre el emisor y el túnel, ni en el socket hacia Cloudflare: lo que no cabe se nota enseguida en el emisor, que baja la calidad o salta fotogramas,
            // en vez de acumular segundos de audio o de imagen (el retraso que se vería al mover el ratón).
            tcp.ReceiveBufferSize = svc == "audio" ? 8192 : 16384;
            try { var sk = ctx.Features.Get<Microsoft.AspNetCore.Connections.Features.IConnectionSocketFeature>()?.Socket; if (sk is not null) sk.SendBufferSize = svc == "audio" ? 16384 : 65536; } catch { }
            try { await tcp.ConnectAsync(IPAddress.Loopback, port, ctx.RequestAborted); } catch { try { await ws.CloseAsync(WebSocketCloseStatus.InternalServerError, "sin servicio", CancellationToken.None); } catch { } return; }
            await Pump(ws, tcp.GetStream(), ctx.RequestAborted);
        });
    }

    // Une un WebSocket con un flujo TCP hasta que uno de los dos se cierre.
    static async Task Pump(WebSocket ws, NetworkStream ns, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var a = Task.Run(async () =>
        {
            var buf = new byte[16 * 1024];
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var r = await ws.ReceiveAsync(buf, cts.Token);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    await ns.WriteAsync(buf.AsMemory(0, r.Count), cts.Token);
                }
            }
            catch { }
        });
        var b = Task.Run(async () =>
        {
            var buf = new byte[16 * 1024];
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    int n = await ns.ReadAsync(buf, cts.Token);
                    if (n == 0) break;
                    await ws.SendAsync(buf.AsMemory(0, n), WebSocketMessageType.Binary, true, cts.Token);
                }
            }
            catch { }
        });
        await Task.WhenAny(a, b);
        cts.Cancel();
        try { if (ws.State == WebSocketState.Open) await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch { }
    }

    // ---------- Cliente: un puerto local por PC y servicio que reenvía por WebSocket ----------
    static readonly ConcurrentDictionary<string, int> local = new();

    public static int Ensure(string baseUrl, string token, string svc)
    {
        return local.GetOrAdd(baseUrl.TrimEnd('/').ToLowerInvariant() + "|" + svc, key =>
        {
            var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient c;
                    try { c = await l.AcceptTcpClientAsync(); } catch { return; }
                    _ = Task.Run(() => Forward(c, baseUrl, token, svc));
                }
            });
            return ((IPEndPoint)l.LocalEndpoint).Port;
        });
    }

    static async Task Forward(TcpClient c, string baseUrl, string token, string svc)
    {
        using var _c = c;
        c.NoDelay = true;
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("X-Token", token);
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        try
        {
            var b = new Uri(baseUrl.TrimEnd('/') + "/tunnel/" + svc);
            var u = new UriBuilder(b) { Scheme = b.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" };       // el uso real exige https (wss); http solo sirve para pruebas locales
            using var open = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await ws.ConnectAsync(u.Uri, open.Token);
            await Pump(ws, c.GetStream(), CancellationToken.None);
        }
        catch { }
    }
}
