using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AudioLan;

// Una fila de «Volumen por aplicación».
class AppRow : Grid
{
    public readonly string Id;
    readonly Button mute; readonly Slider vol; readonly TextBlock name, vv;
    readonly string? host; readonly ApiClient api; readonly Func<Task> refresh;
    bool muted, updating; DateTime touched = DateTime.MinValue, lastSend = DateTime.MinValue;

    public AppRow(string id, string? host, ApiClient api, Func<Task> refresh)
    {
        Id = id; this.host = host; this.api = api; this.refresh = refresh;
        ColumnDefinitions = new ColumnDefinitions("32,150,*,40"); Height = 40; Margin = new Thickness(0, 2);
        mute = T.IconBtn(T.SpeakerOn, 28, false, true);
        mute.Click += async (_, _) => { await api.PostAsync(host, "apps/mute", new { id, muted = !muted }); await refresh(); };
        name = T.Label("", 12.5); name.VerticalAlignment = VerticalAlignment.Center; name.Margin = new Thickness(6, 0, 8, 0);
        vol = T.Slide(); vol.VerticalAlignment = VerticalAlignment.Center;
        vv = T.Label("", 12, FontWeight.Bold, T.Muted); vv.VerticalAlignment = VerticalAlignment.Center; vv.HorizontalAlignment = HorizontalAlignment.Right;
        vol.ValueChanged += (_, _) =>
        {
            if (updating) return;
            touched = DateTime.UtcNow; vv.Text = ((int)vol.Value).ToString();
            if ((DateTime.UtcNow - lastSend).TotalMilliseconds > 70) { lastSend = DateTime.UtcNow; _ = api.PostAsync(host, "apps/volume", new { id, value = (int)vol.Value }); }
        };
        vol.PointerReleased += (_, _) => { touched = DateTime.UtcNow; _ = api.PostAsync(host, "apps/volume", new { id, value = (int)vol.Value }); };
        SetColumn(mute, 0); SetColumn(name, 1); SetColumn(vol, 2); SetColumn(vv, 3);
        Children.Add(mute); Children.Add(name); Children.Add(vol); Children.Add(vv);
    }

    public void Apply(AppSession a)
    {
        name.Text = a.Name; muted = a.Muted;
        mute.Content = T.Icon(a.Muted ? T.SpeakerOff : T.SpeakerOn, a.Muted ? T.Bad : T.Text, 16, true);
        vol.Opacity = a.Muted ? 0.45 : 1;
        if ((DateTime.UtcNow - touched).TotalSeconds > 1.2) { updating = true; vol.Value = Math.Clamp(a.Volume, 0, 100); updating = false; vv.Text = a.Volume.ToString(); }
    }
}

class PcCard : Border
{
    public readonly string? Host;
    readonly ApiClient api; readonly Func<Task> refresh;
    readonly TextBlock title, sub, meta, vv, pillText, nm;
    string realName; string? alias;
    readonly Border pillBox, pillDot, cover;
    readonly Avalonia.Controls.Shapes.Path note;
    readonly Button prev, play, next, mute, remove, listenBtn, srvBtn, appsBtn, deskBtn;
    readonly Slider vol; readonly Grid controls, actions, extras; readonly StackPanel appsPanel; readonly TextBlock appsMsg;
    readonly Dictionary<string, AppRow> rows = new();
    public Func<bool, Task>? OnServer;
    public Func<string?, string, string?, Task>? OnRename;      // host (null = esta PC), nombre real, alias actual
    bool isServer, muted, listeningHere, expanded, updating;
    DateTime touched = DateTime.MinValue, lastSend = DateTime.MinValue;

