using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace AudioLan;

public static class Shared { public static PeerStore Store = null!; }

// ---------------------------------------------------------------------------------------------
// Protocolo (TCP, puerto 5059). El visor abre la conexión y envía tres líneas:
//   AUDIOLAN-DESK1 \n <token> \n <nombre del visor> \n
// Por Bluetooth el visor usa AUDIOLAN-DESK2 y añade una cuarta línea (1 = poco ancho de banda: JPEG más comprimido y menos fotogramas).
// La PC remota responde DESK-OK <ancho> <alto> (tras aceptar el usuario), DESK-DENIED o DESK-BUSY.
// Después: remota -> visor  [tipo u8][longitud i32][datos]   tipo 1 = fotograma completo (JPEG)
//                                                            tipo 2 = bloques cambiados (u16 n, n x {u16 x, u16 y, i32 len, JPEG})
//          visor -> remota  1: mover (u16 x, u16 y, normalizado 0..65535)   2: botón (u8 b, u8 abajo)
//                           3: rueda (i16)   4: tecla (u8 abajo, u16 vk, u8 extendida)
// ---------------------------------------------------------------------------------------------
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
    static Task Write(NetworkStream ns, string line, CancellationToken ct = default) => ns.WriteAsync(Encoding.ASCII.GetBytes(line), ct).AsTask();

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
        var inj = new InputInjector();
        ControlBanner? banner = null;
        try
        {
            // Nada se comparte hasta que la persona delante de esta PC acepta.
            bool allowed = SettingsStore.Current.Unattended == true || Tray.Ui(() => { using var d = new ConsentForm(viewer); return d.ShowDialog() == DialogResult.OK; });
            if (!allowed) { await Write(ns, "DESK-DENIED\n"); return; }

            // Con el componente de administrador activo, la captura y el teclado los hace él (ve también los avisos de UAC).
            var helper = await HelperClient.TryOpen();
            CaptureTarget? target = null; int w, h;
            if (helper.Pipe is not null) { w = helper.W; h = helper.H; }
            else
            {
                target = CaptureTarget.Create();
                var r0 = target.Current(); w = r0.Width; h = r0.Height;
                if (w < 64 || h < 64) { Diag.Log($"tamaño de pantalla no válido {w}x{h}"); await Write(ns, "DESK-NOSCREEN\n"); return; }
                inj.Target = target;
            }
            Diag.Log($"sesión de {viewer} aceptada{(SettingsStore.Current.Unattended == true ? " (sin preguntar)" : "")}, {(helper.Pipe is not null ? "modo administrador" : "modo normal")}, {w}x{h}");
            await Write(ns, $"DESK-OK {w} {h}\n");
            if (target is not null) ScreenGrab.Send(ns, 4, Encoding.UTF8.GetBytes(target.Describe()));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (SettingsStore.Current.HideBanner != true)       // el aviso se puede ocultar en Ajustes
                banner = Tray.Ui(() => { var b = new ControlBanner(viewer, () => cts.Cancel()); b.Show(); return b; });

            Task stream;
            if (helper.Pipe is { } pipe) stream = Task.Run(() => HelperClient.Pump(pipe, ns, cts.Token));
            else stream = Task.Run(() => ScreenGrab.StreamLoop(ns, target!, false, () => HelperAdmin.NoticeText(helper.Why), cts.Token, low));
            var clip = new HostClipboard();
            var input = Task.Run(() => ReadInput(ns, inj, clip, target, helper.Pipe, cts.Token));
            var watch = Task.Run(() => clip.Watch(ns, cts.Token));
            await Task.WhenAny(stream, input);
            cts.Cancel(); helper.Pipe?.Dispose();
            try { await Task.WhenAll(stream, input, watch); } catch { }
        }
        catch { }
        finally
        {
            try { if (banner is not null) Tray.Ui(() => { banner.Close(); return 0; }); } catch { }
            inj.ReleaseAll();
            Interlocked.Exchange(ref active, 0);
        }
    }

    public static async Task ReadExact(Stream ns, byte[] buf, int n, CancellationToken ct)
    {
        int got = 0;
        while (got < n)
        {
            int r = await ns.ReadAsync(buf.AsMemory(got, n - got), ct);
            if (r == 0) throw new EndOfStreamException();
            got += r;
        }
    }

    // Lee las órdenes del visor. Con 'fwd' (componente de administrador) se reenvían tal cual; si no, se ejecutan aquí.
    public static async Task ReadInput(Stream ns, InputInjector inj, HostClipboard? clip, CaptureTarget? target, Stream? fwd, CancellationToken ct)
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
                    clip?.Receive(Encoding.UTF8.GetString(data));
                    continue;
                }
                int n = op switch { 1 => 4, 2 => 2, 3 => 2, 4 => 4, 6 => 1, 7 => 0, _ => -1 };
                if (n < 0) return;
                var pl = new byte[n]; if (n > 0) await ReadExact(ns, pl, n, ct);
                if (fwd is not null)
                {
                    var pkt = new byte[n + 1]; pkt[0] = op; pl.CopyTo(pkt, 1);
                    lock (fwd) fwd.Write(pkt);
                    continue;
                }
                switch (op)
                {
                    case 1: inj.Move(BinaryPrimitives.ReadUInt16LittleEndian(pl), BinaryPrimitives.ReadUInt16LittleEndian(pl.AsSpan(2))); break;
                    case 2: inj.Button(pl[0], pl[1] != 0); break;
                    case 3: inj.Wheel(BinaryPrimitives.ReadInt16LittleEndian(pl)); break;
                    case 4: inj.Key(pl[0] != 0, BinaryPrimitives.ReadUInt16LittleEndian(pl.AsSpan(1)), (pl[3] & 1) != 0); break;
                    case 6: target?.Select(pl[0]); break;
                    case 7: if (target is not null) { target.Refresh(); ScreenGrab.Send(ns, 4, Encoding.UTF8.GetBytes(target.Describe())); } break;
                }
            }
        }
        catch { }
    }
}

