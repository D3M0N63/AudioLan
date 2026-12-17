using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AudioLan;

public record ListenState(string? Host, string State);

// Lado emisor: captura todo lo que suena en esta PC y lo envía a quien se conecte con el token correcto.
// Formato del flujo: PCM 16 bits, 48000 Hz, estéreo, sin compresión.
public class AudioSender : BackgroundService
{
    public const int Port = 5058;
    readonly string token;
    static string markerFile = "";
    static int muters; static bool prevMuted;
    static readonly object muteGate = new();

    public AudioSender(string token, string dataDir) { this.token = token; markerFile = Path.Combine(dataDir, "muted-by-audiolan.txt"); }

    // Si AudioLan se cerró a la fuerza mientras tenía silenciada esta PC, devuelve su estado anterior al arrancar.
    public static void RestoreIfNeeded(string dataDir)
    {
        var f = Path.Combine(dataDir, "muted-by-audiolan.txt");
        try
        {
            if (!File.Exists(f)) return;
            AudioControl.SetMute(File.ReadAllText(f).Trim() == "1");
            File.Delete(f);
        }
        catch { }
    }

    static void AcquireMute()
    {
        lock (muteGate)
        {
            if (muters++ == 0)
            {
                prevMuted = AudioControl.GetVolume().muted;
                try { File.WriteAllText(markerFile, prevMuted ? "1" : "0"); } catch { }
                AudioControl.SetMute(true);
            }
        }
    }

    static void ReleaseMute()
    {
        lock (muteGate)
        {
            if (--muters == 0)
            {
                try { AudioControl.SetMute(prevMuted); } catch { }
                try { File.Delete(markerFile); } catch { }
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Any, Port);
        try { listener.Start(); } catch { return; }
        using var reg = ct.Register(listener.Stop);
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await listener.AcceptTcpClientAsync(ct); } catch { break; }
            _ = Task.Run(() => Serve(c, ct), ct);
        }
    }

    internal static async Task<string?> ReadLine(NetworkStream ns, CancellationToken ct)
    {
        var sb = new StringBuilder(); var b = new byte[1];
        while (sb.Length < 200)
        {
            if (await ns.ReadAsync(b, ct) == 0) return null;
            if (b[0] == '\n') return sb.ToString().TrimEnd('\r');
            sb.Append((char)b[0]);
        }
        return null;
    }

    async Task Serve(TcpClient c, CancellationToken ct)
    {
        using var _c = c;
        c.NoDelay = true; c.SendTimeout = 2000;
        var ns = c.GetStream();
        WasapiLoopbackCapture? cap = null;
        bool muted = false;
        try
        {
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(ct); hs.CancelAfter(3000);
            var hello = await ReadLine(ns, hs.Token);
            if (hello is not ("AUDIOLAN-STREAM1" or "AUDIOLAN-STREAM2")) return;
            var given = await ReadLine(ns, hs.Token) ?? "";
            var wantMute = hello == "AUDIOLAN-STREAM2" && await ReadLine(ns, hs.Token) == "1";
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token))) return;
            await ns.WriteAsync(Encoding.ASCII.GetBytes("AUDIOLAN-OK\n"), ct);
            if (wantMute) { AcquireMute(); muted = true; }      // esta PC calla mientras otra la escucha; la captura no se ve afectada

            cap = new WasapiLoopbackCapture();
            var wf = cap.WaveFormat;
            var buf = new BufferedWaveProvider(wf) { ReadFully = false, DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(1) };
            ISampleProvider sp = buf.ToSampleProvider();
            if (wf.Channels != 2) sp = new DownmixProvider(sp, Dsp.ChannelMask(wf));      // 1, 5.1, 7.1... -> estéreo sin perder el canal central
            if (wf.SampleRate != 48000) sp = new WdlResamplingSampleProvider(sp, 48000);
            sp = new GainLimiterProvider(sp);                                              // evita distorsión por picos
            var pcm = new SampleToWaveProvider16(sp);
            var tmp = new byte[3840];
            var dead = new TaskCompletionSource();

            cap.DataAvailable += (_, e) =>
            {
                try
                {
                    buf.AddSamples(e.Buffer, 0, e.BytesRecorded);
                    int n;
                    while ((n = pcm.Read(tmp, 0, tmp.Length)) > 0) ns.Write(tmp, 0, n);
                }
                catch { dead.TrySetResult(); }
            };
            cap.StartRecording();

            // Termina cuando el receptor se desconecta.
            var gone = Task.Run(async () => { var b = new byte[1]; try { while (await ns.ReadAsync(b, ct) > 0) { } } catch { } });
            await Task.WhenAny(gone, dead.Task);
        }
        catch { }
        finally { try { cap?.StopRecording(); } catch { } cap?.Dispose(); if (muted) ReleaseMute(); }
    }
}