    public PcCard(string? host, string displayName, ApiClient api, Func<Task> refresh, Func<string, Task<bool>> confirmRemove)
    {
        Host = host; this.api = api; this.refresh = refresh; realName = displayName;
        Background = T.Card; BorderBrush = T.Edge; BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(16); Padding = new Thickness(20, 18, 20, 14);
        Margin = new Thickness(0, 0, 0, 14);

        // Cabecera: nombre y etiqueta a la izquierda; estado y desvincular a la derecha
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), MinHeight = 30 };
        nm = T.Label(displayName, 16, FontWeight.Bold); nm.VerticalAlignment = VerticalAlignment.Center;
        nm.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand); ToolTip.SetTip(nm, "Clic para cambiar el nombre (se ve igual en todas tus PCs)");
        nm.PointerPressed += async (_, _) => { if (OnRename is not null) { await OnRename(Host, realName, alias); await refresh(); } };
        var tag = new Border { Background = T.Field, CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            IsVisible = host is null, Child = T.Label("ESTA PC", 10, FontWeight.Bold, T.Muted) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { nm, tag } };
        pillDot = T.Dot(T.Muted); pillText = T.Label("", 12.5, FontWeight.Medium, T.Muted); pillText.TextTrimming = TextTrimming.None; pillText.Margin = new Thickness(8, 0, 0, 0);
        pillBox = new Border { Background = T.Field, BorderBrush = T.Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5), VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { pillDot, pillText } } };
        remove = T.IconBtn(T.Close, 28, false, true); remove.IsVisible = host is not null; remove.Margin = new Thickness(8, 0, -6, 0);
        remove.Content = T.Icon(T.Close, T.Muted, 11, true);
        remove.Click += async (_, _) => { if (await confirmRemove(host!)) { await api.RemoveAsync(host!); await refresh(); } };
        Grid.SetColumn(left, 0); Grid.SetColumn(pillBox, 1); Grid.SetColumn(remove, 2);
        head.Children.Add(left); head.Children.Add(pillBox); head.Children.Add(remove);

        // Ahora suena: portada con nota, título y artista
        note = T.Icon("M9,18 V6 L19,4 V16 M9,18 A2.5,2.5 0 1 1 4,18 A2.5,2.5 0 0 1 9,18 M19,16 A2.5,2.5 0 1 1 14,16 A2.5,2.5 0 0 1 19,16", T.Muted, 24, true);
        cover = new Border { Width = 54, Height = 54, CornerRadius = new CornerRadius(12), Background = T.Field, BorderBrush = T.Edge, BorderThickness = new Thickness(1), Child = note, VerticalAlignment = VerticalAlignment.Center };
        title = T.Label("", 15, FontWeight.SemiBold); sub = T.Label("", 12.5, FontWeight.Normal, T.Muted); meta = T.Label("", 11.5, FontWeight.Normal, T.Muted);
        title.TextWrapping = TextWrapping.Wrap; title.TextTrimming = TextTrimming.CharacterEllipsis; title.MaxHeight = 40;
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Margin = new Thickness(14, 0, 0, 0), Children = { title, sub, meta } };
        var playing = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 14, 0, 0) };
        Grid.SetColumn(cover, 0); Grid.SetColumn(texts, 1); playing.Children.Add(cover); playing.Children.Add(texts);

        // Controles: transporte a la izquierda, volumen ocupa el resto
        prev = T.IconBtn(T.Prev, 38); play = T.IconBtn(T.Play, 48, true); next = T.IconBtn(T.Next, 38); mute = T.IconBtn(T.SpeakerOn, 38, false, true);
        prev.Click += async (_, _) => { await api.PostAsync(host, "media/prev"); await refresh(); };
        play.Click += async (_, _) => { await api.PostAsync(host, "media/toggle"); await refresh(); };
        next.Click += async (_, _) => { await api.PostAsync(host, "media/next"); await refresh(); };
        mute.Click += async (_, _) => { await api.PostAsync(host, "mute", new { muted = !muted }); await refresh(); };
        vol = T.Slide(); vol.Margin = new Thickness(4, 0, 6, 0);
        vv = T.Label("", 14, FontWeight.Bold, T.Muted); vv.Width = 34; vv.TextAlignment = TextAlignment.Right; vv.TextTrimming = TextTrimming.None;
        vol.ValueChanged += (_, _) =>
        {
            if (updating) return;
            touched = DateTime.UtcNow; vv.Text = ((int)vol.Value).ToString();
            if ((DateTime.UtcNow - lastSend).TotalMilliseconds > 70) { lastSend = DateTime.UtcNow; _ = api.PostAsync(host, "volume", new { value = (int)vol.Value }); }
        };
        vol.PointerReleased += (_, _) => { touched = DateTime.UtcNow; _ = api.PostAsync(host, "volume", new { value = (int)vol.Value }); };
        controls = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*,Auto"), Margin = new Thickness(0, 14, 0, 0), MinHeight = 50 };
        var cells = new Control[] { prev, play, next, mute, vol, vv };
        for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); controls.Children.Add(cells[i]); cells[i].VerticalAlignment = VerticalAlignment.Center; }
        play.Margin = new Thickness(6, 0); mute.Margin = new Thickness(14, 0, 0, 0);

        // Acciones: escuchar y servidor lado a lado
        listenBtn = T.Btn("Escuchar su audio aquí", false, 40); listenBtn.IsVisible = false;
        listenBtn.Click += async (_, _) => { if (listeningHere) await api.StopListenAsync(host); else await api.ListenAsync(host!); await refresh(); };
        srvBtn = T.Btn("Usar como servidor de audio", false, 40); srvBtn.IsVisible = false;
        srvBtn.Click += async (_, _) => { if (OnServer is not null) { srvBtn.IsEnabled = false; await OnServer(!isServer); srvBtn.IsEnabled = true; await refresh(); } };
        actions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(0, 12, 0, 0) };
        listenBtn.Margin = new Thickness(0, 0, 4, 0); srvBtn.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(listenBtn, 0); Grid.SetColumn(srvBtn, 1); actions.Children.Add(listenBtn); actions.Children.Add(srvBtn);

        deskBtn = T.Btn("Escritorio remoto", false, 34); deskBtn.IsVisible = false; T.Ghost(deskBtn); deskBtn.FontWeight = FontWeight.Medium;
        deskBtn.Click += (_, _) =>
        {
            var p = host is null ? null : UiBridge.Peers?.Get(host);
            if (p is not null) new DesktopViewerWindow(p.Host, p.Url, p.Token, p.Bt).Show();
        };
        appsBtn = T.Btn("Volumen por aplicación  ▾", false, 34); appsBtn.IsVisible = false; T.Ghost(appsBtn); appsBtn.FontWeight = FontWeight.Medium;
        extras = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetColumn(deskBtn, 0); Grid.SetColumn(appsBtn, 1); extras.Children.Add(deskBtn); extras.Children.Add(appsBtn);
        appsMsg = T.Label("", 12.5, FontWeight.Normal, T.Muted); appsMsg.Margin = new Thickness(2, 6);
        appsPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0), IsVisible = false, Children = { appsMsg } };
        appsBtn.Click += (_, _) =>
        {
            expanded = !expanded; appsBtn.Content = expanded ? "Ocultar aplicaciones  ▴" : "Volumen por aplicación  ▾";
            appsPanel.IsVisible = expanded; if (expanded) _ = RefreshAppsAsync();
        };

        Child = new StackPanel { Children = { head, playing, controls, actions, extras, appsPanel } };
    }

    public async Task RefreshAppsAsync()
    {
        if (!expanded) return;
        var list = await api.AppsAsync(Host);
        if (!expanded) return;
        var ids = (list ?? new()).Select(a => a.Id).ToHashSet();
        foreach (var k in rows.Keys.Where(k => !ids.Contains(k)).ToList()) { appsPanel.Children.Remove(rows[k]); rows.Remove(k); }
        appsMsg.IsVisible = list is null || list.Count == 0;
        appsMsg.Text = list is null ? "No se pudieron leer las aplicaciones de este equipo." : "No hay aplicaciones con audio abiertas.";
        foreach (var a in list ?? new())
        {
            if (!rows.TryGetValue(a.Id, out var r)) { r = new AppRow(a.Id, Host, api, RefreshAppsAsync); rows[a.Id] = r; appsPanel.Children.Add(r); }
            r.Apply(a);
        }
    }

    public void SetName(string real, AudioState? s)
    {
        realName = real;
        if (s is not null) alias = string.IsNullOrWhiteSpace(s.Alias) ? null : s.Alias;      // sin conexión se conserva el último nombre conocido
        var shown = alias ?? real; if (nm.Text != shown) nm.Text = shown;
    }

    static string Clock(double? sec)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, sec ?? 0));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    void SetPill(string text, IBrush c) { pillText.Text = text; pillText.Foreground = c == T.Muted ? T.Muted : T.Text; pillDot.Background = c; }

    public void Apply(bool online, string? error, AudioState? s, List<ListenState>? listen, bool localIsServer)
    {
        bool up = online && s is not null;
        isServer = s?.AudioServer == true;
        srvBtn.IsVisible = up; srvBtn.Content = isServer ? "Servidor de audio · Quitar" : "Usar como servidor de audio"; T.Style(srvBtn, isServer);
        appsBtn.IsVisible = up; appsPanel.IsVisible = expanded && up;
        var mine = listen?.FirstOrDefault(l => Host is not null && string.Equals(l.Host, Host, StringComparison.OrdinalIgnoreCase));
        listeningHere = mine is not null;
        // Si esa PC es el servidor, escucharla desde aquí crearía un bucle de audio; si esta PC es el servidor, ya las escucha a todas.
        listenBtn.IsVisible = up && Host is not null && !isServer;
        listenBtn.IsEnabled = !localIsServer; T.Style(listenBtn, listeningHere);
        listenBtn.Content = localIsServer ? (mine?.State == "connected" ? "Escuchada por este servidor" : "Conectando con el servidor…")
            : !listeningHere ? "Escuchar su audio aquí" : mine!.State == "connected" ? "Escuchando · Detener" : "Conectando… · Cancelar";
        // un solo botón visible ocupa todo el ancho
        Grid.SetColumnSpan(srvBtn, listenBtn.IsVisible ? 1 : 2); Grid.SetColumn(srvBtn, listenBtn.IsVisible ? 1 : 0);
        srvBtn.Margin = listenBtn.IsVisible ? new Thickness(4, 0, 0, 0) : new Thickness(0);
        actions.IsVisible = srvBtn.IsVisible || listenBtn.IsVisible;
        deskBtn.IsVisible = up && Host is not null;
        Grid.SetColumn(appsBtn, deskBtn.IsVisible ? 1 : 0); Grid.SetColumnSpan(appsBtn, deskBtn.IsVisible ? 1 : 2); extras.IsVisible = deskBtn.IsVisible || appsBtn.IsVisible;
        if (!up)
        {
            SetPill(error == "token" ? "Token rechazado" : "Sin conexión", T.Bad);
            controls.IsVisible = false; cover.Opacity = 0.5; note.Stroke = T.Bad; sub.Text = ""; meta.Text = "";
            title.Foreground = T.Muted; title.FontWeight = FontWeight.Normal; title.FontSize = 13;
            title.Text = error == "token" ? "Este equipo no acepta el token guardado. Desvincúlalo y vuelve a vincularlo." : "No responde. Comprueba que AudioLan esté abierto allí y el firewall permitido.";
            return;
        }
        controls.IsVisible = true; cover.Opacity = 1; title.FontWeight = FontWeight.SemiBold; title.FontSize = 15;
        SetPill("En línea", T.Good);
        muted = s!.Muted;
        mute.Content = T.Icon(s.Muted ? T.SpeakerOff : T.SpeakerOn, s.Muted ? T.Bad : T.Text, 20, true);
        vol.Opacity = s.Muted ? 0.45 : 1;
        if ((DateTime.UtcNow - touched).TotalSeconds > 1.2) { updating = true; vol.Value = Math.Clamp(s.Volume, 0, 100); updating = false; vv.Text = s.Volume.ToString(); }
        var m = s.Media; bool on = m?.Status == "Playing";
        play.Content = T.Icon(on ? T.Pause : T.Play, T.AccentText, 48 * 0.42);
        note.Stroke = on ? T.Accent : T.Muted; cover.BorderBrush = on ? T.Accent : T.Edge;
        if (m is null || string.IsNullOrWhiteSpace(m.Title)) { title.Text = "Sin reproducción"; title.Foreground = T.Muted; sub.Text = ""; meta.Text = ""; }
        else
        {
            title.Text = m.Title; title.Foreground = T.Text;
            sub.Text = string.Join("  ·  ", new[] { m.Artist, m.Album }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var clock = m.Duration is > 0 ? $"{Clock(m.Position)} / {Clock(m.Duration)}" : "";
            meta.Text = string.Join("  ·  ", new[] { MediaInfo.FriendlyApp(m.App), clock }.Where(x => !string.IsNullOrWhiteSpace(x)));
        }
    }
}

