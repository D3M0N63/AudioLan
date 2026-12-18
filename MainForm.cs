using System.Drawing;
using System.Windows.Forms;

namespace AudioLan;

public class AppRow : Panel
{
    public readonly string Id;
    readonly Label name, vv;
    readonly IconButton mute = new(28);
    readonly Slider vol = new();
    bool muted;
    DateTime touched = DateTime.MinValue, lastSend = DateTime.MinValue;

    public AppRow(string id, string? host, int width, ApiClient api, Func<Task> refresh)
    {
        Id = id; Width = width; Height = 40; BackColor = Theme.Card;
        mute.Glyph = "\uE767"; mute.GlyphSize = 11; mute.Left = 0; mute.Top = 6;
        name = Theme.Lbl("", Theme.F(9.5f), Theme.Text, BackColor, 36, 10, 128, 20);
        vol.Left = 170; vol.Top = 8; vol.Width = width - 170 - 48; vol.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        vv = Theme.Lbl("", Theme.F(9, FontStyle.Bold), Theme.Muted, BackColor, width - 40, 10, 40, 20);
        vv.TextAlign = ContentAlignment.MiddleRight; vv.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        vol.UserChanged += (_, _) =>
        {
            touched = DateTime.UtcNow; vv.Text = vol.Value.ToString();
            if ((DateTime.UtcNow - lastSend).TotalMilliseconds > 70) { lastSend = DateTime.UtcNow; _ = api.PostAsync(host, "apps/volume", new { id, value = vol.Value }); }
        };
        vol.Committed += (_, _) => { touched = DateTime.UtcNow; _ = api.PostAsync(host, "apps/volume", new { id, value = vol.Value }); };
        mute.Click += async (_, _) => { await api.PostAsync(host, "apps/mute", new { id, muted = !muted }); await refresh(); };
        Controls.AddRange(new Control[] { mute, name, vol, vv });
    }

    public void Apply(AppSession a)
    {
        name.Text = a.Name; name.ForeColor = a.Playing ? Theme.Text : Theme.Muted;
        muted = a.Muted; mute.Glyph = a.Muted ? "\uE74F" : "\uE767"; mute.Tint = a.Muted ? Theme.Bad : null; mute.Invalidate();
        vol.Dim = a.Muted;
        if ((DateTime.UtcNow - touched).TotalSeconds > 1.2) { vol.Value = Math.Clamp(a.Volume, 0, 100); vv.Text = a.Volume.ToString(); }
    }
}

public class PcCard : RoundPanel
{
    public readonly string? Host;
    readonly Label name, tag, title, sub, meta;
    string realName; string? alias;
    readonly Pill pill = new();
    readonly IconButton prev = new(34), play = new(42), next = new(34), mute = new(34), remove = new(28);
    readonly Slider vol = new();
    readonly Label vv;
    readonly TextButton listenBtn, appsBtn, deskBtn, srvBtn;
    public Func<bool, Task>? OnServer;
    bool isServer;
    readonly Panel appsPanel;
    readonly Label appsMsg;
    readonly Dictionary<string, AppRow> rows = new();
    readonly ApiClient api;
    readonly int baseHeight;
    bool expanded;
    bool listeningHere;
    readonly Control[] playback;
    bool muted;
    DateTime touched = DateTime.MinValue, lastSend = DateTime.MinValue;

