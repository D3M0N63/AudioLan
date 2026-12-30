using System.Collections.Concurrent;
using Concentus;
using Concentus.Enums;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace AudioLan;

// Mismo protocolo que la versión de Windows: PCM de 16 bits, 48 kHz, estéreo, sin compresión, por TCP 5058 (STREAM1/2).
// Por Bluetooth (STREAM3) va comprimido con Opus: paquetes de 20 ms precedidos por su longitud (2 bytes, little-endian).
static class Pcm
{
    public const int BytesPerMs = 192;                       // 48000 Hz x 2 canales x 2 bytes / 1000

    // Sube el volumen recibido (gain > 1) sin pasar de los límites de 16 bits.
    public static void ApplyGain(byte[] buf, int count, float gain)
    {
        if (gain <= 1.0001f) return;
        for (int i = 0; i + 1 < count; i += 2)
        {
            int s = (short)(buf[i] | buf[i + 1] << 8);
            float v = s * gain;
            // limitador suave: por encima de 28000 se comprime para no recortar de golpe
            const float knee = 28000f;
            if (Math.Abs(v) > knee) v = Math.Sign(v) * (knee + (32767f - knee) * MathF.Tanh((Math.Abs(v) - knee) / (32767f - knee)));
            int o = (int)Math.Clamp(v, -32768f, 32767f);
            buf[i] = (byte)(o & 0xFF); buf[i + 1] = (byte)((o >> 8) & 0xFF);
        }
    }
}

// Lado emisor: captura lo que suena en esta PC (monitor de la salida predeterminada) y lo envía a quien se conecte con el token.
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
            Pulse.SetMute(File.ReadAllText(f).Trim() == "1");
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
                prevMuted = Pulse.GetVolume().Muted;
                try { File.WriteAllText(markerFile, prevMuted ? "1" : "0"); } catch { }
                Pulse.SetMute(true);
            }
        }
    }

    static void ReleaseMute()
    {
        lock (muteGate)
        {
            if (--muters == 0)
            {
                try { Pulse.SetMute(prevMuted); } catch { }
                try { File.Delete(markerFile); } catch { }
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await TcpServe.Run(Port, "audio", c => Serve(c, ct), ct);
    }

    internal static async Task ReadFull(Stream s, byte[] buf, int n, CancellationToken ct)
    {
        int got = 0;
        while (got < n)
        {
            int r = await s.ReadAsync(buf.AsMemory(got, n - got), ct);
            if (r == 0) throw new EndOfStreamException();
            got += r;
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
        Process? rec = null; bool muted = false;
        try
        {
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(ct); hs.CancelAfter(3000);
            var hello = await ReadLine(ns, hs.Token);
            if (hello is not ("AUDIOLAN-STREAM1" or "AUDIOLAN-STREAM2" or "AUDIOLAN-STREAM3")) return;
            bool opus = hello == "AUDIOLAN-STREAM3";
            if (opus) c.SendBufferSize = 8192;        // por Bluetooth, un búfer grande guardaría segundos de audio y el retraso crecería
            var given = await ReadLine(ns, hs.Token) ?? "";
            var wantMute = hello != "AUDIOLAN-STREAM1" && await ReadLine(ns, hs.Token) == "1";
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token))) return;

            rec = Process.Start(Pulse.Psi("parec", "--device=@DEFAULT_MONITOR@", "--format=s16le", "--rate=48000", "--channels=2", "--latency-msec=20"));
            if (rec is null) return;
            await ns.WriteAsync(Encoding.ASCII.GetBytes("AUDIOLAN-OK\n"), ct);
            if (wantMute) { AcquireMute(); muted = true; }          // esta PC calla mientras otra la escucha; la captura no se ve afectada

            // Termina cuando el receptor se desconecta.
            var gone = Task.Run(async () => { var b = new byte[1]; try { while (await ns.ReadAsync(b, ct) > 0) { } } catch { } });
            var pump = Task.Run(async () =>
            {
                var buf = new byte[3840]; var src = rec.StandardOutput.BaseStream;
                try
                {
                    if (!opus) { int n; while ((n = await src.ReadAsync(buf, ct)) > 0) await ns.WriteAsync(buf.AsMemory(0, n), ct); }
                    else
                    {
                        var enc = OpusCodecFactory.CreateEncoder(48000, 2, OpusApplication.OPUS_APPLICATION_AUDIO); enc.Bitrate = 160000;
                        var pcm = new short[1920]; var pkt = new byte[1502];
                        while (true)
                        {
                            await ReadFull(src, buf, buf.Length, ct);
                            Buffer.BlockCopy(buf, 0, pcm, 0, buf.Length);
                            int len = enc.Encode(pcm, 960, pkt.AsSpan(2), 1500);
                            pkt[0] = (byte)len; pkt[1] = (byte)(len >> 8);
                            await ns.WriteAsync(pkt.AsMemory(0, len + 2), ct);
                        }
                    }
                }
                catch { }
            });
            await Task.WhenAny(gone, pump);
        }
        catch { }
        finally
        {
            try { if (rec is { HasExited: false }) rec.Kill(true); } catch { }
            rec?.Dispose();
            if (muted) ReleaseMute();
        }
    }
}