// ---- Monitores: cuál se comparte y cómo se traduce el ratón ----
public class CaptureTarget
{
    delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int l, t, r, b; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr h, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);

    public List<Rectangle> Monitors { get; private set; } = new();   // el principal va primero
    public Rectangle Virtual { get; private set; }
    int index, version;
    public int Version => Volatile.Read(ref version);
    public int Index => Volatile.Read(ref index);

    // Se enumera en un hilo con DPI real para obtener píxeles físicos, no escalados.
    static List<Rectangle> Enumerate()
    {
        var result = new List<Rectangle>();
        var th = new Thread(() =>
        {
            SetThreadDpiAwarenessContext(new IntPtr(-4));
            var list = new List<(Rectangle R, bool Primary)>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hm, IntPtr dc, ref RECT r, IntPtr d) =>
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                bool prim = GetMonitorInfo(hm, ref mi) && (mi.dwFlags & 1) != 0;
                list.Add((Rectangle.FromLTRB(r.l, r.t, r.r, r.b), prim));
                return true;
            }, IntPtr.Zero);
            result = list.OrderByDescending(x => x.Primary).ThenBy(x => x.R.X).ThenBy(x => x.R.Y).Select(x => x.R).Where(r => r.Width > 0 && r.Height > 0).ToList();
        });
        th.Start(); th.Join();
        if (result.Count == 0) { var (w, h) = ScreenGrab.Size(); if (w > 0 && h > 0) result.Add(new Rectangle(0, 0, w, h)); }
        return result;
    }

    void Apply(List<Rectangle> mons)
    {
        Monitors = mons;
        Virtual = mons.Count == 0 ? Rectangle.Empty : mons.Aggregate(Rectangle.Union);
    }

    public static CaptureTarget Create() { var t = new CaptureTarget(); t.Apply(Enumerate()); return t; }

    // Se llama cuando el visor abre el selector: recoge monitores conectados o quitados desde que empezó la sesión.
    public void Refresh()
    {
        var before = Current(); var mons = Enumerate();
        if (mons.Count == 0) return;
        Apply(mons);
        if (Index > Monitors.Count || (Monitors.Count < 2 && Index > 0)) Volatile.Write(ref index, 0);
        if (Current() != before) Interlocked.Increment(ref version);      // el monitor elegido cambió de sitio o tamaño
    }

    // Índices 0..n-1 = cada monitor; n = todos juntos.
    public Rectangle Current() => Index < Monitors.Count ? Monitors[Index] : Virtual;

    public void Select(int i)
    {
        if (i < 0 || i > Monitors.Count || Monitors.Count < 2 && i > 0) return;
        Volatile.Write(ref index, i); Interlocked.Increment(ref version);
    }

    public string Describe() => $"{Index};" + string.Join("|", Monitors.Select((m, i) => $"{m.X},{m.Y},{m.Width},{m.Height},{(i == 0 ? 1 : 0)}"));
}

