using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.Sockets;
using System.Text;
using System.Windows.Forms;

namespace AudioLan;

// Ventana que muestra el escritorio de otra PC y le envía el ratón y el teclado.
public class DesktopViewer : Form
{
    readonly string host;
    readonly CancellationTokenSource cts = new();
    readonly object backLock = new(), sendLock = new();
    readonly Dictionary<int, bool> held = new();          // teclas pulsadas (vk -> extendida)
    readonly bool[] buttons = new bool[3];
    Bitmap? back;
    NetworkStream? ns;
    string status = "Conectando…";
    volatile bool live, invalidatePending;
    long lastMove;
    volatile string notice = "";
    bool full; FormBorderStyle prevBorder; FormWindowState prevState; Rectangle prevBounds;
    readonly RoundPanel bar = new() { Width = 360, Height = 52, Visible = false };
    readonly TextButton monBtn;
    List<Rectangle> monRects = new(); int monPrimary; int monCur;
    ToolStripDropDown? monDrop; MonitorMap? monMap;
    readonly System.Windows.Forms.Timer barTimer = new() { Interval = 300 };
    long barShownAt;
    string? lastClip; uint clipSeq;
    readonly System.Windows.Forms.Timer clipTimer = new() { Interval = 400 };
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();

    public DesktopViewer(string host, string url, string token, string? bt = null)
    {
        this.host = host;
        Icon = AppIcon.Window; Text = $"Escritorio · {host}"; BackColor = Color.Black; ForeColor = Theme.Text; Font = Theme.F(11);
        ClientSize = new Size(1024, 600); MinimumSize = new Size(480, 320); StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true; KeyPreview = true;
        Text += "  ·  Ctrl+Alt+F: pantalla completa  ·  Ctrl+Alt+Q: cerrar  ·  Ctrl+Alt+1…9: monitor";
        monBtn = new TextButton("Monitor", 170) { Left = 10, Top = 8, Height = 36, Visible = false };
        monBtn.Click += (_, _) => OpenMonitorPicker();
        bar.Controls.AddRange(new Control[] { monBtn });
        Controls.Add(bar);
        barTimer.Tick += (_, _) =>
        {
            if (!bar.Visible || Environment.TickCount64 - barShownAt < 1500) return;
            if (!bar.RectangleToScreen(bar.ClientRectangle).Contains(Cursor.Position)) bar.Visible = false;
        };
        barTimer.Start();
        Task.Run(() => bt is not null ? Connect("127.0.0.1", BtTunnel.Ensure(bt, BtTunnel.DesktopUuid), token, true)
            : WebTunnel.IsWebUrl(url) ? Connect("127.0.0.1", WebTunnel.Ensure(url, token, "desktop"), token, true)
            : Connect(new Uri(url).Host, DesktopServer.Port, token, false));
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }

