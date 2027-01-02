using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace AudioLan;

public record Rect(int X, int Y, int W, int H);

public static class Diag
{
    public static void Log(string m)
    {
        try
        {
            var dir = Environment.GetEnvironmentVariable("AUDIOLAN_DATA") ?? Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "audiolan");
            File.AppendAllText(Path.Combine(dir, "desktop.log"), $"{DateTime.Now:HH:mm:ss} {m}\n");
        }
        catch { }
    }
}

// ---- Monitores: cuál se comparte y cómo se traduce el ratón (mismo criterio que en Windows) ----
public class CaptureTarget
{
    public List<Rect> Monitors { get; private set; } = new();     // el principal va primero
    public Rect Virtual { get; private set; } = new(0, 0, 0, 0);
    int index, version;
    public int Version => Volatile.Read(ref version);
    public int Index => Volatile.Read(ref index);

    // `xrandr --listmonitors`:  " 0: +*HDMI-1 1920/527x1080/296+0+0  HDMI-1"
    public static List<Rect> ParseXrandr(string text)
    {
        var list = new List<(Rect R, bool Primary)>();
        foreach (var line in text.Split('\n'))
        {
            var m = Regex.Match(line, @"^\s*\d+:\s+(?<flags>[+*]*)\S*\s+(?<w>\d+)/\d+x(?<h>\d+)/\d+\+(?<x>-?\d+)\+(?<y>-?\d+)");
            if (!m.Success) continue;
            var f = Regex.Match(line, @"^\s*\d+:\s+(?<flags>[+*]*)").Groups["flags"].Value;
            list.Add((new Rect(int.Parse(m.Groups["x"].Value), int.Parse(m.Groups["y"].Value), int.Parse(m.Groups["w"].Value), int.Parse(m.Groups["h"].Value)), f.Contains('*')));
        }
        return list.Where(x => x.R.W > 0 && x.R.H > 0).OrderByDescending(x => x.Primary).ThenBy(x => x.R.X).ThenBy(x => x.R.Y).Select(x => x.R).ToList();
    }

    static List<Rect> Enumerate()
    {
        var list = ParseXrandr(Pulse.Run("xrandr", "--listmonitors") ?? "");
        if (list.Count == 0)
        {
            var d = X.XOpenDisplay(null);
            if (d != IntPtr.Zero) { try { int s = X.XDefaultScreen(d); list.Add(new Rect(0, 0, X.XDisplayWidth(d, s), X.XDisplayHeight(d, s))); } finally { X.XCloseDisplay(d); } }
        }
        return list;
    }

    void Apply(List<Rect> mons)
    {
        Monitors = mons;
        if (mons.Count == 0) { Virtual = new(0, 0, 0, 0); return; }
        int x0 = mons.Min(m => m.X), y0 = mons.Min(m => m.Y), x1 = mons.Max(m => m.X + m.W), y1 = mons.Max(m => m.Y + m.H);
        Virtual = new Rect(x0, y0, x1 - x0, y1 - y0);
    }

    public static CaptureTarget Create() { var t = new CaptureTarget(); t.Apply(Enumerate()); return t; }

    public void Refresh()
    {
        var before = Current(); var mons = Enumerate();
        if (mons.Count == 0) return;
        Apply(mons);
        if (Index > Monitors.Count || (Monitors.Count < 2 && Index > 0)) Volatile.Write(ref index, 0);
        if (Current() != before) Interlocked.Increment(ref version);
    }

    // Índices 0..n-1 = cada monitor; n = todos juntos.
    public Rect Current() => Index < Monitors.Count ? Monitors[Index] : Virtual;

    public void Select(int i)
    {
        if (i < 0 || i > Monitors.Count || Monitors.Count < 2 && i > 0) return;
        Volatile.Write(ref index, i); Interlocked.Increment(ref version);
    }

    public string Describe() => $"{Index};" + string.Join("|", Monitors.Select((m, i) => $"{m.X},{m.Y},{m.W},{m.H},{(i == 0 ? 1 : 0)}"));
}

// ---- Captura de pantalla por bloques (XGetImage + JPEG con Skia) ----
public static unsafe class ScreenGrab
{
    public static void Send(Stream ns, byte type, byte[] payload)
    {
        Span<byte> hdr = stackalloc byte[5];
        hdr[0] = type; BinaryPrimitives.WriteInt32LittleEndian(hdr[1..], payload.Length);
        lock (ns) { ns.Write(hdr); ns.Write(payload); }
    }