// Lado receptor: se conecta a uno o varios emisores y reproduce todo por la salida predeterminada (p. ej. los auriculares USB).
// Cada fuente tiene su propia salida; Windows las mezcla.
public class AudioReceiver
{
    class Source
    {
        public string Host = "", Url = "", Token = "";
        public CancellationTokenSource Cts = new();
        public volatile string State = "connecting";
        public volatile GainLimiterProvider? Gain;
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Source> sources = new(StringComparer.OrdinalIgnoreCase);

    public AudioReceiver() { SettingsStore.Changed += () => { foreach (var s in sources.Values) if (s.Gain is { } g) g.Gain = (float)SettingsStore.Current.Gain; }; }

    public List<ListenState> Sources => sources.Values.Select(s => new ListenState(s.Host, s.State)).ToList();
    public bool IsListening(string host) => sources.ContainsKey(host);

    public void Start(string host, string url, string token)
    {
        Stop(host);
        var s = new Source { Host = host, Url = url, Token = token };
        sources[host] = s;
        var ip = new Uri(url).Host;
        _ = Task.Run(() => Loop(s, ip, token, s.Cts.Token));
    }

    // Reconecta con los ajustes nuevos (p. ej. al cambiar la latencia).
    public void Restart() { foreach (var s in sources.Values.ToList()) Start(s.Host, s.Url, s.Token); }

    public void Stop(string host) { if (sources.TryRemove(host, out var s)) s.Cts.Cancel(); }
    public void StopAll() { foreach (var h in sources.Keys.ToList()) Stop(h); }

    async Task Loop(Source src, string ip, string token, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                src.State = "connecting";
                using var tcp = new TcpClient { NoDelay = true, ReceiveBufferSize = 256 * 1024 };
                await tcp.ConnectAsync(ip, AudioSender.Port, ct);
                var ns = tcp.GetStream();
                await ns.WriteAsync(Encoding.UTF8.GetBytes($"AUDIOLAN-STREAM2\n{token}\n{(SettingsStore.Current.MuteSource ? "1" : "0")}\n"), ct);

                var line = new StringBuilder(); var one = new byte[1];
                while (await ns.ReadAsync(one, ct) > 0 && one[0] != '\n') line.Append((char)one[0]);
                if (line.ToString().TrimEnd('\r') != "AUDIOLAN-OK") throw new IOException("rechazado");

                var cfg = SettingsStore.Current;
                var (pre, wasapi, max) = SettingsStore.Profile(cfg.Latency);
                const int bytesPerMs = 192;                           // 48000 Hz x 2 canales x 16 bits
                var fmt = new WaveFormat(48000, 16, 2);
                var buf = new BufferedWaveProvider(fmt) { BufferDuration = TimeSpan.FromMilliseconds(max * 3), DiscardOnBufferOverflow = true, ReadFully = false };
                var g = new GainLimiterProvider(new JitterBufferProvider(buf, pre * bytesPerMs).ToSampleProvider()) { Gain = (float)cfg.Gain };
                src.Gain = g;
                using var output = new WasapiOut(AudioClientShareMode.Shared, wasapi);
                output.Init(new SampleToWaveProvider16(g)); output.Play();
                src.State = "connected";

                var tmp = new byte[16384]; int have = 0;
                while (!ct.IsCancellationRequested)
                {
                    int n = await ns.ReadAsync(tmp.AsMemory(have), ct);
                    if (n == 0) break;
                    have += n;
                    int whole = have - have % 4;                     // solo fotogramas completos (2 canales x 16 bits)
                    if (whole > 0)
                    {
                        buf.AddSamples(tmp, 0, whole);
                        Buffer.BlockCopy(tmp, whole, tmp, 0, have - whole); have -= whole;
                    }
                    // Si el emisor va más rápido que este equipo, recorta el exceso de una vez (raro) en lugar de acumular retraso.
                    if (buf.BufferedBytes > max * bytesPerMs)
                    {
                        int drop = (buf.BufferedBytes - (pre + 20) * bytesPerMs) / 4 * 4;
                        if (drop > 0) buf.Read(new byte[drop], 0, drop);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
            src.Gain = null;
            if (ct.IsCancellationRequested) break;
            src.State = "reconnecting";
            try { await Task.Delay(2000, ct); } catch { break; }
        }
        src.State = "idle";
    }
}

// Servidor de audio: si esta PC lo es, escucha automáticamente a todas las PCs vinculadas.
public class AudioServerService : BackgroundService
{
    readonly PeerStore store; readonly AudioReceiver receiver; bool wasServer;
    public AudioServerService(PeerStore store, AudioReceiver receiver) { this.store = store; this.receiver = receiver; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (SettingsStore.Current.AudioServer == true)
                {
                    wasServer = true;
                    var peers = store.All();
                    foreach (var p in peers) if (!receiver.IsListening(p.Host)) receiver.Start(p.Host, p.Url, p.Token);
                    var names = peers.Select(p => p.Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var s in receiver.Sources.Where(x => !names.Contains(x.Host ?? ""))) if (s.Host is { } h) receiver.Stop(h);   // equipo desvinculado
                }
                else if (wasServer) { wasServer = false; receiver.StopAll(); }
            }
            catch { }
            try { await Task.Delay(3000, ct); } catch { break; }
        }
    }
}
