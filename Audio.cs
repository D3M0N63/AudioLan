using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Concentus;
using Concentus.Enums;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AudioLan;

public record ListenState(string? Host, string State);

// Lado emisor: captura todo lo que suena en esta PC y lo envía a quien se conecte con el token correcto.
// Formato del flujo: PCM 16 bits, 48000 Hz, estéreo, sin compresión (STREAM1/2). Por Bluetooth (STREAM3) el ancho de banda no alcanza:
// paquetes Opus de 20 ms, cada uno precedido por su longitud (2 bytes, little-endian).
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
        await TcpServe.Run(Port, "audio", c => Serve(c, ct), ct);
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
            if (hello is not ("AUDIOLAN-STREAM1" or "AUDIOLAN-STREAM2" or "AUDIOLAN-STREAM3")) return;
            bool opus = hello == "AUDIOLAN-STREAM3";
            if (opus) c.SendBufferSize = 8192;        // por Bluetooth, un búfer grande guardaría segundos de audio y el retraso crecería
            var given = await ReadLine(ns, hs.Token) ?? "";
            var wantMute = hello != "AUDIOLAN-STREAM1" && await ReadLine(ns, hs.Token) == "1";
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
            IOpusEncoder? enc = null;
            if (opus) { enc = OpusCodecFactory.CreateEncoder(48000, 2, OpusApplication.OPUS_APPLICATION_AUDIO); enc.Bitrate = 160000; }
            var frame = new byte[3840]; int fill = 0; var pcmS = new short[1920]; var pkt = new byte[1502];

            cap.DataAvailable += (_, e) =>
            {
                try
                {
                    buf.AddSamples(e.Buffer, 0, e.BytesRecorded);
                    int n;
                    while ((n = pcm.Read(tmp, 0, tmp.Length)) > 0)
                    {
                        if (enc is null) { ns.Write(tmp, 0, n); continue; }
                        for (int o = 0; o < n;)
                        {
                            int take = Math.Min(n - o, frame.Length - fill);
                            Buffer.BlockCopy(tmp, o, frame, fill, take); fill += take; o += take;
                            if (fill < frame.Length) continue;
                            fill = 0;
                            Buffer.BlockCopy(frame, 0, pcmS, 0, frame.Length);
                            int len = enc.Encode(pcmS, 960, pkt.AsSpan(2), 1500);
                            pkt[0] = (byte)len; pkt[1] = (byte)(len >> 8);
                            ns.Write(pkt, 0, len + 2);
                        }
                    }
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
        public string Host = "", Url = "", Token = ""; public string? Bt;
        public CancellationTokenSource Cts = new();
        public volatile string State = "connecting";
        public volatile GainLimiterProvider? Gain;
        public string LastError = "";
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Source> sources = new(StringComparer.OrdinalIgnoreCase);

    public AudioReceiver() { SettingsStore.Changed += () => { foreach (var s in sources.Values) if (s.Gain is { } g) g.Gain = (float)SettingsStore.Current.Gain; }; }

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

                var cfg = SettingsStore.Current;
                var (pre, wasapi, max) = SettingsStore.Profile(cfg.Latency);
                if (opus) { pre = Math.Max(pre, 200); max = Math.Max(max, 450); }      // Bluetooth entrega a ráfagas (huecos de ~250 ms): colchón de 200 ms, y si el retraso pasa de 450 ms se recorta de golpe
                const int bytesPerMs = 192;                           // 48000 Hz x 2 canales x 16 bits
                var fmt = new WaveFormat(48000, 16, 2);
                var buf = new BufferedWaveProvider(fmt) { BufferDuration = TimeSpan.FromMilliseconds(max * 3), DiscardOnBufferOverflow = true, ReadFully = false };
                var jitter = new JitterBufferProvider(buf, pre * bytesPerMs);
                var g = new GainLimiterProvider(jitter.ToSampleProvider()) { Gain = (float)cfg.Gain };
                src.Gain = g;
                using var output = new WasapiOut(AudioClientShareMode.Shared, wasapi);
                output.Init(new SampleToWaveProvider16(g)); output.Play();
                src.State = "connected";

                var tmp = new byte[16384]; int have = 0;
                var dec = opus ? OpusCodecFactory.CreateDecoder(48000, 2) : null;
                var hdr = new byte[2]; var pk = new byte[1502]; var pcmS = new short[1920];
                // Diagnóstico del audio (una línea cada 10 s en desktop.log): paquetes recibidos, hueco máximo entre ellos, cortes del colchón y retraso.
                long statT = Stopwatch.GetTimestamp(), lastPkt = statT; int statN = 0, statGap = 0, lastUnder = 0;
                string kind = opus ? "bluetooth" : "red";
                while (!ct.IsCancellationRequested)
                {
                    if (dec is not null)
                    {
                        await DesktopServer.ReadExact(ns, hdr, 2, ct);
                        int len = hdr[0] | hdr[1] << 8;
                        if (len is 0 or > 1500) throw new IOException("paquete no válido");
                        await DesktopServer.ReadExact(ns, pk, len, ct);
                        statN++;
                        int got = dec.Decode(pk.AsSpan(0, len), pcmS, 960, false);
                        Buffer.BlockCopy(pcmS, 0, tmp, 0, got * 4);
                        buf.AddSamples(tmp, 0, got * 4);
                    }
                    else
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
                    }
                    long nowT = Stopwatch.GetTimestamp();
                    statGap = Math.Max(statGap, (int)((nowT - lastPkt) * 1000 / Stopwatch.Frequency)); lastPkt = nowT; if (dec is null) statN++;
                    if (nowT - statT > 10 * Stopwatch.Frequency)
                    {
                        Diag.Log($"audio {kind} de {src.Host}: {statN / 10.0:0.0} bloques/s, hueco máximo {statGap} ms, cortes {jitter.Underruns - lastUnder}, colchón {buf.BufferedDuration.TotalMilliseconds:0} ms");
                        statT = nowT; statN = 0; statGap = 0; lastUnder = jitter.Underruns;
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
            catch (Exception e)
            {
                var msg = $"audio de {src.Host}: {e.GetType().Name}: {e.Message}";
                if (msg != src.LastError) { src.LastError = msg; Diag.Log(msg); }       // el motivo de cada corte, sin repetir el mismo
            }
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
                    foreach (var p in peers) if (!receiver.IsListening(p.Host)) receiver.Start(p.Host, p.Url, p.Token, p.Bt);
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
