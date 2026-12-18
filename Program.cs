using System.Net.Http.Json;
using System.Security.Cryptography;
using AudioLan;

if (HelperAdmin.Handle(args)) return;
if (Installer.Handle(args)) return;

var dataDir = Environment.GetEnvironmentVariable("AUDIOLAN_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioLan");
Directory.CreateDirectory(dataDir);
var tokenFile = Path.Combine(dataDir, "token.txt");
if (!File.Exists(tokenFile))
    File.WriteAllText(tokenFile, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant());
var token = File.ReadAllText(tokenFile).Trim();

int port = int.TryParse(Environment.GetEnvironmentVariable("AUDIOLAN_PORT"), out var envPort) ? envPort : 5055;
AppInfo.CleanOldExe();
var mutex = new Mutex(true, $"AudioLan-{port}", out var firstInstance);
if (!firstInstance) { Tray.SignalExisting(port); return; }

var store = new PeerStore(dataDir);
Shared.Store = store;
var desktop = new DesktopServer(token);
var discovery = new Discovery(port, store);
SettingsStore.Init(dataDir);
Aliases.Init(dataDir);
AudioSender.RestoreIfNeeded(dataDir);
var sender = new AudioSender(token, dataDir);
var receiver = new AudioReceiver();
var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
var httpBt = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 2 }) { Timeout = TimeSpan.FromSeconds(10) };     // el primer enlace Bluetooth tarda más que uno de red
var volGate = new object(); var volBusy = new HashSet<string>(); var volPending = new Dictionary<string, string>();
HttpClient For(Peer p) => p.Bt is null ? http : httpBt;
// Puertos locales del túnel Bluetooth de las PCs ya vinculadas por Bluetooth.
foreach (var bp in store.All().Where(x => x.Bt is not null))
    store.SetUrl(bp.Host, $"http://127.0.0.1:{BtTunnel.Ensure(bp.Bt!, BtTunnel.ControlUuid)}");

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
builder.Services.AddSingleton(discovery);
builder.Services.AddHostedService(_ => discovery);
builder.Services.AddHostedService(_ => sender);
builder.Services.AddHostedService(_ => desktop);
builder.Services.AddHostedService(_ => new BtService(port));
builder.Services.AddHostedService(_ => new AudioServerService(store, receiver));
var app = builder.Build();


var api = app.MapGroup("/api");
api.AddEndpointFilter(async (ctx, next) =>
{
    var req = ctx.HttpContext.Request;
    var given = req.Headers["X-Token"].FirstOrDefault() ?? req.Query["token"].FirstOrDefault() ?? "";
    var ok = CryptographicOperations.FixedTimeEquals(
        System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(token));
    return ok ? await next(ctx) : Results.Unauthorized();
});

api.MapGet("/state", async () => Results.Ok(await AudioControl.GetStateAsync()));
api.MapPost("/volume", (VolumeReq r) => { AudioControl.SetVolume(r.Value); return Results.Ok(); });
api.MapPost("/mute", (MuteReq r) => { AudioControl.SetMute(r.Muted); return Results.Ok(); });
api.MapPost("/alias", (AliasReq r) => { Aliases.SetOwn(r.Name); return Results.Ok(); });
api.MapPost("/media/{cmd}", async (string cmd) =>
    await AudioControl.MediaCommandAsync(cmd) ? Results.Ok() : Results.NotFound());

api.MapGet("/apps", () => Results.Ok(AudioControl.GetApps()));
api.MapPost("/apps/volume", (AppVolumeReq r) => { AudioControl.SetAppVolume(r.Id, r.Value); return Results.Ok(); });
api.MapPost("/apps/mute", (AppMuteReq r) => { AudioControl.SetAppMute(r.Id, r.Muted); return Results.Ok(); });

// ---- Panel de todas las PCs ----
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

api.MapGet("/peers", async () =>
{
    var local = await AudioControl.GetStateAsync();
    var paired = await Task.WhenAll(store.All().Select(async p =>
    {
        string? error = null;
        var s = await FetchState(p, e => error = e);
        return new PeerView(p.Host, s is not null, error, s);
    }));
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
    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "http") return Results.BadRequest("URL inválida");
    if (uri.IsDefaultPort) url = $"http://{uri.Host}:{port}";
    var tok = new string(r.Token.Where(c => !char.IsWhiteSpace(c) && c != '"' && c != '\'').ToArray());     // por si se pegó con espacios, saltos o comillas
    var probe = new Peer("", url, tok, bt);
    string? why = null;
    var s = await FetchState(probe, e => why = e);
    if (s is null) return Results.BadRequest(why == "token"
        ? "El token es incorrecto. Copia el token del equipo que quieres vincular (botón «Copiar mi token» en ese equipo), no el de esta PC."
        : bt is not null ? "No se pudo conectar por Bluetooth. Comprueba que las dos PCs estén emparejadas en Windows, con Bluetooth activo y AudioLan abierto en la otra."
        : $"No se pudo conectar con {uri.Host}. Comprueba la dirección, que AudioLan esté abierto allí y que el firewall permita los puertos 5055 y 5058 (TCP) y 5056 (UDP).");
    store.Upsert(probe with { Host = s.Host });
    return Results.Ok(new { host = s.Host });
});