// Lado receptor: se conecta a uno o varios emisores y reproduce todo por la salida predeterminada.
// Cada fuente tiene su propia salida (pacat); PulseAudio/PipeWire las mezcla.
public class AudioReceiver
{
    class Source
    {
        public string Host = "", Url = "", Token = ""; public string? Bt;
        public CancellationTokenSource Cts = new();
        public volatile string State = "connecting";
    }

    readonly ConcurrentDictionary<string, Source> sources = new(StringComparer.OrdinalIgnoreCase);

    public List<ListenState> Sources => sources.Values.Select(s => new ListenState(s.Host, s.State)).ToList();
    public bool IsListening(string host) => sources.ContainsKey(host);

    // Con 'bt' (equipo vinculado por Bluetooth) el audio llega comprimido (Opus) por el túnel Bluetooth.
    public void Start(string host, string url, string token, string? bt = null)
    {
        Stop(host);
        var s = new Source { Host = host, Url = url, Token = token, Bt = bt };
        sources[host] = s;
        bool web = bt is null && WebTunnel.IsWebUrl(url);          // equipo de otra red, por un túnel https
        var ip = bt is null && !web ? new Uri(url).Host : "127.0.0.1";
        int port = web ? WebTunnel.Ensure(url, token, "audio") : bt is null ? AudioSender.Port : BtTunnel.Ensure(bt, BtTunnel.AudioUuid);
        _ = Task.Run(() => Loop(s, ip, port, token, bt is not null || web, s.Cts.Token));
    }

    // Reconecta con los ajustes nuevos (p. ej. al cambiar la latencia).
    public void Restart() { foreach (var s in sources.Values.ToList()) Start(s.Host, s.Url, s.Token, s.Bt); }
    public void Stop(string host) { if (sources.TryRemove(host, out var s)) s.Cts.Cancel(); }
    public void StopAll() { foreach (var h in sources.Keys.ToList()) Stop(h); }