    static async Task<string> Line(NetworkStream s, CancellationToken ct) => await AudioSender.ReadLine(s, ct) ?? "";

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
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(cts.Token)) { t.CancelAfter(45000); reply = await Line(ns, t.Token); }
            var p = reply.Split(' ');
            if (p[0] == "DESK-DENIED") { SetStatus($"{host} rechazó la solicitud."); return; }
            if (p[0] == "DESK-BUSY") { SetStatus($"{host} ya está siendo controlado desde otro equipo."); return; }
            if (p[0] == "DESK-NOSCREEN") { SetStatus($"{host} no tiene ninguna pantalla activa para capturar. Sin monitor, Windows suele apagar la salida de vídeo: conecta un adaptador «dummy HDMI» o usa un monitor virtual."); return; }
            if (p[0] != "DESK-OK" || p.Length < 3) { SetStatus("Ese equipo no respondió bien. ¿Tiene la misma versión de AudioLan (1.6.1 o posterior)?"); return; }
            int w = int.Parse(p[1]), h = int.Parse(p[2]);
            lock (backLock) back = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            live = true; SetStatus("");
            BeginInvoke(() =>
            {
                clipSeq = GetClipboardSequenceNumber();
                try { lastClip = Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch { }   // lo que ya había no se envía
                clipTimer.Tick += (_, _) => PollClipboard();
                clipTimer.Start();
            });
            BeginInvoke(() => { Focus(); });
            await ReceiveLoop(ns, cts.Token);
            SetStatus("Conexión cerrada.");
        }
        catch (OperationCanceledException) { if (!live) SetStatus($"No se pudo conectar con {host}. ¿Está abierto allí y el firewall permitido (puerto 5059)?"); else SetStatus("Conexión cerrada."); }
        catch (Exception) { SetStatus(live ? "Se perdió la conexión." : $"No se pudo conectar con {host}. Comprueba que tenga la versión 1.6.1 o posterior y el firewall permitido (use «Permitir en el firewall» en la bandeja de allí)."); }
        finally { live = false; c?.Dispose(); Repaint(); }
    }

    void SetStatus(string s) { status = s; Repaint(); }
    void Repaint() { if (IsDisposed || !IsHandleCreated) return; if (invalidatePending) return; invalidatePending = true; try { BeginInvoke(() => { invalidatePending = false; Invalidate(); }); } catch { invalidatePending = false; } }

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
            if (hdr[0] == 8) { notice = Encoding.UTF8.GetString(data); Repaint(); continue; }
            if (hdr[0] == 3) { var text = Encoding.UTF8.GetString(data); BeginInvoke(() => SetClip(text)); continue; }
            if (hdr[0] == 4) { var info = Encoding.UTF8.GetString(data); BeginInvoke(() => SetMonitors(info)); continue; }
            lock (backLock)
            {
                if (back is null) continue;
                if (hdr[0] == 1)
                {
                    using var ms = new MemoryStream(data); using var img = Image.FromStream(ms);
                    if (back.Width != img.Width || back.Height != img.Height)      // se cambió de monitor: otro tamaño
                    { back.Dispose(); back = new Bitmap(img.Width, img.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb); }
                    using var g = Graphics.FromImage(back); g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImageUnscaled(img, 0, 0);
                }
                else if (hdr[0] == 2)
                {
                    using var g = Graphics.FromImage(back); g.CompositingMode = CompositingMode.SourceCopy;
                    using var ms = new MemoryStream(data); using var br = new BinaryReader(ms);
                    int n = br.ReadUInt16();
                    for (int i = 0; i < n; i++)
                    {
                        int x = br.ReadUInt16(), y = br.ReadUInt16(), l = br.ReadInt32();
                        using var tile = new MemoryStream(br.ReadBytes(l)); using var img = Image.FromStream(tile);
                        g.DrawImageUnscaled(img, x, y);
                    }
                }
            }
            Repaint();
        }
    }

    // ----- portapapeles -----
    void PollClipboard()
    {
        if (!live) return;
        var now = GetClipboardSequenceNumber();
        if (now == clipSeq) return;
        clipSeq = now;
        string? t = null;
        try { t = Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch { return; }
        if (string.IsNullOrEmpty(t) || t == lastClip) return;
        var bytes = Encoding.UTF8.GetBytes(t);
        if (bytes.Length > 1_000_000) return;
        lastClip = t;
        var pkt = new byte[5 + bytes.Length]; pkt[0] = 5; BinaryPrimitives.WriteInt32LittleEndian(pkt.AsSpan(1), bytes.Length); bytes.CopyTo(pkt, 5);
        Send(pkt);
    }

    void SetClip(string text)
    {
        lastClip = text;
        try { Clipboard.SetText(text); } catch { }
        clipSeq = GetClipboardSequenceNumber();
    }

    // ----- monitores -----
    int MonCount => monRects.Count;

    void SetMonitors(string info)
    {
        // "elegido;x,y,w,h,principal|x,y,w,h,principal|..."
        var parts = info.Split(';', 2); if (parts.Length < 2) return;
        int.TryParse(parts[0], out monCur);
        var mons = parts[1].Split('|', StringSplitOptions.RemoveEmptyEntries).Select(m => m.Split(',')).Where(m => m.Length >= 5).ToList();
        monRects = mons.Select(m => new Rectangle(int.Parse(m[0]), int.Parse(m[1]), int.Parse(m[2]), int.Parse(m[3]))).ToList();
        monPrimary = Math.Max(0, mons.FindIndex(m => m[4] == "1"));
        monBtn.Visible = MonCount > 1;
        monMap?.Update(monRects, monPrimary, monCur);
        RefreshMonitorLabel(); LayoutBar();
    }

    void OpenMonitorPicker()
    {
        Send(new byte[] { 7 });                              // pide la lista actual por si se conectó o quitó un monitor
        monMap = new MonitorMap(PickMonitor);
        monMap.Update(monRects, monPrimary, monCur);
        monDrop?.Dispose();
        monDrop = new ToolStripDropDown { AutoClose = true, Padding = Padding.Empty, BackColor = Theme.Card, DropShadowEnabled = true };
        monDrop.Items.Add(new ToolStripControlHost(monMap) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = monMap.Size });
        monDrop.Show(monBtn, new Point(0, monBtn.Height + 6));
    }

    void PickMonitor(int idx)
    {
        monDrop?.Close();
        if (idx == monCur || idx < 0 || idx > MonCount || MonCount < 2) return;
        ReleaseAll();
        monCur = idx;
        Send(new byte[] { 6, (byte)idx });
        RefreshMonitorLabel(); ActiveControl = null; Focus(); ShowBar();
    }

    void RefreshMonitorLabel()
    {
        monBtn.Text = monCur >= MonCount ? "Todos los monitores  ▾" : $"Monitor {monCur + 1}  ▾";
        monBtn.Invalidate();
    }

    void LayoutBar()
    {
        int x = 10;
        if (monBtn.Visible) { monBtn.Left = x; x += monBtn.Width; }
        bar.Width = x + 10;
        bar.Left = (ClientSize.Width - bar.Width) / 2;
    }

    // ----- pantalla completa -----
    void ShowBar()
    {
        if (!monBtn.Visible) return;            // la barra solo sirve para elegir monitor
        LayoutBar(); bar.Top = 10;
        bar.Visible = true; bar.BringToFront(); barShownAt = Environment.TickCount64;
    }

    void ToggleFull()
    {
        ReleaseAll();                                       // no dejar Ctrl/Alt pulsados en la otra PC
        if (!full)
        {
            prevBorder = FormBorderStyle; prevState = WindowState; prevBounds = Bounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromControl(this).Bounds;       // cubre también la barra de tareas
            full = true;
        }
        else
        {
            full = false;
            FormBorderStyle = prevBorder;
            Bounds = prevBounds; WindowState = prevState;
        }
        ActiveControl = null; Focus(); Invalidate();
        ShowBar();                                          // recuerda dónde está el menú
    }

    Rectangle ImageRect()
    {
        Size sz; lock (backLock) sz = back?.Size ?? Size.Empty;
        if (sz.IsEmpty) return Rectangle.Empty;
        float k = Math.Min((float)ClientSize.Width / sz.Width, (float)ClientSize.Height / sz.Height);
        int w = (int)(sz.Width * k), h = (int)(sz.Height * k);
        return new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(Color.Black);
        if (live)
        {
            var r = ImageRect();
            g.InterpolationMode = r.Width < (back?.Width ?? 0) ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
            lock (backLock) if (back is not null) g.DrawImage(back, r);
            if (notice.Length > 0)
            {
                var box = new Rectangle(r.X + 24, r.Bottom - 120, r.Width - 48, 96);
                if (box.Width > 120)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var p = Theme.Round(box, 12)) { using (var b = new SolidBrush(Color.FromArgb(235, Theme.Card))) g.FillPath(b, p); using var pen = new Pen(Theme.Accent, 2); g.DrawPath(pen, p); }
                    var inner = Rectangle.Inflate(box, -18, -10);
                    TextRenderer.DrawText(g, notice, Theme.F(10.5f), inner, Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
                }
            }
        }
        else
            TextRenderer.DrawText(g, status, Font, ClientRectangle, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

    // ----- envío -----
    void Send(byte[] pkt)
    {
        if (!live || ns is null) return;
        try { lock (sendLock) ns.Write(pkt); } catch { }
    }

    bool Norm(Point p, out ushort nx, out ushort ny)
    {
        var r = ImageRect(); nx = ny = 0;
        if (r.IsEmpty) return false;
        nx = (ushort)Math.Clamp((p.X - r.X) * 65535L / Math.Max(1, r.Width), 0, 65535);
        ny = (ushort)Math.Clamp((p.Y - r.Y) * 65535L / Math.Max(1, r.Height), 0, 65535);
        return true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Y <= 3 && !bar.Visible) ShowBar();
        long now = Environment.TickCount64; if (now - lastMove < 8) return; lastMove = now;
        if (!Norm(e.Location, out var x, out var y)) return;
        var b = new byte[5]; b[0] = 1; BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1), x); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(3), y); Send(b);
    }

    static int Btn(MouseButtons m) => m switch { MouseButtons.Left => 0, MouseButtons.Right => 1, MouseButtons.Middle => 2, _ => -1 };

    void SendButton(MouseEventArgs e, bool down)
    {
        int b = Btn(e.Button); if (b < 0) return;
        if (Norm(e.Location, out var x, out var y)) { var m = new byte[5]; m[0] = 1; BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(1), x); BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(3), y); Send(m); }
        buttons[b] = down; Send(new byte[] { 2, (byte)b, (byte)(down ? 1 : 0) });
    }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); SendButton(e, true); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); SendButton(e, false); }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var b = new byte[3]; b[0] = 3; BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(1), (short)Math.Clamp(e.Delta, short.MinValue, short.MaxValue)); Send(b);
    }

    void SendKey(bool down, int vk, bool ext)
    {
        var b = new byte[5]; b[0] = 4; b[1] = (byte)(down ? 1 : 0); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)vk); b[4] = (byte)(ext ? 1 : 0); Send(b);
    }

    static bool IsExtended(int vk, IntPtr lParam) => ((long)lParam & 0x01000000) != 0 || vk is 0x2D or 0x2E or 0x24 or 0x23 or 0x21 or 0x22 or 0x25 or 0x26 or 0x27 or 0x28 or 0x5B or 0x5C or 0xA3 or 0xA5 or 0x6F;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Alt | Keys.F)) { ToggleFull(); return true; }
        if (keyData == (Keys.Control | Keys.Alt | Keys.Q)) { Close(); return true; }
        if ((keyData & (Keys.Control | Keys.Alt)) == (Keys.Control | Keys.Alt) && (keyData & Keys.KeyCode) is >= Keys.D1 and <= Keys.D9 && MonCount > 1)
        { PickMonitor((int)(keyData & Keys.KeyCode) - (int)Keys.D1); return true; }        // atajo local: elegir monitor    // atajo local: no se envía a la otra PC
        if (!live) return base.ProcessCmdKey(ref msg, keyData);
        int vk = (int)(keyData & Keys.KeyCode);
        if (vk == 0) return base.ProcessCmdKey(ref msg, keyData);
        bool ext = IsExtended(vk, msg.LParam);
        held[vk] = ext; SendKey(true, vk, ext);
        return true;                      // la tecla es para la otra PC, no para esta ventana
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (live && held.Remove(e.KeyValue, out var ext)) SendKey(false, e.KeyValue, ext);
        e.Handled = true; e.SuppressKeyPress = true;
    }

    // Al perder el foco no puede quedar ninguna tecla ni botón pulsado en la otra PC.
    void ReleaseAll()
    {
        foreach (var (vk, ext) in held.ToArray()) SendKey(false, vk, ext);
        held.Clear();
        for (int i = 0; i < 3; i++) if (buttons[i]) { buttons[i] = false; Send(new byte[] { 2, (byte)i, 0 }); }
    }
    protected override void OnDeactivate(EventArgs e) { ReleaseAll(); base.OnDeactivate(e); }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { ReleaseAll(); } catch { }
        clipTimer.Stop(); clipTimer.Dispose(); monDrop?.Dispose(); barTimer.Stop(); barTimer.Dispose();
        cts.Cancel(); try { ns?.Dispose(); } catch { }
        lock (backLock) { back?.Dispose(); back = null; }
        base.OnFormClosed(e);
    }
}