public class MainWindow : Window
{
    readonly ApiClient api;
    readonly StackPanel pairedPanel = new(), foundPanel = new(), btPanel = new();
    readonly TextBlock summary, foundEmpty, btEmpty, manualMsg;
    readonly TextBox manualUrl, manualToken;
    readonly Dictionary<string, PcCard> cards = new();
    readonly Dictionary<string, Control> foundCards = new(), btCards = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool busy;
    readonly ScrollViewer scroll;
    public bool Quitting;

    public MainWindow(ApiClient api)
    {
        this.api = api;
        Title = $"AudioLan · {Environment.MachineName}"; Icon = new WindowIcon(T.Logo);
        Width = 580; MinWidth = 460; SizeToContent = SizeToContent.Height; Background = T.Bg; WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // Cabecera
        var logo = new Image { Source = T.Logo, Width = 56, Height = 56 };
        summary = T.Label("Buscando equipos…", 13, FontWeight.Normal, T.Muted); summary.TextWrapping = TextWrapping.Wrap; summary.TextTrimming = TextTrimming.None;
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Children = { T.Label("AudioLan", 26, FontWeight.Bold), summary } };
        var settingsBtn = T.Btn("", false, 38); settingsBtn.Width = 110; settingsBtn.HorizontalAlignment = HorizontalAlignment.Right;
        settingsBtn.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { T.Icon("M12,8.5 A3.5,3.5 0 1 0 12.01,8.5 M12,2.5 V5 M12,19 V21.5 M2.5,12 H5 M19,12 H21.5 M5.3,5.3 L7,7 M17,17 L18.7,18.7 M5.3,18.7 L7,17 M17,7 L18.7,5.3", T.Text, 16, true), new TextBlock { Text = "Ajustes", VerticalAlignment = VerticalAlignment.Center } } };
        var tokenBtn = T.Btn("Copiar mi token", false, 38); tokenBtn.Width = 150;
        tokenBtn.Click += async (_, _) => { await (GetTopLevel(this)?.Clipboard?.SetTextAsync(UiBridge.Token) ?? Task.CompletedTask); tokenBtn.Content = "Copiado ✓"; await Task.Delay(1500); tokenBtn.Content = "Copiar mi token"; };
        settingsBtn.Click += async (_, _) => await new SettingsWindow(api).ShowDialog(this);
        var qrBtn = T.IconBtn("M3,3 H9 V9 H3 Z M15,3 H21 V9 H15 Z M3,15 H9 V21 H3 Z M15,15 H17 V17 H15 Z M19,15 H21 M15,19 H17 M19,19 H21 V21", 38, false, true);
        ToolTip.SetTip(qrBtn, "Vincular un celular con un código QR");
        qrBtn.Click += async (_, _) => await new PairWindow().ShowDialog(this);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { qrBtn, settingsBtn, tokenBtn } };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(2, 0, 0, 20) };
        Grid.SetColumn(logo, 0); Grid.SetColumn(titles, 1); Grid.SetColumn(buttons, 2);
        head.Children.Add(logo); head.Children.Add(titles); head.Children.Add(buttons);

        // Equipos detectados y vinculación manual
        foundEmpty = T.Label("No se detectó ningún otro equipo. Abre AudioLan en la otra PC y permite el firewall (en Debian: puertos 5055, 5058 TCP y 5056 UDP).", 12.5, FontWeight.Normal, T.Muted);
        foundEmpty.TextWrapping = TextWrapping.Wrap; foundEmpty.TextTrimming = TextTrimming.None;
        btEmpty = T.Label("No se encontró ningún equipo por Bluetooth. Solo salen los emparejados con esta PC (ajustes de Bluetooth del escritorio o bluetoothctl): empareja cada uno y abre AudioLan 1.23 o posterior en él. La búsqueda se repite cada 20 s.", 12.5, FontWeight.Normal, T.Muted);
        btEmpty.TextWrapping = TextWrapping.Wrap; btEmpty.TextTrimming = TextTrimming.None;
        manualUrl = T.Input("IP o nombre del equipo, por ejemplo 192.168.1.20"); manualToken = T.Input("Token de ese equipo");
        var pairBtn = T.Btn("Vincular", true, 40); pairBtn.Width = 108;
        manualMsg = T.Label("", 12, FontWeight.Normal, T.Bad); manualMsg.TextWrapping = TextWrapping.Wrap;
        pairBtn.Click += async (_, _) => await TryAdd(manualUrl.Text ?? "", manualToken.Text ?? "", manualMsg, () => { manualUrl.Text = ""; manualToken.Text = ""; });
        var manualRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 10, 0, 0) };
        manualToken.Margin = new Thickness(0, 0, 8, 0); Grid.SetColumn(manualToken, 0); Grid.SetColumn(pairBtn, 1);
        manualRow.Children.Add(manualToken); manualRow.Children.Add(pairBtn);
        var manual = T.CardBox(new StackPanel { Children = { manualUrl, manualRow, manualMsg } });

        Section("Conexión por red (LAN) · equipos detectados", out var s1); Section("Conexión por Bluetooth · equipos detectados", out var sBt); Section("Conexión por red (LAN) · vincular por dirección", out var s2);
        var body = new StackPanel { MaxWidth = 660, Margin = new Thickness(22, 20, 22, 24), Children = { head, pairedPanel, s1, foundEmpty, foundPanel, sBt, btEmpty, btPanel, s2, manual } };
        scroll = new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden, Content = new Border { Child = body } };
        Content = scroll;

        timer.Tick += async (_, _) => await Refresh();
        Opened += async (_, _) => { FitMax(); timer.Start(); scroll.ScrollToHome(); await Refresh(); scroll.ScrollToHome(); };
        Closing += (_, e) => { if (!Quitting) { e.Cancel = true; Hide(); timer.Stop(); } };
        Activated += async (_, _) => { if (!timer.IsEnabled) timer.Start(); await Refresh(); };
    }

    static void Section(string text, out TextBlock tb)
    {
        tb = T.Label(text.ToUpperInvariant(), 11, FontWeight.Bold, T.Muted); tb.Margin = new Thickness(4, 20, 0, 10); tb.TextTrimming = TextTrimming.None;
    }

    // El alto sigue al contenido, sin pasar del área útil de la pantalla (si no cabe, se desplaza con la rueda y sin barra).
    void FitMax()
    {
        var sc = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (sc is not null) MaxHeight = Math.Max(480, sc.WorkingArea.Height / sc.Scaling - 40);
    }

    public void ShowFront() { FitMax(); Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); if (!timer.IsEnabled) timer.Start(); _ = Refresh(); }

    Dictionary<string, string> aliasOf = new(StringComparer.OrdinalIgnoreCase);
    string Disp(string host) => aliasOf.TryGetValue(host, out var a) ? a : host;

    async Task Rename(string? host, string real, string? current)
    {
        var dlg = new Window { Title = "Cambiar nombre", Width = 400, SizeToContent = SizeToContent.Height, Background = T.Bg, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Icon = Icon };
        var head = T.Label("Nombre de esta PC", 15, FontWeight.Bold);
        var info = T.Label($"Se verá igual en todas las PCs y celulares vinculados. Su nombre real sigue siendo «{real}».", 12.5, FontWeight.Normal, T.Muted); info.TextWrapping = TextWrapping.Wrap; info.TextTrimming = TextTrimming.None;
        var box = T.Input(real); box.MaxLength = Aliases.MaxLength; box.Text = current ?? ""; box.Margin = new Thickness(0, 12, 0, 0);
        var save = T.Btn("Guardar", true, 36); var reset = T.Btn("Restablecer", false, 36); reset.IsEnabled = !string.IsNullOrEmpty(current);
        string? result = null;
        void Save() { result = box.Text?.Trim() ?? ""; dlg.Close(); }
        save.Click += (_, _) => Save(); reset.Click += (_, _) => { result = ""; dlg.Close(); };
        box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Save(); };
        var row = new UniformGrid { Columns = 2, Margin = new Thickness(0, 16, 0, 0), Children = { reset, save } };
        save.Margin = new Thickness(4, 0, 0, 0); reset.Margin = new Thickness(0, 0, 4, 0);
        dlg.Content = new StackPanel { Margin = new Thickness(22), Children = { head, info, box, row } };
        dlg.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await dlg.ShowDialog(this);
        if (result is not null) await api.PostAsync(host, "alias", new { name = result });      // la PC guarda su nombre y todas las demás lo leen de su estado
    }

    async Task<bool> Confirm(string host)
    {
        var yes = false;
        var dlg = new Window { Title = "AudioLan", Width = 380, SizeToContent = SizeToContent.Height, Background = T.Bg, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Icon = Icon };
        var ok = T.Btn("Desvincular", true, 36); var no = T.Btn("Cancelar", false, 36);
        ok.Click += (_, _) => { yes = true; dlg.Close(); }; no.Click += (_, _) => dlg.Close();
        var msg = T.Label($"¿Desvincular {host}?\nPodrás volver a vincularlo con su token.", 13); msg.TextWrapping = TextWrapping.Wrap;
        var row = new UniformGrid { Columns = 2, Margin = new Thickness(0, 16, 0, 0), Children = { no, ok } };
        ok.Margin = new Thickness(4, 0, 0, 0); no.Margin = new Thickness(0, 0, 4, 0);
        dlg.Content = new StackPanel { Margin = new Thickness(22), Children = { msg, row } };
        await dlg.ShowDialog(this);
        return yes;
    }

    async Task TryAdd(string url, string tok, TextBlock msg, Action? ok = null)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(tok)) { msg.Foreground = T.Bad; msg.Text = "Escribe la dirección y el token del otro equipo."; return; }
        msg.Foreground = T.Muted; msg.Text = "Conectando…";
        var (good, m) = await api.AddAsync(url, tok);
        msg.Foreground = T.Bad; msg.Text = good ? "" : m;
        if (good) { ok?.Invoke(); await Refresh(); }
    }

    async Task Refresh()
    {
        if (busy || !IsVisible) return;
        busy = true;
        try
        {
            var d = await api.PeersAsync();
            if (d is null) { summary.Text = "El agente local no responde"; return; }
            var live = new HashSet<string> { "" };
            aliasOf = d.Paired.Where(p => !string.IsNullOrWhiteSpace(p.State?.Alias)).ToDictionary(p => p.Host, p => p.State!.Alias!, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(d.Local.Alias)) aliasOf[d.Local.Host] = d.Local.Alias;
            bool localServer = d.Local.AudioServer;
            var tasks = new List<Task>();
            var local = Card("", null, d.Local.Host); local.SetName(d.Local.Host, d.Local); local.Apply(true, null, d.Local, d.Listening, false); tasks.Add(local.RefreshAppsAsync());
            foreach (var p in d.Paired)
            {
                live.Add(p.Host); var c = Card(p.Host, p.Host, p.Host); c.SetName(p.Host, p.State); c.Apply(p.Online, p.Error, p.State, d.Listening, localServer);
                if (p.Online) tasks.Add(c.RefreshAppsAsync());
            }
            await Task.WhenAll(tasks);
            foreach (var k in cards.Keys.Where(k => !live.Contains(k)).ToList()) { pairedPanel.Children.Remove(cards[k]); cards.Remove(k); }
            RenderFound(d.Found, foundPanel, foundCards, foundEmpty);
            RenderFound(d.BtFound ?? new List<Found>(), btPanel, btCards, btEmpty);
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
        c = new PcCard(host, title, api, Refresh, Confirm) { OnServer = on => SetAudioServer(host, on), OnRename = Rename };
        cards[key] = c; pairedPanel.Children.Add(c);
        return c;
    }

    void RenderFound(List<Found> list, StackPanel panel, Dictionary<string, Control> shown, TextBlock empty)
    {
        var names = list.Select(f => f.Host).ToHashSet();
        foreach (var k in shown.Keys.Where(k => !names.Contains(k)).ToList()) { panel.Children.Remove(shown[k]); shown.Remove(k); }
        empty.IsVisible = list.Count == 0;
        foreach (var f in list.Where(f => !shown.ContainsKey(f.Host)))
        {
            var tok = T.Input("Token de ese equipo"); var b = T.Btn("Vincular", true, 40); b.Width = 108;
            var m = T.Label("", 12, FontWeight.Normal, T.Bad); m.TextWrapping = TextWrapping.Wrap;
            b.Click += async (_, _) => await TryAdd(f.Url, tok.Text ?? "", m);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 10, 0, 0) };
            tok.Margin = new Thickness(0, 0, 8, 0); Grid.SetColumn(tok, 0); Grid.SetColumn(b, 1); row.Children.Add(tok); row.Children.Add(b);
            var card = T.CardBox(new StackPanel { Children = { T.Label(f.Host, 15, FontWeight.Bold), T.Label(f.Url.StartsWith("bt:") ? "Emparejado por Bluetooth" : f.Url.Replace("http://", ""), 12, FontWeight.Normal, T.Muted), row, m } });
            card.Margin = new Thickness(0, 0, 0, 14); card.CornerRadius = new CornerRadius(16);
            shown[f.Host] = card; panel.Children.Add(card);
        }
    }
}