    async Task Loop(Source src, string ip, int tcpPort, string token, bool opus, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Process? play = null;
            try
            {
                src.State = "connecting";
                using var tcp = new TcpClient { NoDelay = true, ReceiveBufferSize = 256 * 1024 };
                await tcp.ConnectAsync(ip, tcpPort, ct);
                var ns = tcp.GetStream();
                await ns.WriteAsync(Encoding.UTF8.GetBytes($"{(opus ? "AUDIOLAN-STREAM3" : "AUDIOLAN-STREAM2")}\n{token}\n{(SettingsStore.Current.MuteSource ? "1" : "0")}\n"), ct);

                var line = new StringBuilder(); var one = new byte[1];
                while (await ns.ReadAsync(one, ct) > 0 && one[0] != '\n') line.Append((char)one[0]);
                if (line.ToString().TrimEnd('\r') != "AUDIOLAN-OK") throw new IOException("rechazado");

                var (pre, _, max) = SettingsStore.Profile(SettingsStore.Current.Latency);
                if (opus) { pre = Math.Max(pre, 200); max = Math.Max(max, 450); }      // Bluetooth entrega a ráfagas (huecos de ~250 ms): colchón de 200 ms, y si el retraso pasa de 450 ms se recorta de golpe
                play = Process.Start(new ProcessStartInfo("pacat") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
                    ArgumentList = { "--playback", "--format=s16le", "--rate=48000", "--channels=2", $"--latency-msec={pre}", "--client-name=AudioLan", $"--stream-name=Audio de {src.Host}" } });
                if (play is null) throw new IOException("pacat no disponible");
                var sink = play.StandardInput.BaseStream;
                src.State = "connected";

                // Cola acotada: si el emisor va más rápido que esta salida, recorta el exceso en vez de acumular retraso.
                var queue = new ConcurrentQueue<byte[]>(); long queued = 0;
                var signal = new SemaphoreSlim(0);
                var writer = Task.Run(async () =>
                {
                    try
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            await signal.WaitAsync(ct);
                            while (queue.TryDequeue(out var chunk)) { Interlocked.Add(ref queued, -chunk.Length); await sink.WriteAsync(chunk, ct); }
                            await sink.FlushAsync(ct);
                        }
                    }
                    catch { }
                });

                var tmp = new byte[16384]; int have = 0;
                var dec = opus ? OpusCodecFactory.CreateDecoder(48000, 2) : null;
                var hdr = new byte[2]; var pk = new byte[1502]; var pcmS = new short[1920];
                while (!ct.IsCancellationRequested && !writer.IsCompleted)
                {
                    int whole;
                    if (dec is not null)
                    {
                        await AudioSender.ReadFull(ns, hdr, 2, ct);
                        int len = hdr[0] | hdr[1] << 8;
                        if (len is 0 or > 1500) throw new IOException("paquete no válido");
                        await AudioSender.ReadFull(ns, pk, len, ct);
                        int got = dec.Decode(pk.AsSpan(0, len), pcmS, 960, false);
                        Buffer.BlockCopy(pcmS, 0, tmp, 0, got * 4);
                        have = got * 4; whole = have;
                    }
                    else
                    {
                        int n = await ns.ReadAsync(tmp.AsMemory(have), ct);
                        if (n == 0) break;
                        have += n;
                        whole = have - have % 4;                     // solo fotogramas completos (2 canales x 16 bits)
                    }
                    if (whole > 0)
                    {
                        var chunk = new byte[whole]; Buffer.BlockCopy(tmp, 0, chunk, 0, whole);
                        Buffer.BlockCopy(tmp, whole, tmp, 0, have - whole); have -= whole;
                        Pcm.ApplyGain(chunk, whole, (float)SettingsStore.Current.Gain);
                        queue.Enqueue(chunk); Interlocked.Add(ref queued, whole); signal.Release();
                        while (Interlocked.Read(ref queued) > max * Pcm.BytesPerMs && queue.TryDequeue(out var old)) Interlocked.Add(ref queued, -old.Length);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
            finally { try { if (play is { HasExited: false }) { play.StandardInput.Close(); play.Kill(true); } } catch { } play?.Dispose(); }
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
                    foreach (var p in peers) if (!receiver.IsListening(p.Host)) receiver.Start(p.Host, p.Url, p.Token, p.Bt);
                    var names = peers.Select(p => p.Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var s in receiver.Sources.Where(x => !names.Contains(x.Host ?? ""))) if (s.Host is { } h) receiver.Stop(h);
                }
                else if (wasServer) { wasServer = false; receiver.StopAll(); }
            }
            catch { }
            try { await Task.Delay(3000, ct); } catch { break; }
        }
    }
}