api.MapPost("/listen", (ListenReq r) =>
{
    var p = store.Get(r.Host);
    if (p is null) return Results.NotFound();
    receiver.Start(p.Host, p.Url, p.Token, p.Bt);
    return Results.Ok();
});
api.MapGet("/settings", () => Results.Ok(SettingsStore.Current));
api.MapPost("/settings", (AudioSettings s) =>
{
    var before = SettingsStore.Current;
    SettingsStore.Set(s);
    if (before.Latency != SettingsStore.Current.Latency) receiver.Restart();   // la latencia se aplica al reconectar
    if (before.AudioServer == true && SettingsStore.Current.AudioServer != true) receiver.StopAll();      // dejó de ser el servidor de audio
    return Results.Ok(SettingsStore.Current);
});
api.MapPost("/listen/stop", (StopReq? r) => { if (r?.Host is { Length: > 0 } h) receiver.Stop(h); else receiver.StopAll(); return Results.Ok(); });

// ---- Actualizaciones entre equipos ----
api.MapGet("/version", () => Results.Ok(new VersionInfo(AppInfo.Version.ToString(), AppInfo.ExeHash)));

api.MapGet("/update/exe", () =>
{
    var path = AppInfo.ExePath;
    if (path is null) return Results.NotFound();
    return Results.Stream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), "application/octet-stream");
});

async Task<(Peer Peer, VersionInfo? Info, bool Reachable)> AskVersion(Peer p)
{
    try
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, p.Url + "/api/version");
        req.Headers.Add("X-Token", p.Token);
        using var r = await For(p).SendAsync(req);
        if (!r.IsSuccessStatusCode) return (p, null, true);
        return (p, await r.Content.ReadFromJsonAsync<VersionInfo>(), true);
    }
    catch { return (p, null, false); }
}

// Última versión publicada en GitHub (solo de este repositorio; el .exe debe traer su suma SHA-256).
const string GhRepo = "D3M0N63/AudioLan";
const string GhHost = "@github";
async Task<(Version V, string Url, string Sha)?> GitHubLatest()
{
    try
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{GhRepo}/releases/latest");
        req.Headers.UserAgent.ParseAdd("AudioLan-updater");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var gh = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        using var r = await gh.SendAsync(req);
        if (!r.IsSuccessStatusCode) return null;
        using var doc = System.Text.Json.JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v', 'V'), out var v)) return null;
        string? exe = null, shaUrl = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString(); var url = a.GetProperty("browser_download_url").GetString();
            if (url is null || !url.StartsWith($"https://github.com/{GhRepo}/releases/download/", StringComparison.Ordinal)) continue;
            if (name == "AudioLan.exe") exe = url; else if (name == "AudioLan.exe.sha256") shaUrl = url;
        }
        if (exe is null || shaUrl is null) return null;
        var sha = (await gh.GetStringAsync(shaUrl)).Trim().Split(' ', '\t', '\r', '\n')[0];
        return sha.Length == 64 ? (v, exe, sha) : null;
    }
    catch { return null; }
}

api.MapGet("/update/check", async () =>
{
    var ghTask = GitHubLatest();
    var res = await Task.WhenAll(store.All().Select(AskVersion));
    var g = await ghTask;
    var peerBest = res.Where(x => x.Info is not null && Version.TryParse(x.Info.Version, out var v) && v > AppInfo.Version)
                      .OrderByDescending(x => Version.Parse(x.Info!.Version)).FirstOrDefault();
    var peerV = peerBest.Info is null ? null : Version.Parse(peerBest.Info.Version);
    if (g is { } gl && gl.V > AppInfo.Version && (peerV is null || gl.V >= peerV))
        return Results.Ok(new UpdateInfo(AppInfo.Version.ToString(3), GhHost, gl.V.ToString(3), res.Count(x => x.Reachable) + 1));
    var best = res.Where(x => x.Info is not null && Version.TryParse(x.Info.Version, out var v) && v > AppInfo.Version)
                  .OrderByDescending(x => Version.Parse(x.Info!.Version)).FirstOrDefault();
    return Results.Ok(new UpdateInfo(AppInfo.Version.ToString(3), best.Peer?.Host,
        best.Info is null ? null : Version.Parse(best.Info.Version).ToString(3), res.Count(x => x.Reachable)));
});