    // JPEG de un trozo de un búfer BGRA.
    public static byte[] EncodeJpeg(byte[] bgra, int stride, int x, int y, int w, int h, int quality)
    {
        fixed (byte* p = bgra)
        {
            using var pm = new SKPixmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), (IntPtr)(p + (long)y * stride + x * 4L), stride);
            using var data = pm.Encode(new SKJpegEncoderOptions(quality, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore));
            return data.ToArray();
        }
    }

    // Copia un rectángulo de la pantalla al búfer `dst` (BGRA, w*4 por fila). Devuelve false si X no entrega la imagen.
    static bool Grab(IntPtr dpy, IntPtr root, Rect r, byte[] dst)
    {
        var img = X.XGetImage(dpy, root, r.X, r.Y, (uint)r.W, (uint)r.H, ulong.MaxValue, 2 /* ZPixmap */);
        if (img == IntPtr.Zero) return false;
        try
        {
            var xi = Marshal.PtrToStructure<X.XImage>(img);
            if (xi.bits_per_pixel != 32) { Diag.Log($"formato de pantalla no soportado: {xi.bits_per_pixel} bpp"); return false; }
            int rowBytes = r.W * 4;
            for (int y = 0; y < r.H; y++) Marshal.Copy(xi.data + y * xi.bytes_per_line, dst, y * rowBytes, rowBytes);
            return true;
        }
        finally { X.XDestroyImage(img); }
    }

    public static void StreamLoop(Stream ns, CaptureTarget target, CancellationToken ct, bool low = false)
    {
        const int T = 128;
        var dpy = X.XOpenDisplay(null);
        if (dpy == IntPtr.Zero) { Diag.Log("captura: no se pudo abrir X11"); return; }
        var root = X.XDefaultRootWindow(dpy);
        byte[] prev = Array.Empty<byte>(), now = Array.Empty<byte>();
        Rect rect = new(0, 0, 0, 0); int applied = -1; bool first = true;
        int q = 40; long sendMs = 0;                 // calidad JPEG del modo de poco ancho de banda: se adapta a lo que tarda el envío
        try
        {
            while (!ct.IsCancellationRequested)
            {
                long t0 = Stopwatch.GetTimestamp();
                if (target.Version != applied)            // otro monitor: se rehacen los búferes y se envía un fotograma completo
                {
                    applied = target.Version; rect = target.Current();
                    prev = new byte[rect.W * 4 * rect.H]; now = new byte[prev.Length]; first = true;
                }
                int w = rect.W, h = rect.H, stride = w * 4, tilesX = (w + T - 1) / T, tilesY = (h + T - 1) / T;
                if (!Grab(dpy, root, rect, now)) { Thread.Sleep(200); continue; }

                var changed = new List<Rect>();
                if (!first)
                {
                    for (int ty = 0; ty < tilesY; ty++)
                        for (int tx = 0; tx < tilesX; tx++)
                        {
                            int x0 = tx * T, y0 = ty * T, tw = Math.Min(T, w - x0), th = Math.Min(T, h - y0);
                            for (int r = y0; r < y0 + th; r++)
                            {
                                int o = r * stride + x0 * 4;
                                if (!new ReadOnlySpan<byte>(now, o, tw * 4).SequenceEqual(new ReadOnlySpan<byte>(prev, o, tw * 4)))
                                { changed.Add(new Rect(x0, y0, tw, th)); break; }
                            }
                        }
                }

                if (first || changed.Count > tilesX * tilesY * 0.45) { long s0 = Stopwatch.GetTimestamp(); Send(ns, 1, EncodeJpeg(now, stride, 0, 0, w, h, low ? q : 65)); first = false; sendMs = (Stopwatch.GetTimestamp() - s0) * 1000 / Stopwatch.Frequency; }
                else if (changed.Count > 0)
                {
                    using var ms = new MemoryStream(); using var bw = new BinaryWriter(ms);
                    bw.Write((ushort)changed.Count);
                    foreach (var r in changed)
                    {
                        var jpg = EncodeJpeg(now, stride, r.X, r.Y, r.W, r.H, low ? q + 5 : 72);
                        bw.Write((ushort)r.X); bw.Write((ushort)r.Y); bw.Write(jpg.Length); bw.Write(jpg);
                    }
                    long s0 = Stopwatch.GetTimestamp(); Send(ns, 2, ms.ToArray()); sendMs = (Stopwatch.GetTimestamp() - s0) * 1000 / Stopwatch.Frequency;
                }
                if (low) { if (sendMs > 250) q = Math.Max(15, q - 6); else if (sendMs < 80) q = Math.Min(40, q + 2); }       // calidad adaptable al enlace
                (prev, now) = (now, prev);

                if (changed.Count == 0) { Thread.Sleep(15); continue; }
                int spent = (int)((Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency);
                int minMs = low ? 100 : 33;                        // unos 30 fotogramas por segundo como máximo (10 por Bluetooth)
                if (spent < minMs) Thread.Sleep(minMs - spent);
            }
        }
        catch (Exception e) { Diag.Log("captura: " + e); }
        finally { X.XCloseDisplay(dpy); }
    }
}