// Mapa de monitores con la misma disposición que en Windows: se elige haciendo clic en el que quieres ver.
public class MonitorMap : Control
{
    List<Rectangle> mons = new(); int primary, current, hot = -1;
    readonly Action<int> pick;
    const int Pad = 14, Foot = 62;

    public MonitorMap(Action<int> pick)
    {
        this.pick = pick; Size = new Size(360, 266); BackColor = Theme.Card; DoubleBuffered = true; Font = Theme.F(9);
        SetStyle(ControlStyles.Selectable, false);
    }

    public void Update(List<Rectangle> m, int primaryIndex, int cur) { mons = m; primary = primaryIndex; current = cur; Invalidate(); }

    RectangleF Area => new(Pad, Pad, Width - 2 * Pad, Height - Foot - 2 * Pad);

    RectangleF[] Layout()
    {
        if (mons.Count == 0) return Array.Empty<RectangleF>();
        var u = mons.Aggregate(Rectangle.Union); var a = Area;
        float k = Math.Min(a.Width / u.Width, a.Height / u.Height);
        float ox = a.X + (a.Width - u.Width * k) / 2, oy = a.Y + (a.Height - u.Height * k) / 2;
        return mons.Select(r => new RectangleF(ox + (r.X - u.X) * k + 2, oy + (r.Y - u.Y) * k + 2, r.Width * k - 4, r.Height * k - 4)).ToArray();
    }