    public PcCard(string? host, string displayName, int width, ApiClient api, Func<Task> refresh)
    {
        this.api = api; Host = host; realName = displayName; Width = width; baseHeight = (host is null ? 184 : 268) + 30 + 12; Height = baseHeight; Margin = new Padding(0, 0, 0, 12);
        var f = Theme.F(11.5f, FontStyle.Bold);
        var shown = displayName;
        name = Theme.Lbl(shown, f, Theme.Text, Fill, 20, 16, TextRenderer.MeasureText(shown, f).Width + 6, 24);
        name.Cursor = Cursors.Hand; new ToolTip().SetToolTip(name, "Clic para cambiar el nombre (se ve igual en todas tus PCs)");
        name.Click += async (_, _) =>
        {
            using var f2 = new RenameForm(realName, alias);
            if (f2.ShowDialog(FindForm()) != DialogResult.OK) return;
            await api.PostAsync(host, "alias", new { name = f2.Result });      // la PC guarda su nombre y todas las demás lo leen de su estado
            await refresh();
        };
        tag = Theme.Lbl(host is null ? "ESTA PC" : "", Theme.F(7.5f, FontStyle.Bold), Theme.Muted, Fill, name.Right + 6, 21, 60, 16);

        remove.Glyph = "\uE711"; remove.GlyphSize = 9; remove.Tint = Theme.Muted; remove.Visible = host is not null;
        remove.Left = width - 20 - 28 + 6; remove.Top = 12; remove.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        remove.Click += async (_, _) =>
        {
            if (MessageBox.Show($"¿Desvincular {host}?\nPodrás volver a vincularlo con su token.", "AudioLan", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            { await api.RemoveAsync(host!); await refresh(); }
        };
        pill.Left = remove.Left - (host is null ? -28 : 0) - 112 - 6 + (host is null ? 0 : 0);
        pill.Left = (host is null ? width - 20 : remove.Left - 4) - pill.Width; pill.Top = 17; pill.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        title = Theme.Lbl("", Theme.F(10.5f), Theme.Text, Fill, 20, 50, width - 40, 20); title.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        sub = Theme.Lbl("", Theme.F(9), Theme.Muted, Fill, 20, 71, width - 40 - 190, 18); sub.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        sub.AutoEllipsis = true;
        meta = Theme.Lbl("", Theme.F(8.5f), Theme.Muted, Fill, width - 20 - 186, 72, 186, 18); meta.TextAlign = ContentAlignment.MiddleRight; meta.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        const int cy = 114;
        prev.Glyph = "\uE892"; next.Glyph = "\uE893"; play.Glyph = "\uE768"; play.Primary = true; play.GlyphSize = 14;
        mute.Glyph = "\uE767";
        prev.Left = 20; play.Left = 58; next.Left = 108;
        prev.Top = cy - 17; play.Top = cy - 21; next.Top = cy - 17; mute.Left = 166; mute.Top = cy - 17;
        prev.Click += async (_, _) => { await api.PostAsync(host, "media/prev"); await refresh(); };
        play.Click += async (_, _) => { await api.PostAsync(host, "media/toggle"); await refresh(); };
        next.Click += async (_, _) => { await api.PostAsync(host, "media/next"); await refresh(); };
        mute.Click += async (_, _) => { await api.PostAsync(host, "mute", new { muted = !muted }); await refresh(); };

        vol.Left = 208; vol.Top = cy - 12; vol.Width = width - 208 - 64; vol.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        vv = Theme.Lbl("", Theme.F(10, FontStyle.Bold), Theme.Muted, Fill, width - 20 - 40, cy - 10, 40, 20);
        vv.TextAlign = ContentAlignment.MiddleRight; vv.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        vol.UserChanged += (_, _) =>
        {
            touched = DateTime.UtcNow; vv.Text = vol.Value.ToString();
            if ((DateTime.UtcNow - lastSend).TotalMilliseconds > 70) { lastSend = DateTime.UtcNow; _ = api.PostAsync(host, "volume", new { value = vol.Value }); }
        };
        vol.Committed += (_, _) => { touched = DateTime.UtcNow; _ = api.PostAsync(host, "volume", new { value = vol.Value }); };

        listenBtn = new TextButton("Escuchar su audio aquí", width - 40) { Left = 20, Top = 142, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Visible = false };
        listenBtn.Click += async (_, _) => { if (listeningHere) await api.StopListenAsync(host); else await api.ListenAsync(host!); await refresh(); };
        if (host is not null) Controls.Add(listenBtn);

        deskBtn = new TextButton("Controlar su escritorio", width - 40) { Left = 20, Top = 184, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Visible = false };
        deskBtn.Click += (_, _) =>
        {
            var p = Shared.Store.Get(host!);
            if (p is null) return;
            new DesktopViewer(p.Host, p.Url, p.Token, p.Bt).Show();
        };
        if (host is not null) Controls.Add(deskBtn);

        srvBtn = new TextButton("Usar como servidor de audio", width - 40) { Left = 20, Top = host is null ? 142 : 226, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Visible = false };
        srvBtn.Click += async (_, _) => { if (OnServer is not null) { srvBtn.Enabled = false; await OnServer(!isServer); srvBtn.Enabled = true; await refresh(); } };
        Controls.Add(srvBtn);

        int appsTop = host is null ? 184 : 268;
        appsBtn = new TextButton("Volumen por aplicación  ▾", width - 40) { Left = 20, Top = appsTop, Height = 30, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Visible = false };
        appsPanel = new Panel { Left = 20, Top = appsTop + 38, Width = width - 40, Height = 30, BackColor = Fill, Visible = false, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        appsMsg = Theme.Lbl("", Theme.F(9), Theme.Muted, Fill, 0, 4, width - 40, 22); appsMsg.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        appsPanel.Controls.Add(appsMsg);
        appsBtn.Click += (_, _) =>
        {
            expanded = !expanded;
            appsBtn.Text = expanded ? "Ocultar aplicaciones  ▴" : "Volumen por aplicación  ▾"; appsBtn.Invalidate();
            appsPanel.Visible = expanded; Height = baseHeight + (expanded ? appsPanel.Height + 8 : 0);
            if (expanded) _ = RefreshAppsAsync();
        };
        Controls.Add(appsBtn); Controls.Add(appsPanel);

        playback = new Control[] { sub, meta, prev, play, next, mute, vol, vv };
        Controls.AddRange(new Control[] { name, tag, pill, remove, title, sub, meta, prev, play, next, mute, vol, vv });
    }

    // El alias puede cambiar en cualquier momento (también desde otra ventana): se vuelve a leer en cada refresco.
    public void SetName(string real, AudioState? s)
    {
        realName = real;
        if (s is not null) alias = string.IsNullOrWhiteSpace(s.Alias) ? null : s.Alias;      // sin conexión se conserva el último nombre conocido
        var shown = alias ?? real;
        if (name.Text == shown) return;
        name.Text = shown; name.Width = TextRenderer.MeasureText(shown, name.Font).Width + 6; tag.Left = name.Right + 6;
    }

    public async Task RefreshAppsAsync()
    {
        if (!expanded) return;
        var list = await api.AppsAsync(Host);
        if (!expanded || IsDisposed) return;
        SyncApps(list);
    }

    void SyncApps(List<AppSession>? list)
    {
        var ids = (list ?? new()).Select(a => a.Id).ToHashSet();
        foreach (var k in rows.Keys.Where(k => !ids.Contains(k)).ToList()) { appsPanel.Controls.Remove(rows[k]); rows[k].Dispose(); rows.Remove(k); }
        appsMsg.Visible = list is null || list.Count == 0;
        appsMsg.Text = list is null ? "No se pudo leer las aplicaciones de este equipo. Si tiene una versión antigua, actualízalo." : "No hay aplicaciones con audio abiertas.";
        int i = 0;
        foreach (var a in list ?? new())
        {
            if (!rows.TryGetValue(a.Id, out var r)) { r = new AppRow(a.Id, Host, appsPanel.Width, api, RefreshAppsAsync); rows[a.Id] = r; appsPanel.Controls.Add(r); }
            r.Top = i++ * 40; r.Apply(a);
        }
        appsPanel.Height = Math.Max(i * 40, 30);
        Height = baseHeight + 8 + appsPanel.Height;
    }

    static string Clock(double? sec)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, sec ?? 0));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    public void Apply(bool online, string? error, AudioState? s, List<ListenState>? listen = null, bool localIsServer = false)
    {
        isServer = s?.AudioServer == true;
        srvBtn.Visible = online && s is not null;
        srvBtn.Text = isServer ? "Servidor de audio  ·  Quitar" : "Usar como servidor de audio"; srvBtn.Primary = isServer; srvBtn.Invalidate();
        appsBtn.Visible = online && s is not null;
        appsPanel.Visible = expanded && appsBtn.Visible;
        deskBtn.Visible = online && s is not null && Host is not null;
        var mine = listen?.FirstOrDefault(l => Host is not null && string.Equals(l.Host, Host, StringComparison.OrdinalIgnoreCase));
        listeningHere = mine is not null;
        // Si esa PC es el servidor, escucharla desde aquí crearía un bucle de audio; si esta PC es el servidor, ya las escucha a todas.
        listenBtn.Visible = online && s is not null && Host is not null && !isServer;
        listenBtn.Enabled = !localIsServer;
        listenBtn.Primary = listeningHere;
        listenBtn.Text = localIsServer ? (mine?.State == "connected" ? "Escuchada por este servidor" : "Conectando con el servidor…")
            : !listeningHere ? "Escuchar su audio aquí"
            : mine!.State == "connected" ? "Escuchando aquí · Detener" : "Conectando… · Cancelar";
        listenBtn.Invalidate();
        foreach (var c in playback) c.Visible = online && s is not null;
        if (!online || s is null)
        {
            pill.Set(error == "token" ? "Token rechazado" : "Sin conexión", Theme.Bad);
            title.ForeColor = Theme.Muted;
            title.Text = error == "token" ? "Este equipo no acepta el token guardado. Desvincúlalo y vuelve a vincularlo." : "No responde. Comprueba que AudioLan esté abierto allí y el firewall permitido.";
            title.Height = 40;
            return;
        }
        title.Height = 20;
        pill.Set("En línea", Theme.Good);
        muted = s.Muted;
        mute.Glyph = s.Muted ? "\uE74F" : "\uE767"; mute.Tint = s.Muted ? Theme.Bad : null; mute.Invalidate();
        vol.Dim = s.Muted;
        if ((DateTime.UtcNow - touched).TotalSeconds > 1.2) { vol.Value = Math.Clamp(s.Volume, 0, 100); vv.Text = s.Volume.ToString(); }
        var m = s.Media;
        play.Glyph = m?.Status == "Playing" ? "\uE769" : "\uE768"; play.Invalidate();
        if (m is null || string.IsNullOrWhiteSpace(m.Title)) { title.Text = "Sin reproducción"; title.ForeColor = Theme.Muted; sub.Text = ""; meta.Text = ""; }
        else
        {
            title.Text = m.Title; title.ForeColor = Theme.Text;
            sub.Text = string.Join("  ·  ", new[] { m.Artist, m.Album }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var clock = m.Duration is > 0 ? $"{Clock(m.Position)} / {Clock(m.Duration)}" : "";
            meta.Text = string.Join("  ·  ", new[] { MediaInfo.FriendlyApp(m.App), clock }.Where(x => !string.IsNullOrWhiteSpace(x)));
        }
    }
}

public class MainForm : Form
{
    readonly ApiClient api;
    readonly QuietFlow outer = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(20, 16, 20, 16), BackColor = Theme.Bg };
    readonly FlowLayoutPanel pairedFlow = Flow(), foundFlow = Flow(), btFlow = Flow();
    readonly Label summary, foundEmpty, btEmpty;
    readonly Dictionary<string, PcCard> cards = new();
    readonly Dictionary<string, RoundPanel> foundCards = new(), btCards = new();
    readonly List<Control> fluid = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };
    bool busy;
    public bool Quitting;
    Dictionary<string, string> aliasOf = new(StringComparer.OrdinalIgnoreCase);
    string Disp(string host) => aliasOf.TryGetValue(host, out var a) ? a : host;