// Portapapeles de texto compartido mientras dura la sesión (con xclip). Solo texto y hasta 1 MB.
public class HostClipboard
{
    public const int Max = 1_000_000;
    string? last;
    public static bool Available => Pulse.Run("xclip", "-version") is not null || File.Exists("/usr/bin/xclip");
    public HostClipboard() { last = ReadText(); }          // lo que ya había al conectar no se envía

    static string? ReadText() => Pulse.Run("xclip", "-selection", "clipboard", "-o");

    public async Task Watch(Stream ns, CancellationToken ct)
    {
        if (!Available) return;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(500, ct);
                var t = await Task.Run(ReadText, ct);
                if (string.IsNullOrEmpty(t) || t == last) continue;
                var bytes = Encoding.UTF8.GetBytes(t);
                if (bytes.Length > Max) continue;
                last = t; ScreenGrab.Send(ns, 3, bytes);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { Diag.Log("portapapeles: " + e.Message); }
    }

    public void Receive(string text)
    {
        last = text;
        try
        {
            var psi = Pulse.Psi("xclip", "-selection", "clipboard", "-i"); psi.RedirectStandardInput = true;
            using var p = Process.Start(psi);
            if (p is null) return;
            p.StandardInput.Write(text); p.StandardInput.Close();      // xclip se queda en segundo plano sirviendo el contenido
        }
        catch (Exception e) { Diag.Log("portapapeles: " + e.Message); }
    }
}

// ---- Servidor de escritorio (TCP 5059): mismo protocolo que la versión de Windows ----
public class DesktopServer : BackgroundService
{
    public const int Port = 5059;
    // Solo para pruebas: permite levantar una segunda copia en otro puerto sin chocar con la instalada.
    public static readonly int ListenPort = int.TryParse(Environment.GetEnvironmentVariable("AUDIOLAN_DESKTOP_PORT"), out var testPort) && testPort is > 1024 and < 65536 ? testPort : Port;
    readonly string token;
    int active;
    public DesktopServer(string token) { this.token = token; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await TcpServe.Run(ListenPort, "escritorio remoto", c => Serve(c, ct), ct);
    }

    static string Clean(string s) => new string(s.Where(ch => !char.IsControl(ch)).ToArray()).Trim() is { Length: > 0 } t ? (t.Length > 40 ? t[..40] : t) : "otro equipo";
    static Task Write(NetworkStream ns, string line) => ns.WriteAsync(Encoding.ASCII.GetBytes(line)).AsTask();

