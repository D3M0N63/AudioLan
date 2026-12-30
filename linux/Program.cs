using System.Net.Http.Json;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using AudioLan;

if (args.Contains("--selftest")) return SelfTest.Run();
if (args.Contains("--version")) { Console.WriteLine(AppInfo.Version.ToString(3)); return 0; }

// ---- Datos y token (igual que en Windows, pero en ~/.config/audiolan) ----
var dataDir = Environment.GetEnvironmentVariable("AUDIOLAN_DATA")
    ?? Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "audiolan");
Directory.CreateDirectory(dataDir);
var tokenFile = Path.Combine(dataDir, "token.txt");
if (!File.Exists(tokenFile))
{
    File.WriteAllText(tokenFile, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant());
    try { File.SetUnixFileMode(tokenFile, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
}
var token = File.ReadAllText(tokenFile).Trim();
int port = int.TryParse(Environment.GetEnvironmentVariable("AUDIOLAN_PORT"), out var envPort) ? envPort : 5055;
bool noGui = args.Contains("--no-gui");

// ---- Una sola instancia: si ya hay una, la muestra y sale ----
try
{
    using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
    using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/api/show");
    req.Headers.Add("X-Token", token);
    using var r = await probe.SendAsync(req);
    if (r.IsSuccessStatusCode) return 0;
}
catch { }

var store = new PeerStore(dataDir);
var discovery = new Discovery(port, store);
SettingsStore.Init(dataDir);
Aliases.Init(dataDir);
AudioSender.RestoreIfNeeded(dataDir);
var sender = new AudioSender(token, dataDir);
var receiver = new AudioReceiver();
var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
var httpBt = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 2 }) { Timeout = TimeSpan.FromSeconds(10) };     // el primer enlace Bluetooth tarda más que uno de red
var volGate = new object(); var volBusy = new HashSet<string>(); var volPending = new Dictionary<string, string>();
HttpClient For(Peer p) => p.IsSlow() ? httpBt : http;
// Puertos locales del túnel Bluetooth de las PCs ya vinculadas por Bluetooth.
foreach (var bp in store.All().Where(x => x.Bt is not null))
    store.SetUrl(bp.Host, $"http://127.0.0.1:{BtTunnel.Ensure(bp.Bt!, BtTunnel.ControlUuid)}");

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args.Where(a => !a.StartsWith("--no-gui") && a != "--minimized").ToArray(), ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddSingleton(discovery);
builder.Services.AddHostedService(_ => discovery);
builder.Services.AddHostedService(_ => sender);
builder.Services.AddHostedService(_ => new AudioServerService(store, receiver));
builder.Services.AddHostedService(_ => new DesktopServer(token));
builder.Services.AddHostedService(_ => new BtService(port));
var app = builder.Build();

WebTunnel.Map(app, token);                // audio y escritorio por WebSocket, para equipos de otra red
var api = app.MapGroup("/api");
api.AddEndpointFilter(async (ctx, next) =>
{
    var req = ctx.HttpContext.Request;
    var given = req.Headers["X-Token"].FirstOrDefault() ?? req.Query["token"].FirstOrDefault() ?? "";
    var ok = CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(token));
    return ok ? await next(ctx) : Results.Unauthorized();
});

api.MapGet("/state", () => Results.Ok(Pulse.GetState()));
api.MapPost("/volume", (VolumeReq r) => { Pulse.SetVolume(r.Value); return Results.Ok(); });
api.MapPost("/alias", (AliasReq r) => { Aliases.SetOwn(r.Name); return Results.Ok(); });
api.MapPost("/mute", (MuteReq r) => { Pulse.SetMute(r.Muted); return Results.Ok(); });
api.MapPost("/media/{cmd}", (string cmd) => Pulse.MediaCommand(cmd) ? Results.Ok() : Results.NotFound());
api.MapGet("/apps", () => Results.Ok(Pulse.GetApps()));
api.MapPost("/apps/volume", (AppVolumeReq r) => { Pulse.SetAppVolume(r.Id, r.Value); return Results.Ok(); });
api.MapPost("/apps/mute", (AppMuteReq r) => { Pulse.SetAppMute(r.Id, r.Muted); return Results.Ok(); });
api.MapPost("/show", () => { UiBridge.RequestShow(); return Results.Ok(); });

async Task<AudioState?> FetchState(Peer p, Action<string>? err = null)
{
    try
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, p.Url + "/api/state");
        req.Headers.Add("X-Token", p.Token);
        using var r = await For(p).SendAsync(req);
        if (!r.IsSuccessStatusCode) { err?.Invoke(r.StatusCode == System.Net.HttpStatusCode.Unauthorized ? "token" : "offline"); return null; }
        return await r.Content.ReadFromJsonAsync<AudioState>();
    }
    catch { err?.Invoke("offline"); return null; }
}