api.MapPost("/update/apply", async (ApplyReq r) =>
{
    var exe = AppInfo.ExePath;
    if (exe is null) return Results.BadRequest("Solo se puede actualizar la versión publicada (el .exe), no la que se ejecuta con dotnet.");
    string dlUrl; string? dlToken = null; string? expectSha;
    if (r.Host == GhHost)
    {
        var g = await GitHubLatest();
        if (g is not { } gl) return Results.BadRequest("No se pudo consultar GitHub.");
        if (gl.V <= AppInfo.Version) return Results.BadRequest("Ya tienes la última versión.");
        dlUrl = gl.Url; expectSha = gl.Sha;
    }
    else
    {
        var peer = store.Get(r.Host);
        if (peer is null) return Results.BadRequest("Ese equipo no está vinculado.");
        var (_, info, reachable) = await AskVersion(peer);
        if (!reachable) return Results.BadRequest("Ese equipo no responde.");
        if (info is null || !Version.TryParse(info.Version, out var nv) || nv <= AppInfo.Version) return Results.BadRequest("Ese equipo ya no tiene una versión más nueva.");
        dlUrl = peer.Url + "/api/update/exe"; dlToken = peer.Token; expectSha = info.Sha256;
    }

    var tmp = exe + ".new";
    try
    {
        using var dl = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        using var req = new HttpRequestMessage(HttpMethod.Get, dlUrl);
        if (dlToken is not null) req.Headers.Add("X-Token", dlToken); else req.Headers.UserAgent.ParseAdd("AudioLan-updater");
        using var resp = await dl.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode) return Results.BadRequest("No se pudo descargar la actualización.");
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write)) await resp.Content.CopyToAsync(fs);

        using (var fs = File.OpenRead(tmp))
        {
            if (new FileInfo(tmp).Length < 10_000_000 || fs.ReadByte() != 'M' || fs.ReadByte() != 'Z') { File.Delete(tmp); return Results.BadRequest("El archivo descargado no es válido."); }
            fs.Position = 0;
            if (expectSha is not null && !Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).Equals(expectSha, StringComparison.OrdinalIgnoreCase))
            { fs.Close(); File.Delete(tmp); return Results.BadRequest("La descarga llegó dañada. Inténtalo de nuevo."); }
        }
    }
    catch (UnauthorizedAccessException) { return Results.BadRequest("No hay permiso para escribir en la carpeta de AudioLan."); }
    catch (Exception e) { try { File.Delete(tmp); } catch { } return Results.BadRequest("Falló la actualización: " + e.Message); }

    // El asistente espera a que este proceso termine, intercambia los archivos y arranca la versión nueva.
    // Así nunca se toca el .exe mientras se ejecuta (hacerlo rompe la carga de ensamblados del .exe único).
    static string Q(string v) => v.Replace("'", "''");
    var script = $"Wait-Process -Id {Environment.ProcessId} -Timeout 30 -ErrorAction SilentlyContinue; " +
                 $"$e='{Q(exe)}'; $n='{Q(tmp)}'; " +
                 "try { Move-Item -LiteralPath $e -Destination ($e + '.old') -Force; Move-Item -LiteralPath $n -Destination $e -Force } " +
                 "catch { if (-not (Test-Path -LiteralPath $e) -and (Test-Path -LiteralPath ($e + '.old'))) { Move-Item -LiteralPath ($e + '.old') -Destination $e -Force } }; " +
                 "Start-Process -FilePath $e";
    try
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell",
            "-NoProfile -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))) { CreateNoWindow = true, UseShellExecute = false });
    }
    catch (Exception e) { try { File.Delete(tmp); } catch { } return Results.BadRequest("No se pudo preparar el reinicio: " + e.Message); }
    new Thread(() => { Thread.Sleep(600); Tray.RequestExit(); }) { IsBackground = true }.Start();
    return Results.Ok();
});

api.MapDelete("/peers/{host}", (string host) => { store.Remove(host); return Results.Ok(); });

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

// Reenvía comandos a otra PC (volume, mute, media/...) con el token guardado de ese PC.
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
    // El volumen se manda mientras se arrastra el control (una orden cada 70 ms). Por Bluetooth cada enlace tarda y se acumularían:
    // se envía una orden a la vez y, mientras tanto, solo se guarda la última.
    if (p.Bt is not null && path == "volume")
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

await app.StartAsync();
Tray.Run(port, token, () =>
{
    receiver.StopAll();
    try { app.StopAsync(new CancellationTokenSource(2000).Token).Wait(2500); } catch { }
}, !args.Contains("--minimized"));
Environment.Exit(0);

record VolumeReq(int Value);
record MuteReq(bool Muted);
record AliasReq(string? Name);
record ListenReq(string Host);
record AppVolumeReq(string Id, int Value);
record AppMuteReq(string Id, bool Muted);
record ApplyReq(string Host);
record StopReq(string? Host);
record AddPeerReq(string Url, string Token);
public record PeerView(string Host, bool Online, string? Error, AudioState? State);