    async Task Serve(TcpClient c, CancellationToken ct)
    {
        using var _c = c;
        c.NoDelay = true; c.SendTimeout = 5000;
        var ns = c.GetStream();
        string viewer; bool low = false;
        try
        {
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(ct); hs.CancelAfter(4000);
            var hello = await AudioSender.ReadLine(ns, hs.Token);
            if (hello is not ("AUDIOLAN-DESK1" or "AUDIOLAN-DESK2")) return;
            var given = await AudioSender.ReadLine(ns, hs.Token) ?? "";
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token))) return;
            viewer = Clean(await AudioSender.ReadLine(ns, hs.Token) ?? "");
            if (hello == "AUDIOLAN-DESK2") low = await AudioSender.ReadLine(ns, hs.Token) == "1";
            if (low) c.SendBufferSize = 32768;      // enlace lento (Bluetooth o túnel): una cola grande guardaría segundos de imagen y todo se vería con retraso
        }
        catch { return; }

        if (Interlocked.CompareExchange(ref active, 1, 0) != 0) { try { await Write(ns, "DESK-BUSY\n"); } catch { } return; }
        X11Injector? inj = null; IDisposable? banner = null;
        try
        {
            if (!X.Available()) { Diag.Log("sin X11 (¿sesión Wayland?): " + X.SessionType()); await Write(ns, "DESK-NOSCREEN\n"); return; }
            // Nada se comparte hasta que la persona delante de esta PC acepta.
            bool allowed = SettingsStore.Current.Unattended == true || (UiBridge.AskConsent is { } ask && await ask(viewer));
            if (!allowed) { await Write(ns, "DESK-DENIED\n"); return; }

            var target = CaptureTarget.Create(); var r0 = target.Current();
            if (r0.W < 64 || r0.H < 64) { Diag.Log($"tamaño de pantalla no válido {r0.W}x{r0.H}"); await Write(ns, "DESK-NOSCREEN\n"); return; }
            inj = new X11Injector { Monitor = () => { var m = target.Current(); return (m.X, m.Y, m.W, m.H); } };
            Diag.Log($"sesión de {viewer} aceptada{(SettingsStore.Current.Unattended == true ? " (sin preguntar)" : "")}, {r0.W}x{r0.H}");
            await Write(ns, $"DESK-OK {r0.W} {r0.H}\n");
            ScreenGrab.Send(ns, 4, Encoding.UTF8.GetBytes(target.Describe()));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (SettingsStore.Current.HideBanner != true) banner = UiBridge.ShowBanner?.Invoke(viewer, () => cts.Cancel());       // el aviso se puede ocultar en Ajustes

            var clip = new HostClipboard();
            var stream = Task.Run(() => ScreenGrab.StreamLoop(ns, target, cts.Token, low));
            var input = Task.Run(() => ReadInput(ns, inj, clip, target, cts.Token));
            var watch = Task.Run(() => clip.Watch(ns, cts.Token));
            await Task.WhenAny(stream, input);
            cts.Cancel();
            try { await Task.WhenAll(stream, input, watch); } catch { }
        }
        catch (Exception e) { Diag.Log("sesión: " + e.Message); }
        finally
        {
            try { banner?.Dispose(); } catch { }
            try { inj?.Dispose(); } catch { }
            Interlocked.Exchange(ref active, 0);
        }
    }

    static async Task ReadExact(Stream ns, byte[] buf, int n, CancellationToken ct)
    {
        int got = 0;
        while (got < n)
        {
            int r = await ns.ReadAsync(buf.AsMemory(got, n - got), ct);
            if (r == 0) throw new EndOfStreamException();
            got += r;
        }
    }

    static async Task ReadInput(NetworkStream ns, X11Injector inj, HostClipboard clip, CaptureTarget target, CancellationToken ct)
    {
        var b = new byte[8];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await ReadExact(ns, b, 1, ct);
                byte op = b[0];
                if (op == 5)
                {
                    await ReadExact(ns, b, 4, ct);
                    int len = BinaryPrimitives.ReadInt32LittleEndian(b);
                    if (len < 0 || len > HostClipboard.Max) return;
                    var data = new byte[len]; await ReadExact(ns, data, len, ct);
                    clip.Receive(Encoding.UTF8.GetString(data));
                    continue;
                }
                int n = op switch { 1 => 4, 2 => 2, 3 => 2, 4 => 4, 6 => 1, 7 => 0, _ => -1 };
                if (n < 0) return;
                var pl = new byte[n]; if (n > 0) await ReadExact(ns, pl, n, ct);
                switch (op)
                {
                    case 1: inj.Move(BinaryPrimitives.ReadUInt16LittleEndian(pl), BinaryPrimitives.ReadUInt16LittleEndian(pl.AsSpan(2))); break;
                    case 2: inj.Button(pl[0], pl[1] != 0); break;
                    case 3: inj.Wheel(BinaryPrimitives.ReadInt16LittleEndian(pl)); break;
                    case 4: inj.Key(pl[0] != 0, BinaryPrimitives.ReadUInt16LittleEndian(pl.AsSpan(1)), (pl[3] & 1) != 0); break;
                    case 6: target.Select(pl[0]); break;
                    case 7: target.Refresh(); ScreenGrab.Send(ns, 4, Encoding.UTF8.GetBytes(target.Describe())); break;
                }
            }
        }
        catch { }
    }
}