// Un equipo por Bluetooth que tarda en responder (apagado, lejos, enlace nuevo) no debe bloquear el panel: se espera poco y, si no
// llega, se devuelve lo último que se supo mientras la consulta sigue en segundo plano.
var btLast = new System.Collections.Concurrent.ConcurrentDictionary<string, PeerView>(StringComparer.OrdinalIgnoreCase);
var btBusy = new System.Collections.Concurrent.ConcurrentDictionary<string, Task<PeerView>>(StringComparer.OrdinalIgnoreCase);
async Task<PeerView> ViewOf(Peer p)
{
    async Task<PeerView> Fetch() { string? error = null; var s = await FetchState(p, e => error = e); return new PeerView(p.Host, s is not null, error, s); }
    if (!p.IsSlow()) return await Fetch();
    var t = btBusy.GetOrAdd(p.Host, k => Task.Run(async () => { try { var v = await Fetch(); btLast[p.Host] = v; return v; } finally { btBusy.TryRemove(p.Host, out Task<PeerView>? _x); } }));
    if (await Task.WhenAny(t, Task.Delay(1500)) == t) return await t;
    return btLast.TryGetValue(p.Host, out var old) ? old : new PeerView(p.Host, false, "offline", null);
}

api.MapGet("/peers", async () =>
{
    var local = await Task.Run(Pulse.GetState);
    var paired = await Task.WhenAll(store.All().Select(ViewOf));
    var pairedNames = store.All().Select(p => p.Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var found = discovery.Active().Where(f => !pairedNames.Contains(f.Host)).ToList();
    var pairedBt = store.All().Where(p => p.Bt is not null).Select(p => p.Bt!.ToUpperInvariant()).ToHashSet();
    var btFound = BtTunnel.Nearby.Where(d => !pairedBt.Contains(d.Address) && !pairedNames.Contains(d.Name)).Select(d => new Found(d.Name, "bt:" + d.Address)).ToList();
    return Results.Ok(new { local, paired, found, btFound, listening = receiver.Sources });
});

api.MapPost("/peers", async (AddPeerReq r) =>
{
    var url = r.Url.Trim().TrimEnd('/');
    string? bt = null;
    if (url.StartsWith("bt:", StringComparison.OrdinalIgnoreCase))
    {
        bt = url[3..].Trim().ToUpperInvariant();
        if (bt.Length != 12 || !bt.All(Uri.IsHexDigit)) return Results.BadRequest("Dirección Bluetooth inválida");
        url = $"http://127.0.0.1:{BtTunnel.Ensure(bt, BtTunnel.ControlUuid)}";
    }
    if (!url.Contains("://")) url = "http://" + url;
    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return Results.BadRequest("URL inválida");
    if (uri.Scheme == "http" && uri.IsDefaultPort) url = $"http://{uri.Host}:{port}";          // https se deja tal cual: es la dirección pública del túnel
    var tok = new string(r.Token.Where(c => !char.IsWhiteSpace(c) && c != '"' && c != '\'').ToArray());     // por si se pegó con espacios, saltos o comillas
    var probe = new Peer("", url, tok, bt);
    string? why = null;
    var s = await FetchState(probe, e => why = e);
    if (s is null) return Results.BadRequest(why == "token"
        ? "El token es incorrecto. Copia el token del equipo que quieres vincular (botón «Copiar mi token» en ese equipo), no el de esta PC."
        : bt is not null ? "No se pudo conectar por Bluetooth. Comprueba que los dos equipos estén emparejados, con Bluetooth activo y AudioLan abierto en el otro."
        : $"No se pudo conectar con {uri.Host}. Comprueba la dirección, que AudioLan esté abierto allí y que el firewall permita los puertos 5055 y 5058 (TCP) y 5056 (UDP).");
    store.Upsert(probe with { Host = s.Host });
    return Results.Ok(new { host = s.Host });
});
api.MapDelete("/peers/{host}", (string host) => { store.Remove(host); return Results.Ok(); });

api.MapPost("/listen", (ListenReq r) =>
{
    var p = store.Get(r.Host);
    if (p is null) return Results.NotFound();
    receiver.Start(p.Host, p.Url, p.Token, p.Bt);
    return Results.Ok();
});
api.MapPost("/listen/stop", (StopReq? r) => { if (r?.Host is { Length: > 0 } h) receiver.Stop(h); else receiver.StopAll(); return Results.Ok(); });

api.MapGet("/settings", () => Results.Ok(SettingsStore.Current));
api.MapPost("/settings", (AudioSettings s) =>
{
    var before = SettingsStore.Current;
    SettingsStore.Set(s);
    if (before.Latency != SettingsStore.Current.Latency) receiver.Restart();
    if (before.AudioServer == true && SettingsStore.Current.AudioServer != true) receiver.StopAll();
    return Results.Ok(SettingsStore.Current);
});

// Las PCs con Windows comparan esta versión para ofrecer actualizarse de un equipo vinculado; aquí no hay .exe que dar,
// así que se anuncia 0.0.0 y nunca se ofrece. La versión real está en /about.
api.MapGet("/version", () => Results.Ok(new VersionInfo("0.0.0.0", null)));
api.MapGet("/about", () => Results.Ok(new { version = AppInfo.Version.ToString(3), platform = "linux" }));

api.MapGet("/update/check", async () => Results.Ok(await LinuxUpdate.CheckAsync()));
api.MapPost("/update/apply", async (ApplyReq r) =>
{
    if (r.Host != LinuxUpdate.GhHost) return Results.BadRequest("Solo se puede actualizar desde GitHub.");
    var (ok, msg) = await LinuxUpdate.ApplyAsync(() => { LinuxUpdate.Relaunch(args.Where(a => a != "--selftest").ToArray()); new Thread(() => { Thread.Sleep(600); UiBridge.Quit(); }) { IsBackground = true }.Start(); });
    return ok ? Results.Ok() : Results.BadRequest(msg);
});

api.MapGet("/remote/{host}/{**path}", async (string host, string path) =>
{
    var p = store.Get(host);
    if (p is null) return Results.NotFound();
    using var req = new HttpRequestMessage(HttpMethod.Get, $"{p.Url}/api/{path}");
    req.Headers.Add("X-Token", p.Token);
    try
    {
        using var r = await For(p).SendAsync(req);
        return Results.Content(await r.Content.ReadAsStringAsync(), "application/json", System.Text.Encoding.UTF8, (int)r.StatusCode);
    }
    catch { return Results.StatusCode(502); }
});

api.MapPost("/remote/{host}/{**path}", async (HttpContext ctx, string host, string path) =>
{
    var p = store.Get(host);
    if (p is null) return Results.NotFound();
    var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
    async Task<int> Send(string b)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{p.Url}/api/{path}") { Content = new StringContent(b, System.Text.Encoding.UTF8, "application/json") };
        req.Headers.Add("X-Token", p.Token);
        try { using var r = await For(p).SendAsync(req); return (int)r.StatusCode; }
        catch { return 502; }
    }
    // El volumen se manda mientras se arrastra el control. Por Bluetooth cada enlace tarda y se acumularían:
    // se envía una orden a la vez y, mientras tanto, solo se guarda la última.
    if (p.IsSlow() && path == "volume")
    {
        var key = p.Host.ToLowerInvariant();
        lock (volGate) { if (volBusy.Contains(key)) { volPending[key] = body; return Results.Ok(); } volBusy.Add(key); }
        int code = 200;
        try
        {
            code = await Send(body);
            while (true)
            {
                string? next;
                lock (volGate) { if (!volPending.Remove(key, out next)) { volBusy.Remove(key); break; } }
                code = await Send(next);
            }
        }
        catch { lock (volGate) { volBusy.Remove(key); volPending.Remove(key); } }
        return Results.StatusCode(code);
    }
    return Results.StatusCode(await Send(body));
});