    int W => Math.Max(440, outer.ClientSize.Width - outer.Padding.Horizontal);

    static FlowLayoutPanel Flow() => new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Bg };

    Label Section(string text)
    {
        var l = Theme.Lbl(text.ToUpper(), Theme.F(8, FontStyle.Bold), Theme.Muted, Theme.Bg, 0, 0, W, 18);
        l.Margin = new Padding(0, 14, 0, 8); fluid.Add(l); return l;
    }

    public MainForm(ApiClient api, string token)
    {
        this.api = api;
        Icon = AppIcon.Window; Text = $"AudioLan · {Environment.MachineName}";
        Width = 580; Height = 720; MinimumSize = new Size(520, 300);
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(9.5f);

        // Cabecera: resumen primero.
        var head = new Panel { Width = 540, Height = 56, BackColor = Theme.Bg, Margin = new Padding(0, 0, 0, 4) };
        var logo = new PictureBox { Image = AppIcon.Logo(44), SizeMode = PictureBoxSizeMode.Normal, Left = 0, Top = 6, Width = 44, Height = 44, BackColor = Theme.Bg };
        var h1 = Theme.Lbl("AudioLan", new Font(Theme.Display, 18, FontStyle.Bold), Theme.Text, Theme.Bg, 54, 2, 200, 30);
        summary = Theme.Lbl("Buscando equipos…", Theme.F(9.5f), Theme.Muted, Theme.Bg, 56, 32, 300, 20);
        var copy = new TextButton("Copiar mi token", 140) { Top = 10 };
        copy.Left = head.Width - 140; copy.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        copy.Click += (_, _) => { Clipboard.SetText(token); copy.Text = "Copiado"; var t = new System.Windows.Forms.Timer { Interval = 1500 }; t.Tick += (_, _) => { copy.Text = "Copiar mi token"; t.Dispose(); }; t.Start(); };
        var gear = new IconButton(36) { Glyph = "\uE713", GlyphSize = 13, Top = 9, Left = head.Width - 140 - 44, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        var qrBtn = new IconButton(36) { Glyph = "\uED14", GlyphSize = 13, Top = 9, Left = head.Width - 140 - 88, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        qrBtn.Click += (_, _) => { using var f = new PairForm(token, api.Port); f.ShowDialog(this); };
        new ToolTip().SetToolTip(qrBtn, "Vincular un celular con un código QR");
        gear.Click += (_, _) => { using var f = new SettingsForm(api); f.ShowDialog(this); };
        head.Controls.AddRange(new Control[] { logo, h1, summary, qrBtn, gear, copy }); fluid.Add(head);

        pairedFlow.Margin = new Padding(0, 10, 0, 0);
        foundEmpty = Theme.Lbl("No se detectó ningún otro equipo. Abre AudioLan en la otra PC y permite el firewall desde su icono de la bandeja.", Theme.F(9.5f), Theme.Muted, Theme.Bg, 0, 0, W, 40);
        fluid.Add(foundEmpty);
        btEmpty = Theme.Lbl("No se encontró ninguna PC por Bluetooth. Solo salen los equipos emparejados con esta PC en Windows (Bluetooth y dispositivos): empareja cada uno con esta y abre AudioLan 1.21 o posterior en él. La búsqueda se repite cada 20 s.", Theme.F(9.5f), Theme.Muted, Theme.Bg, 0, 0, W, 60);
        fluid.Add(btEmpty);

        // Añadir por IP
        var manual = new RoundPanel { Width = 540, Height = 130, Margin = new Padding(0, 0, 0, 0) };
        var url = new Field("IP o nombre del equipo, por ejemplo 192.168.1.20", 500) { Left = 20, Top = 16, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        var tok = new Field("Token de ese equipo", 380) { Left = 20, Top = 62, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        var add = new TextButton("Vincular", 108, true) { Left = 540 - 20 - 108, Top = 63, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        var msg = Theme.Lbl("", Theme.F(9), Theme.Bad, manual.Fill, 20, 104, 500, 18); msg.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        add.Click += async (_, _) => await TryAdd(url.Box.Text, tok.Box.Text, msg);
        manual.Controls.AddRange(new Control[] { url, tok, add, msg }); fluid.Add(manual);

        outer.Controls.AddRange(new Control[] { head, pairedFlow, Section("Conexión por red (LAN) · equipos detectados"), foundEmpty, foundFlow, Section("Conexión por Bluetooth · equipos detectados"), btEmpty, btFlow, Section("Conexión por red (LAN) · vincular por dirección"), manual });
        Controls.Add(outer);
        outer.Resize += (_, _) =>
        {
            int side = Math.Max(20, (outer.ClientSize.Width - 660) / 2);      // el contenido no pasa de 660 px y queda centrado
            if (outer.Padding.Left != side) outer.Padding = new Padding(side, 16, side, 16);
            ResizeFluid();
        };
        outer.Layout += (_, _) => ScheduleFit();
        ResizeFluid();

        timer.Tick += async (_, _) => await Refresh();
        Shown += async (_, _) => { timer.Start(); await Refresh(); };
    }

    void ResizeFluid()
    {
        outer.SuspendLayout();
        var w = W;
        foreach (var c in fluid.Concat(cards.Values).Concat(foundCards.Values).Concat(btCards.Values)) c.Width = w;
        outer.ResumeLayout(true);
    }

    // La ventana se ajusta a su contenido para que no haga falta barra de desplazamiento.
    bool fitQueued; int lastContent;
    void ScheduleFit()
    {
        if (fitQueued || !IsHandleCreated) return;
        fitQueued = true;
        BeginInvoke(() => { fitQueued = false; FitHeight(); });
    }

    void FitHeight()
    {
        if (WindowState != FormWindowState.Normal || !Visible) return;
        var visible = outer.Controls.Cast<Control>().Where(c => c.Visible).ToList();
        if (visible.Count == 0) return;
        int content = visible.Max(c => c.Bottom - outer.AutoScrollPosition.Y) + outer.Padding.Bottom;
        if (Math.Abs(content - lastContent) < 3) return;
        lastContent = content;
        var wa = Screen.FromControl(this).WorkingArea;
        int chrome = Height - ClientSize.Height;
        int target = Math.Clamp(content, MinimumSize.Height - chrome, wa.Height - chrome - 16);
        if (Math.Abs(target - ClientSize.Height) < 3) return;
        ClientSize = new Size(ClientSize.Width, target);
        if (Bottom > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - Height);
    }

    // Con el contenido más alto que la pantalla, la rueda desplaza sin mostrar barra.
    class Wheel : IMessageFilter
    {
        readonly MainForm f; public Wheel(MainForm f) { this.f = f; }
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != 0x020A || Form.ActiveForm != f || !f.Bounds.Contains(Cursor.Position)) return false;
            int delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
            int cur = -f.outer.AutoScrollPosition.Y;
            f.outer.AutoScrollPosition = new Point(0, Math.Max(0, cur - delta / 120 * 70));
            return true;
        }
    }
    Wheel? wheel;

    HotkeyManager? hk;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && hk?.Handle(m.WParam.ToInt32()) == true) return;     // WM_HOTKEY
        base.WndProc(ref m);
    }

    protected override void OnHandleDestroyed(EventArgs e) { hk?.Unregister(); if (wheel is not null) Application.RemoveMessageFilter(wheel); base.OnHandleDestroyed(e); }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.DarkTitle(Handle);
        wheel = new Wheel(this); Application.AddMessageFilter(wheel);
        hk = new HotkeyManager(this, api); hk.Register();
    }

    async Task TryAdd(string url, string tok, Label msg)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(tok)) { msg.ForeColor = Theme.Bad; msg.Text = "Escribe la dirección y el token del otro equipo."; return; }
        msg.ForeColor = Theme.Muted; msg.Text = "Conectando…";
        var (ok, m) = await api.AddAsync(url, tok);
        msg.ForeColor = Theme.Bad; msg.Text = ok ? "" : m;
        if (ok) await Refresh();
    }

    public void ShowFront()
    {
        Show(); WindowState = FormWindowState.Normal; Activate();
        _ = Refresh();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!Quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        base.OnFormClosing(e);
    }

    async Task Refresh()
    {
        if (busy || !Visible) return;
        busy = true;
        try
        {
            var d = await api.PeersAsync();
            if (d is null) { summary.Text = "El agente local no responde"; return; }
            var live = new HashSet<string> { "" };
            aliasOf = d.Paired.Where(p => !string.IsNullOrWhiteSpace(p.State?.Alias)).ToDictionary(p => p.Host, p => p.State!.Alias!, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(d.Local.Alias)) aliasOf[d.Local.Host] = d.Local.Alias;
            var appTasks = new List<Task>();
            bool localServer = d.Local.AudioServer;
            var local = Card("", null, d.Local.Host); local.SetName(d.Local.Host, d.Local); local.Apply(true, null, d.Local, d.Listening, false); appTasks.Add(local.RefreshAppsAsync());
            foreach (var p in d.Paired) { live.Add(p.Host); var c = Card(p.Host, p.Host, p.Host); c.SetName(p.Host, p.State); c.Apply(p.Online, p.Error, p.State, d.Listening, localServer); if (p.Online) appTasks.Add(c.RefreshAppsAsync()); }
            await Task.WhenAll(appTasks);
            foreach (var k in cards.Keys.Where(k => !live.Contains(k)).ToList()) { pairedFlow.Controls.Remove(cards[k]); cards[k].Dispose(); cards.Remove(k); }
            RenderFound(d.Found, foundFlow, foundCards, foundEmpty);
            RenderFound(d.BtFound ?? new List<Found>(), btFlow, btCards, btEmpty);
            int total = 1 + d.Paired.Count, up = 1 + d.Paired.Count(p => p.Online);
            summary.Text = total == 1 ? "Solo esta PC" : up == total ? $"{total} equipos en línea" : $"{up} de {total} equipos en línea";
            var srv = d.Paired.Where(p => p.State?.AudioServer == true).Select(p => p.Host).Concat(d.Local.AudioServer ? new[] { d.Local.Host } : Array.Empty<string>()).FirstOrDefault();
            if (srv is not null) summary.Text += $" · servidor de audio: {Disp(srv)}";
            else if (d.Listening?.Where(l => l.State == "connected").Select(l => l.Host).ToList() is { Count: > 0 } ls) summary.Text += $" · escuchando a {string.Join(", ", ls.Select(Disp))}";
        }
        finally { busy = false; }
    }

    // Un solo servidor de audio a la vez: el elegido escucha a todas las demás PCs y las demás dejan de serlo.
    async Task SetAudioServer(string? host, bool on)
    {
        var d = await api.PeersAsync(); if (d is null) return;
        var all = new List<string?> { null }; all.AddRange(d.Paired.Select(p => (string?)p.Host));
        foreach (var pc in all)
        {
            bool isTarget = pc is null ? host is null : host is not null && pc.Equals(host, StringComparison.OrdinalIgnoreCase);
            bool want = on && isTarget;
            var cur = await api.GetSettingsAsync(pc); if (cur is null) continue;
            if ((cur.AudioServer == true) == want) continue;
            await api.SetSettingsAsync(cur with { AudioServer = want }, pc);
        }
    }

    PcCard Card(string key, string? host, string title)
    {
        if (cards.TryGetValue(key, out var c)) return c;
        c = new PcCard(host, title, W, api, Refresh);
        c.OnServer = on => SetAudioServer(host, on);
        cards[key] = c; pairedFlow.Controls.Add(c);
        return c;
    }

    void RenderFound(List<Found> list, FlowLayoutPanel flow, Dictionary<string, RoundPanel> shown, Label empty)
    {
        var names = list.Select(f => f.Host).ToHashSet();
        foreach (var k in shown.Keys.Where(k => !names.Contains(k)).ToList()) { flow.Controls.Remove(shown[k]); shown[k].Dispose(); shown.Remove(k); }
        empty.Visible = list.Count == 0;
        foreach (var f in list.Where(f => !shown.ContainsKey(f.Host)))
        {
            var p = new RoundPanel { Width = W, Height = 112, Margin = new Padding(0, 0, 0, 12) };
            var nm = Theme.Lbl(f.Host, Theme.F(11.5f, FontStyle.Bold), Theme.Text, p.Fill, 20, 14, 260, 24);
            var ad = Theme.Lbl(f.Url.StartsWith("bt:") ? "Emparejada por Bluetooth" : f.Url.Replace("http://", ""), Theme.F(9), Theme.Muted, p.Fill, 20, 38, 260, 18);
            var tok = new Field("Token de ese equipo", W - 40 - 116) { Left = 20, Top = 62, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            var b = new TextButton("Vincular", 108, true) { Left = W - 20 - 108, Top = 63, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            var m = Theme.Lbl("", Theme.F(9), Theme.Bad, p.Fill, 290, 20, W - 310, 34); m.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; m.TextAlign = ContentAlignment.MiddleRight;
            b.Click += async (_, _) => await TryAdd(f.Url, tok.Box.Text, m);
            p.Controls.AddRange(new Control[] { nm, ad, tok, b, m });
            shown[f.Host] = p; flow.Controls.Add(p);
        }
    }
}