// ---- Captura de pantalla por bloques ----
public static class ScreenGrab
{
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    static readonly IntPtr PerMonitorV2 = new(-4);
    static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.MimeType == "image/jpeg");

    // Tamaño real en píxeles (el hilo se declara consciente del DPI para no recibir cifras escaladas).
    public static (int W, int H) Size()
    {
        (int, int) r = default;
        var t = new Thread(() => { SetThreadDpiAwarenessContext(PerMonitorV2); r = (GetSystemMetrics(0), GetSystemMetrics(1)); });
        t.Start(); t.Join();
        return r;
    }

    static byte[] Encode(Image img, long quality)
    {
        using var ms = new MemoryStream();
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        img.Save(ms, Jpeg, ep);
        return ms.ToArray();
    }

    public static void Send(Stream ns, byte type, byte[] payload)
    {
        Span<byte> hdr = stackalloc byte[5];
        hdr[0] = type; BinaryPrimitives.WriteInt32LittleEndian(hdr[1..], payload.Length);
        lock (ns) { ns.Write(hdr); ns.Write(payload); }
    }

    public static void StreamLoop(Stream ns, CaptureTarget target, bool privileged, Func<string> noticeText, CancellationToken ct, bool low = false)
    {
        SetThreadDpiAwarenessContext(PerMonitorV2);
        const int T = 128;
        Bitmap? cur = null; Graphics? g = null;
        byte[] prev = Array.Empty<byte>(), now = Array.Empty<byte>();
        Rectangle rect = Rectangle.Empty; int applied = -1;
        bool first = true, notified = false;
        int q = 40; long sendMs = 0;                 // calidad JPEG del modo de poco ancho de banda: se adapta a lo que tarda el envío
        try
        {
            while (!ct.IsCancellationRequested)
            {
                long t0 = Stopwatch.GetTimestamp();
                if (target.Version != applied)            // otro monitor: se rehacen los búferes y se envía un fotograma completo
                {
                    applied = target.Version; rect = target.Current();
                    g?.Dispose(); cur?.Dispose();
                    cur = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb); g = Graphics.FromImage(cur);
                    prev = new byte[rect.Width * 4 * rect.Height]; now = new byte[prev.Length]; first = true;
                }
                int w = rect.Width, h = rect.Height, stride = w * 4, tilesX = (w + T - 1) / T, tilesY = (h + T - 1) / T;

                // Avisos de administrador (UAC) y pantalla de bloqueo viven en un escritorio protegido: sin el componente
                // de administrador no se pueden capturar. La sesión sigue abierta y se avisa en el visor.
                if (privileged) { if (!DesktopSwitch.Attach()) { Thread.Sleep(200); continue; } }
                else if (!DesktopSwitch.InputAccessible())
                {
                    if (!notified) { notified = true; Send(ns, 8, Encoding.UTF8.GetBytes(noticeText())); }
                    Thread.Sleep(250); continue;
                }
                if (notified) { notified = false; first = true; Send(ns, 8, Array.Empty<byte>()); }

                try
                {
                    var dst = g!.GetHdc(); var src = GetDC(IntPtr.Zero);
                    bool ok;
                    try { ok = BitBlt(dst, 0, 0, w, h, src, rect.X, rect.Y, 0x00CC0020 | 0x40000000); }      // SRCCOPY | CAPTUREBLT: incluye ventanas con transparencia
                    finally { ReleaseDC(IntPtr.Zero, src); g.ReleaseHdc(dst); }
                    if (!ok) { Thread.Sleep(150); continue; }
                    var bd = cur!.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        if (bd.Stride == stride) Marshal.Copy(bd.Scan0, now, 0, now.Length);
                        else for (int y = 0; y < h; y++) Marshal.Copy(bd.Scan0 + y * bd.Stride, now, y * stride, stride);
                    }
                    finally { cur.UnlockBits(bd); }
                }
                catch (Exception ex) when (ex is not IOException) { Diag.Log("captura (reintento): " + ex.Message); Thread.Sleep(250); continue; }

                var changed = new List<Rectangle>();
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
                                { changed.Add(new Rectangle(x0, y0, tw, th)); break; }
                            }
                        }
                }

                if (first || changed.Count > tilesX * tilesY * 0.45)
                {
                    long s0 = Stopwatch.GetTimestamp(); Send(ns, 1, Encode(cur, low ? q : 65)); first = false; sendMs = (Stopwatch.GetTimestamp() - s0) * 1000 / Stopwatch.Frequency;
                }
                else if (changed.Count > 0)
                {
                    using var ms = new MemoryStream(); using var bw = new BinaryWriter(ms);
                    bw.Write((ushort)changed.Count);
                    foreach (var r in changed)
                    {
                        using var tile = cur.Clone(r, PixelFormat.Format32bppArgb);
                        var jpg = Encode(tile, low ? q + 5 : 72);
                        bw.Write((ushort)r.X); bw.Write((ushort)r.Y); bw.Write(jpg.Length); bw.Write(jpg);
                    }
                    long s0 = Stopwatch.GetTimestamp(); Send(ns, 2, ms.ToArray()); sendMs = (Stopwatch.GetTimestamp() - s0) * 1000 / Stopwatch.Frequency;
                }
                if (low) { if (sendMs > 250) q = Math.Max(15, q - 6); else if (sendMs < 80) q = Math.Min(40, q + 2); }
                (prev, now) = (now, prev);

                if (changed.Count == 0) { Thread.Sleep(15); continue; }
                int spent = (int)((Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency);
                int minMs = low ? 100 : 33;                        // unos 30 fotogramas por segundo como máximo (10 por Bluetooth)
                if (spent < minMs) Thread.Sleep(minMs - spent);
            }
        }
        catch (Exception e) { Diag.Log("captura: " + e); }
        finally { g?.Dispose(); cur?.Dispose(); }
    }
}

