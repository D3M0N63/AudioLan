using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;

namespace AudioLan;

// Ventana que muestra el escritorio de otra PC y le envía ratón y teclado (mismo protocolo que la versión de Windows).
public class DesktopViewerWindow : Window
{
    readonly string host; readonly CancellationTokenSource cts = new();
    readonly object sendLock = new(), frameLock = new();
    readonly Image view = new() { Stretch = Stretch.Uniform };
    readonly TextBlock status = T.Label("Conectando…", 15, FontWeight.Normal, T.Muted);
    readonly TextBlock noticeText = T.Label("", 13.5);
    readonly Border noticeBox, bar; readonly Button monBtn;
    readonly HashSet<int> held = new(); readonly bool[] buttons = new bool[3];
    SKBitmap? back; WriteableBitmap? shown; NetworkStream? ns;
    volatile bool live, dirty;
    long lastMove, barShownAt;
    int monCur; readonly List<(int X, int Y, int W, int H)> mons = new();
    string? lastClip; readonly DispatcherTimer clipTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer paintTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    WindowState prevState;

    public DesktopViewerWindow(string host, string url, string token, string? bt = null)
    {
        this.host = host;
        Title = $"Escritorio · {host}  ·  Ctrl+Alt+F: pantalla completa  ·  Ctrl+Alt+Q: cerrar  ·  Ctrl+Alt+1…9: monitor"; Icon = new WindowIcon(T.Logo);
        Width = 1100; Height = 680; MinWidth = 480; MinHeight = 320; Background = Brushes.Black; WindowStartupLocation = WindowStartupLocation.CenterScreen;

        monBtn = T.Btn("Monitor ▾", false, 36); monBtn.IsVisible = false; monBtn.Margin = new Thickness(0, 0, 8, 0);
        monBtn.Click += (_, _) => OpenMonitorMenu();
        bar = new Border { Background = T.Card, BorderBrush = T.Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(8), IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 0, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { monBtn } } };
        noticeText.TextWrapping = TextWrapping.Wrap; noticeText.TextTrimming = TextTrimming.None;
        noticeBox = new Border { Background = T.Card, BorderBrush = T.Accent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 12), IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(24, 0, 24, 24), MaxWidth = 720, Child = noticeText };
        status.TextWrapping = TextWrapping.Wrap; status.TextAlignment = TextAlignment.Center; status.MaxWidth = 560; status.HorizontalAlignment = HorizontalAlignment.Center; status.VerticalAlignment = VerticalAlignment.Center;
        view.IsVisible = false;
        Content = new Grid { Children = { view, status, noticeBox, bar } };

        view.PointerMoved += (_, e) => { OnMove(e); var y = e.GetPosition(this).Y; if (y <= 3 && !bar.IsVisible) ShowBar(); };
        view.PointerPressed += (_, e) => { Focus(); SendButton(e, true); };
        view.PointerReleased += (_, e) => SendButton(e, false);
        view.PointerWheelChanged += (_, e) => { var b = new byte[3]; b[0] = 3; BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(1), (short)Math.Clamp((int)(e.Delta.Y * 120), -32768, 32767)); Send(b); };
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Deactivated += (_, _) => ReleaseAll();
        Closed += (_, _) => { try { ReleaseAll(); } catch { } clipTimer.Stop(); paintTimer.Stop(); cts.Cancel(); try { ns?.Dispose(); } catch { } lock (frameLock) { back?.Dispose(); back = null; } };
        paintTimer.Tick += (_, _) => { PaintFrame(); if (bar.IsVisible && Environment.TickCount64 - barShownAt > 2500 && !bar.IsPointerOver) bar.IsVisible = false; };
        clipTimer.Tick += async (_, _) => await PollClipboard();
        paintTimer.Start();
        Task.Run(() => bt is not null ? Connect("127.0.0.1", BtTunnel.Ensure(bt, BtTunnel.DesktopUuid), token, true)
            : WebTunnel.IsWebUrl(url) ? Connect("127.0.0.1", WebTunnel.Ensure(url, token, "desktop"), token, true)
            : Connect(new Uri(url).Host, DesktopServer.Port, token, false));
    }

    // ---- conexión ----
    void SetStatus(string s) => Dispatcher.UIThread.Post(() => { status.Text = s; status.IsVisible = s.Length > 0; });

    async Task Connect(string ip, int port, string token, bool viaBt)
    {
        TcpClient? c = null;
        try
        {
            c = new TcpClient { NoDelay = true };
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(cts.Token)) { t.CancelAfter(5000); await c.ConnectAsync(ip, port, t.Token); }
            ns = c.GetStream();
            await ns.WriteAsync(Encoding.UTF8.GetBytes(viaBt ? $"AUDIOLAN-DESK2\n{token}\n{Environment.MachineName}\n1\n" : $"AUDIOLAN-DESK1\n{token}\n{Environment.MachineName}\n"), cts.Token);
            SetStatus($"Esperando a que acepten en {host}…");
            string reply;
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(cts.Token)) { t.CancelAfter(45000); reply = await AudioSender.ReadLine(ns, t.Token) ?? ""; }
            var p = reply.Split(' ');
            if (p[0] == "DESK-DENIED") { SetStatus($"{host} rechazó la solicitud."); return; }
            if (p[0] == "DESK-BUSY") { SetStatus($"{host} ya está siendo controlado desde otro equipo."); return; }
            if (p[0] == "DESK-NOSCREEN") { SetStatus($"{host} no tiene ninguna pantalla que capturar (en Linux hace falta una sesión Xorg, no Wayland; en Windows, un monitor o un adaptador «dummy HDMI»)."); return; }
            if (p[0] != "DESK-OK" || p.Length < 3) { SetStatus("Ese equipo no respondió bien. ¿Tiene una versión con control de escritorio?"); return; }
            int w = int.Parse(p[1]), h = int.Parse(p[2]);
            lock (frameLock) back = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
            live = true; SetStatus("");
            Dispatcher.UIThread.Post(async () => { view.IsVisible = true; Focus(); lastClip = await ReadClip(); clipTimer.Start(); });
            await ReceiveLoop(ns, cts.Token);
            SetStatus("Conexión cerrada.");
        }
        catch (OperationCanceledException) { SetStatus(live ? "Conexión cerrada." : $"No se pudo conectar con {host}. ¿Está abierto allí y el puerto 5059 permitido?"); }
        catch (Exception) { SetStatus(live ? "Se perdió la conexión." : $"No se pudo conectar con {host}. Comprueba que tenga una versión con control de escritorio y el puerto 5059 permitido."); }
        finally { live = false; c?.Dispose(); Dispatcher.UIThread.Post(() => view.IsVisible = false); }
    }

    static async Task Exact(NetworkStream s, byte[] b, int n, CancellationToken ct)
    {
        int got = 0;
        while (got < n) { int r = await s.ReadAsync(b.AsMemory(got, n - got), ct); if (r == 0) throw new EndOfStreamException(); got += r; }
    }

    async Task ReceiveLoop(NetworkStream s, CancellationToken ct)
    {
        var hdr = new byte[5];
        while (!ct.IsCancellationRequested)
        {
            await Exact(s, hdr, 5, ct);
            int len = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(1));
            if (len < 0 || len > 64_000_000) throw new InvalidDataException();
            var data = new byte[len]; await Exact(s, data, len, ct);
            switch (hdr[0])
            {
                case 8: { var t = Encoding.UTF8.GetString(data); Dispatcher.UIThread.Post(() => { noticeText.Text = t; noticeBox.IsVisible = t.Length > 0; }); break; }
                case 3: { var t = Encoding.UTF8.GetString(data); Dispatcher.UIThread.Post(async () => { lastClip = t; await SetClip(t); }); break; }
                case 4: { var t = Encoding.UTF8.GetString(data); Dispatcher.UIThread.Post(() => SetMonitors(t)); break; }
                case 1: Draw(data, null); break;
                case 2: Draw(null, data); break;
            }
        }
    }

    // Pega fotogramas completos o bloques sueltos en la imagen de trabajo.
    void Draw(byte[]? full, byte[]? tiles)
    {
        lock (frameLock)
        {
            if (back is null) return;
            if (full is not null)
            {
                using var img = SKBitmap.Decode(full); if (img is null) return;
                if (img.Width != back.Width || img.Height != back.Height) { back.Dispose(); back = new SKBitmap(new SKImageInfo(img.Width, img.Height, SKColorType.Bgra8888, SKAlphaType.Opaque)); }
                using var cv = new SKCanvas(back); cv.DrawBitmap(img, 0, 0);
            }
            else if (tiles is not null)
            {
                using var cv = new SKCanvas(back); using var ms = new MemoryStream(tiles); using var br = new BinaryReader(ms);
                int n = br.ReadUInt16();
                for (int i = 0; i < n; i++)
                {
                    int x = br.ReadUInt16(), y = br.ReadUInt16(), l = br.ReadInt32();
                    using var tile = SKBitmap.Decode(br.ReadBytes(l)); if (tile is not null) cv.DrawBitmap(tile, x, y);
                }
            }
            dirty = true;
        }
    }

    unsafe void PaintFrame()
    {
        if (!dirty) return;
        lock (frameLock)
        {
            if (back is null) return;
            dirty = false;
            if (shown is null || shown.PixelSize.Width != back.Width || shown.PixelSize.Height != back.Height)
                shown = new WriteableBitmap(new PixelSize(back.Width, back.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using var fb = shown.Lock();
            int rowBytes = back.Width * 4; var src = (byte*)back.GetPixels();
            for (int y = 0; y < back.Height; y++) Buffer.MemoryCopy(src + (long)y * back.RowBytes, (byte*)fb.Address + (long)y * fb.RowBytes, fb.RowBytes, rowBytes);
        }
        view.Source = shown; view.InvalidateVisual();
    }

    // ---- ratón ----
    bool Norm(Point p, out ushort nx, out ushort ny)
    {
        nx = ny = 0; var sz = shown?.PixelSize; if (sz is null || view.Bounds.Width < 1 || view.Bounds.Height < 1) return false;
        double k = Math.Min(view.Bounds.Width / sz.Value.Width, view.Bounds.Height / sz.Value.Height), w = sz.Value.Width * k, h = sz.Value.Height * k;
        double ox = (view.Bounds.Width - w) / 2, oy = (view.Bounds.Height - h) / 2;
        nx = (ushort)Math.Clamp((p.X - ox) * 65535 / Math.Max(1, w), 0, 65535); ny = (ushort)Math.Clamp((p.Y - oy) * 65535 / Math.Max(1, h), 0, 65535);
        return true;
    }

    void SendMove(PointerEventArgs e)
    {
        if (!Norm(e.GetPosition(view), out var x, out var y)) return;
        var b = new byte[5]; b[0] = 1; BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1), x); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(3), y); Send(b);
    }
    void OnMove(PointerEventArgs e) { long now = Environment.TickCount64; if (now - lastMove < 8) return; lastMove = now; SendMove(e); }

    void SendButton(PointerEventArgs e, bool down)
    {
        var kind = e.GetCurrentPoint(view).Properties.PointerUpdateKind;
        int b = kind switch { PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => 0, PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => 1,
            PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => 2, _ => -1 };
        if (b < 0) return;
        SendMove(e); buttons[b] = down; Send(new byte[] { 2, (byte)b, (byte)(down ? 1 : 0) });
    }

    // ---- teclado ----
    static int Vk(Key k)
    {
        if (k >= Key.A && k <= Key.Z) return 'A' + (k - Key.A);
        if (k >= Key.D0 && k <= Key.D9) return '0' + (k - Key.D0);
        if (k >= Key.NumPad0 && k <= Key.NumPad9) return 0x60 + (k - Key.NumPad0);
        if (k >= Key.F1 && k <= Key.F24) return 0x70 + (k - Key.F1);
        return k switch
        {
            Key.Back => 8, Key.Tab => 9, Key.Return => 13, Key.Pause => 0x13, Key.CapsLock => 0x14, Key.Escape => 27, Key.Space => 32, Key.PageUp => 0x21, Key.PageDown => 0x22,
            Key.End => 0x23, Key.Home => 0x24, Key.Left => 0x25, Key.Up => 0x26, Key.Right => 0x27, Key.Down => 0x28, Key.PrintScreen => 0x2C, Key.Insert => 0x2D, Key.Delete => 0x2E,
            Key.LWin => 0x5B, Key.RWin => 0x5C, Key.Apps => 0x5D, Key.Multiply => 0x6A, Key.Add => 0x6B, Key.Subtract => 0x6D, Key.Decimal => 0x6E, Key.Divide => 0x6F,
            Key.NumLock => 0x90, Key.Scroll => 0x91, Key.LeftShift => 0xA0, Key.RightShift => 0xA1, Key.LeftCtrl => 0xA2, Key.RightCtrl => 0xA3, Key.LeftAlt => 0xA4, Key.RightAlt => 0xA5,
            Key.OemSemicolon => 0xBA, Key.OemPlus => 0xBB, Key.OemComma => 0xBC, Key.OemMinus => 0xBD, Key.OemPeriod => 0xBE, Key.OemQuestion => 0xBF, Key.OemTilde => 0xC0,
            Key.OemOpenBrackets => 0xDB, Key.OemPipe => 0xDC, Key.OemCloseBrackets => 0xDD, Key.OemQuotes => 0xDE, Key.OemBackslash => 0xE2, _ => 0
        };
    }
    static bool Ext(Key k) => k is Key.Insert or Key.Delete or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Left or Key.Right or Key.Up or Key.Down or Key.LWin or Key.RWin or Key.RightCtrl or Key.RightAlt or Key.Divide;

    void SendKey(bool down, int vk, bool ext)
    {
        var b = new byte[5]; b[0] = 4; b[1] = (byte)(down ? 1 : 0); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)vk); b[4] = (byte)(ext ? 1 : 0); Send(b);
    }

    void OnKeyDown(object? s, KeyEventArgs e)
    {
        var ctrlAlt = KeyModifiers.Control | KeyModifiers.Alt;
        if ((e.KeyModifiers & ctrlAlt) == ctrlAlt)
        {
            if (e.Key == Key.F) { ToggleFull(); e.Handled = true; return; }
            if (e.Key == Key.Q) { Close(); e.Handled = true; return; }
            if (e.Key >= Key.D1 && e.Key <= Key.D9 && mons.Count > 1) { PickMonitor(e.Key - Key.D1); e.Handled = true; return; }
        }
        if (!live) return;
        int vk = Vk(e.Key); if (vk == 0) return;
        bool ext = Ext(e.Key); held.Add(vk | (ext ? 0x10000 : 0)); SendKey(true, vk, ext);
        e.Handled = true;                                     // la tecla es para la otra PC
    }

    void OnKeyUp(object? s, KeyEventArgs e)
    {
        int vk = Vk(e.Key); if (vk == 0) return;
        bool ext = Ext(e.Key);
        if (live && held.Remove(vk | (ext ? 0x10000 : 0))) SendKey(false, vk, ext);
        e.Handled = true;
    }

    void ReleaseAll()
    {
        foreach (var h in held.ToArray()) SendKey(false, h & 0xFFFF, (h & 0x10000) != 0);
        held.Clear();
        for (int i = 0; i < 3; i++) if (buttons[i]) { buttons[i] = false; Send(new byte[] { 2, (byte)i, 0 }); }
    }

    void Send(byte[] pkt)
    {
        if (!live || ns is null) return;
        try { lock (sendLock) ns.Write(pkt); } catch { }
    }

    // ---- portapapeles ----
    async Task<string?> ReadClip() { try { return await (GetTopLevel(this)?.Clipboard?.GetTextAsync() ?? Task.FromResult<string?>(null)); } catch { return null; } }
    async Task SetClip(string t) { try { await (GetTopLevel(this)?.Clipboard?.SetTextAsync(t) ?? Task.CompletedTask); } catch { } }

    async Task PollClipboard()
    {
        if (!live) return;
        var t = await ReadClip();
        if (string.IsNullOrEmpty(t) || t == lastClip) return;
        var bytes = Encoding.UTF8.GetBytes(t); if (bytes.Length > 1_000_000) return;
        lastClip = t;
        var pkt = new byte[5 + bytes.Length]; pkt[0] = 5; BinaryPrimitives.WriteInt32LittleEndian(pkt.AsSpan(1), bytes.Length); bytes.CopyTo(pkt, 5);
        Send(pkt);
    }

    // ---- monitores y pantalla completa ----
    void SetMonitors(string info)
    {
        var parts = info.Split(';', 2); if (parts.Length < 2) return;
        int.TryParse(parts[0], out monCur); mons.Clear();
        foreach (var m in parts[1].Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = m.Split(','); if (f.Length >= 4 && int.TryParse(f[0], out var x) && int.TryParse(f[1], out var y) && int.TryParse(f[2], out var w) && int.TryParse(f[3], out var h)) mons.Add((x, y, w, h));
        }
        monBtn.IsVisible = mons.Count > 1;
        monBtn.Content = monCur >= mons.Count ? "Todos los monitores ▾" : $"Monitor {monCur + 1} ▾";
    }

    void OpenMonitorMenu()
    {
        Send(new byte[] { 7 });                               // lista actual, por si se conectó o quitó un monitor
        var menu = new ContextMenu();
        for (int i = 0; i < mons.Count; i++) { int idx = i; var it = new MenuItem { Header = $"Monitor {i + 1} · {mons[i].W}×{mons[i].H}{(i == 0 ? " · principal" : "")}" }; it.Click += (_, _) => PickMonitor(idx); menu.Items.Add(it); }
        var all = new MenuItem { Header = "Todos los monitores juntos" }; all.Click += (_, _) => PickMonitor(mons.Count); menu.Items.Add(all);
        menu.Open(monBtn);
    }

    void PickMonitor(int idx)
    {
        if (idx == monCur || idx < 0 || idx > mons.Count || mons.Count < 2) return;
        ReleaseAll(); monCur = idx; Send(new byte[] { 6, (byte)idx });
        monBtn.Content = idx >= mons.Count ? "Todos los monitores ▾" : $"Monitor {idx + 1} ▾"; ShowBar();
    }

    void ShowBar() { if (!monBtn.IsVisible) return; bar.IsVisible = true; barShownAt = Environment.TickCount64; }

    void ToggleFull()
    {
        ReleaseAll();
        if (WindowState == WindowState.FullScreen) WindowState = prevState; else { prevState = WindowState; WindowState = WindowState.FullScreen; }
        Focus(); ShowBar();
    }
}