try { await app.StartAsync(); }
catch (Exception e) { Console.Error.WriteLine($"No se pudo abrir el puerto {port}: {e.Message}"); return 1; }

void Shutdown()
{
    receiver.StopAll();
    try { app.StopAsync(new CancellationTokenSource(2000).Token).Wait(2500); } catch { }
}

if (noGui)
{
    Console.WriteLine($"AudioLan {AppInfo.Version.ToString(3)} sin ventana · puerto {port} · token en {tokenFile}");
    var done = new ManualResetEventSlim();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.Set(); };
    AppDomain.CurrentDomain.ProcessExit += (_, _) => done.Set();
    System.Runtime.Loader.AssemblyLoadContext.Default.Unloading += _ => done.Set();
    done.Wait();
    Shutdown();
    return 0;
}

UiBridge.Peers = store; UiBridge.Port = port; UiBridge.Token = token; UiBridge.StartMinimized = args.Contains("--minimized");
int code;
try
{
    code = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace()
        .StartWithClassicDesktopLifetime(args.Where(a => a != "--minimized").ToArray());
}
catch (Exception e)
{
    // Sin entorno gráfico (SSH, servidor): sigue funcionando como agente.
    Console.Error.WriteLine("No se pudo abrir la ventana (" + e.Message + "). Sigo como agente sin ventana; usa --no-gui para evitar este aviso.");
    new ManualResetEventSlim().Wait();
    code = 1;
}
Shutdown();
return code;