// Portapapeles de texto compartido mientras dura la sesión. Solo texto y hasta 1 MB.
public class HostClipboard
{
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    public const int Max = 1_000_000;
    string? last; uint seq;
    public HostClipboard() { seq = GetClipboardSequenceNumber(); last = ReadText(); }   // lo que ya había al conectar no se envía

    static string? ReadText() { try { return Tray.Ui(() => Clipboard.ContainsText() ? Clipboard.GetText() : null); } catch { return null; } }

    public async Task Watch(NetworkStream ns, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(400, ct);
                var now = GetClipboardSequenceNumber();
                if (now == seq) continue;
                seq = now;
                var t = ReadText();
                if (string.IsNullOrEmpty(t) || t == last) continue;
                var bytes = Encoding.UTF8.GetBytes(t);
                if (bytes.Length > Max) continue;
                last = t;
                ScreenGrab.Send(ns, 3, bytes);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { Diag.Log("portapapeles: " + e.Message); }
    }

    public void Receive(string text)
    {
        last = text;
        try { Tray.Ui(() => { Clipboard.SetText(text); return 0; }); } catch (Exception e) { Diag.Log("portapapeles: " + e.Message); }
        seq = GetClipboardSequenceNumber();
    }
}

public static class Diag
{
    public static void Log(string m)
    {
        try { File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("AUDIOLAN_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioLan"), "desktop.log"), $"{DateTime.Now:HH:mm:ss} {m}\n"); } catch { }
    }
}

// ---- Inyección de ratón y teclado ----
public class InputInjector
{
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);

    readonly HashSet<(ushort Vk, bool Ext)> keys = new();
    readonly bool[] buttons = new bool[3];
    readonly object gate = new();

    public static bool AttachDesktop;      // solo en el componente de administrador: seguir al escritorio activo (UAC, bloqueo)
    static void Send(INPUT i) { if (AttachDesktop) DesktopSwitch.Attach(); SendInput(1, new[] { i }, Marshal.SizeOf<INPUT>()); }
    static INPUT Mouse(int dx, int dy, uint data, uint flags) => new() { type = 0, u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } } };

    public CaptureTarget? Target;

    // El visor envía la posición normalizada (0..65535) dentro del monitor compartido; se traduce al escritorio virtual completo.
    public void Move(int nx, int ny)
    {
        var mon = Target?.Current() ?? Rectangle.Empty; var vs = Target?.Virtual ?? Rectangle.Empty;
        if (mon.IsEmpty || vs.IsEmpty) { Send(Mouse(nx, ny, 0, 0x8001)); return; }
        double px = mon.X + nx / 65535.0 * (mon.Width - 1), py = mon.Y + ny / 65535.0 * (mon.Height - 1);
        int vx = (int)Math.Round((px - vs.X) * 65535.0 / Math.Max(1, vs.Width - 1)), vy = (int)Math.Round((py - vs.Y) * 65535.0 / Math.Max(1, vs.Height - 1));
        Send(Mouse(Math.Clamp(vx, 0, 65535), Math.Clamp(vy, 0, 65535), 0, 0x8001 | 0x4000));      // MOVE | ABSOLUTE | VIRTUALDESK
    }

    public void Button(int b, bool down)
    {
        if (b is < 0 or > 2) return;
        lock (gate) buttons[b] = down;
        uint f = b switch { 0 => down ? 0x2u : 0x4u, 1 => down ? 0x8u : 0x10u, _ => down ? 0x20u : 0x40u };
        Send(Mouse(0, 0, 0, f));
    }

    public void Wheel(int delta) => Send(Mouse(0, 0, unchecked((uint)delta), 0x800));

    public void Key(bool down, ushort vk, bool ext)
    {
        lock (gate) { if (down) keys.Add((vk, ext)); else keys.Remove((vk, ext)); }
        Send(new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKey(vk, 0), dwFlags = (ext ? 1u : 0u) | (down ? 0u : 2u) } } });
    }

    // Al terminar la sesión no puede quedar ninguna tecla ni botón pulsado.
    public void ReleaseAll()
    {
        (ushort, bool)[] ks; bool[] bs;
        lock (gate) { ks = keys.ToArray(); bs = (bool[])buttons.Clone(); keys.Clear(); Array.Clear(buttons); }
        foreach (var (vk, ext) in ks) Key(false, vk, ext);
        for (int i = 0; i < 3; i++) if (bs[i]) Button(i, false);
    }
}