    RectangleF AllRect => new(Pad, Height - Foot + 4, Width - 2 * Pad, 34);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.Clear(Theme.Card);
        var rs = Layout();
        for (int i = 0; i < rs.Length; i++)
        {
            bool sel = current == i, hov = hot == i;
            using var p = Theme.Round(rs[i], 8);
            using (var b = new SolidBrush(sel ? Color.FromArgb(70, Theme.Accent) : hov ? Theme.Hover : Theme.FieldBg)) g.FillPath(b, p);
            using (var pen = new Pen(sel ? Theme.Accent : hov ? Theme.Muted : Theme.Edge, sel ? 2.5f : 1.5f)) g.DrawPath(pen, p);
            var r = Rectangle.Round(rs[i]);
            using var big = Theme.F(Math.Clamp(r.Height / 4.5f, 11, 22), FontStyle.Bold);
            TextRenderer.DrawText(g, (i + 1).ToString(), big, new Rectangle(r.X, r.Y + r.Height / 2 - r.Height / 4 - 8, r.Width, r.Height / 2 + 8), sel ? Theme.Accent : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (r.Height > 46)
                TextRenderer.DrawText(g, $"{mons[i].Width}×{mons[i].Height}{(i == primary ? " · principal" : "")}", Font, new Rectangle(r.X, r.Bottom - 24, r.Width, 18), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
        bool all = current >= mons.Count, hovAll = hot == mons.Count;
        using (var p = Theme.Round(AllRect, 8))
        {
            using (var b = new SolidBrush(all ? Theme.Accent : hovAll ? Theme.Hover : Theme.FieldBg)) g.FillPath(b, p);
            using var pen = new Pen(all ? Theme.Accent : Theme.Edge, 1.5f); g.DrawPath(pen, p);
        }
        using var bold = Theme.F(9.5f, FontStyle.Bold);
        TextRenderer.DrawText(g, "Todos los monitores juntos", bold, Rectangle.Round(AllRect), all ? Theme.AccentText : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, "Atajo: Ctrl+Alt+1…9", Font, new Rectangle(Pad, Height - 20, Width - 2 * Pad, 14), Theme.Muted, TextFormatFlags.Left | TextFormatFlags.NoPadding);
    }

    int HitTest(Point p)
    {
        var rs = Layout();
        for (int i = 0; i < rs.Length; i++) if (rs[i].Contains(p)) return i;
        return AllRect.Contains(p) ? mons.Count : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e) { var h = HitTest(e.Location); if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { var h = HitTest(e.Location); if (h >= 0) pick(h); base.OnMouseClick(e); }
}