// ---- Aviso de petición en la PC que será controlada ----
public class ConsentForm : Form
{
    int left = 30;
    readonly Label count;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };

    public ConsentForm(string viewer)
    {
        Icon = AppIcon.Window; Text = "AudioLan · Solicitud de control"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        TopMost = true; StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(460, 210);
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(9.5f);
        var card = new RoundPanel { Left = 16, Top = 16, Width = 428, Height = 178 };
        var title = Theme.Lbl("Control remoto", Theme.F(8, FontStyle.Bold), Theme.Muted, card.Fill, 20, 16, 300, 16); 
        var msg = Theme.Lbl($"{viewer} quiere ver y controlar esta PC.", Theme.F(12, FontStyle.Bold), Theme.Text, card.Fill, 20, 40, 390, 52);
        count = Theme.Lbl("", Theme.F(9), Theme.Muted, card.Fill, 20, 96, 390, 18);
        var allow = new TextButton("Permitir", 180, true) { Left = 20, Top = 128 };
        var deny = new TextButton("Rechazar", 180) { Left = 216, Top = 128 };
        allow.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        deny.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        card.Controls.AddRange(new Control[] { title, msg, count, allow, deny });
        Controls.Add(card);
        CancelButton = null;
        timer.Tick += (_, _) => { if (--left <= 0) { DialogResult = DialogResult.Cancel; Close(); } else Tick(); };
        Tick();
        Shown += (_, _) => { timer.Start(); Activate(); };
    }

    void Tick() => count.Text = $"Si no respondes, se rechazará en {left} s.";
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }
    protected override void OnFormClosed(FormClosedEventArgs e) { timer.Dispose(); base.OnFormClosed(e); }
}

// ---- Indicador permanente mientras alguien controla esta PC ----
public class ControlBanner : Form
{
    readonly string text;
    public ControlBanner(string viewer, Action stop)
    {
        text = $"{viewer} está controlando esta PC";
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; TopMost = true; ShowInTaskbar = false;
        BackColor = Theme.Card; Size = new Size(430, 46); DoubleBuffered = true; Text = "AudioLan control remoto";
        var btn = new TextButton("Detener", 90, true) { Left = Width - 100, Top = 8, Height = 30 };
        btn.Click += (_, _) => stop();
        Controls.Add(btn);
        var wa = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + 8);
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80; return cp; } }
    protected override void OnResize(EventArgs e) { base.OnResize(e); using var p = Theme.Round(new RectangleF(0, 0, Width, Height), 12); Region = new Region(p); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var pen = new Pen(Theme.Bad, 2)) using (var p = Theme.Round(new RectangleF(1, 1, Width - 2, Height - 2), 11)) g.DrawPath(pen, p);
        using (var b = new SolidBrush(Theme.Bad)) g.FillEllipse(b, 16, 17, 12, 12);
        TextRenderer.DrawText(g, text, Theme.F(10, FontStyle.Bold), new Rectangle(38, 0, Width - 150, Height), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}
