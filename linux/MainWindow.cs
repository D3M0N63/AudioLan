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
        mute = T.IconBtn(T.Speaker, 28);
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
        T.SetIcon(mute, T.Speaker, a.Muted ? T.Bad : T.Text, 28);
        vol.Opacity = a.Muted ? 0.45 : 1;
        if ((DateTime.UtcNow - touched).TotalSeconds > 1.2) { updating = true; vol.Value = Math.Clamp(a.Volume, 0, 100); updating = false; vv.Text = a.Volume.ToString(); }
    }
}

class PcCard : Border
{
    public readonly string? Host;
    readonly ApiClient api; readonly Func<Task> refresh;
    readonly TextBlock title, sub, vv, pill;
    readonly Border pillBox;
    readonly Button prev, play, next, mute, remove, listenBtn, srvBtn, appsBtn;
    readonly Slider vol; readonly StackPanel playback, appsPanel; readonly TextBlock appsMsg;
    readonly Dictionary<string, AppRow> rows = new();
    public Func<bool, Task>? OnServer;
    bool isServer, muted, listeningHere, expanded, updating;
    DateTime touched = DateTime.MinValue, lastSend = DateTime.MinValue;

    public PcCard(string? host, string displayName, ApiClient api, Func<Task> refresh, Func<string, Task<bool>> confirmRemove)
    {
        Host = host; this.api = api; this.refresh = refresh;
        Background = T.Card; BorderBrush = T.Edge; BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(14); Padding = new Thickness(20, 16, 20, 16);
        Margin = new Thickness(0, 0, 0, 12);

        // Cabecera: nombre, etiqueta, estado y botón de desvincular
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"), Height = 30 };
        var nm = T.Label(displayName, 15, FontWeight.Bold); nm.VerticalAlignment = VerticalAlignment.Center;
        var tag = T.Label(host is null ? "ESTA PC" : "", 10, FontWeight.Bold, T.Muted); tag.VerticalAlignment = VerticalAlignment.Center; tag.Margin = new Thickness(8, 2, 0, 0);
        pill = T.Label("", 12, FontWeight.Normal, T.Muted); pill.TextTrimming = TextTrimming.None;
        pillBox = new Border { Background = T.Field, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 4), Child = pill, VerticalAlignment = VerticalAlignment.Center };
        remove = T.IconBtn(T.Close, 26, false, true); remove.IsVisible = host is not null; remove.Margin = new Thickness(6, 0, -8, 0);
        remove.Content = T.Icon(T.Close, T.Muted, 10, true);
        remove.Click += async (_, _) => { if (await confirmRemove(host!)) { await api.RemoveAsync(host!); await refresh(); } };
        Grid.SetColumn(nm, 0); Grid.SetColumn(tag, 1); Grid.SetColumn(pillBox, 3); Grid.SetColumn(remove, 4);
        head.Children.Add(nm); head.Children.Add(tag); head.Children.Add(pillBox); head.Children.Add(remove);

        title = T.Label("", 14); sub = T.Label("", 12, FontWeight.Normal, T.Muted);
        title.Margin = new Thickness(0, 10, 0, 0); title.TextWrapping = TextWrapping.Wrap; title.TextTrimming = TextTrimming.CharacterEllipsis;

        // Controles de reproducción y volumen
        prev = T.IconBtn(T.Prev, 34); play = T.IconBtn(T.Play, 44, true); next = T.IconBtn(T.Next, 34); mute = T.IconBtn(T.Speaker, 34);
        prev.Click += async (_, _) => { await api.PostAsync(host, "media/prev"); await refresh(); };
        play.Click += async (_, _) => { await api.PostAsync(host, "media/toggle"); await refresh(); };
        next.Click += async (_, _) => { await api.PostAsync(host, "media/next"); await refresh(); };
        mute.Click += async (_, _) => { await api.PostAsync(host, "mute", new { muted = !muted }); await refresh(); };
        vol = T.Slide(); vol.Margin = new Thickness(6, 0); vol.VerticalAlignment = VerticalAlignment.Center;
        vv = T.Label("", 13, FontWeight.Bold, T.Muted); vv.Width = 36; vv.TextAlignment = TextAlignment.Right; vv.VerticalAlignment = VerticalAlignment.Center;
        vol.ValueChanged += (_, _) =>
        {
            if (updating) return;
            touched = DateTime.UtcNow; vv.Text = ((int)vol.Value).ToString();
            if ((DateTime.UtcNow - lastSend).TotalMilliseconds > 70) { lastSend = DateTime.UtcNow; _ = api.PostAsync(host, "volume", new { value = (int)vol.Value }); }
        };
        vol.PointerReleased += (_, _) => { touched = DateTime.UtcNow; _ = api.PostAsync(host, "volume", new { value = (int)vol.Value }); };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*,Auto"), Margin = new Thickness(0, 12, 0, 0), Height = 46 };
        var cells = new Control[] { prev, play, next, mute, vol, vv };
        for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); row.Children.Add(cells[i]); cells[i].VerticalAlignment = VerticalAlignment.Center; }
        play.Margin = new Thickness(4, 0); mute.Margin = new Thickness(10, 0, 0, 0);

        listenBtn = T.Btn("Escuchar su audio aquí"); listenBtn.IsVisible = false;
        listenBtn.Click += async (_, _) => { if (listeningHere) await api.StopListenAsync(host); else await api.ListenAsync(host!); await refresh(); };
        srvBtn = T.Btn("Usar como servidor de audio"); srvBtn.IsVisible = false;
        srvBtn.Click += async (_, _) => { if (OnServer is not null) { srvBtn.IsEnabled = false; await OnServer(!isServer); srvBtn.IsEnabled = true; await refresh(); } };
        appsBtn = T.Btn("Volumen por aplicación  ▾", false, 32); appsBtn.IsVisible = false;
        appsMsg = T.Label("", 12, FontWeight.Normal, T.Muted); appsMsg.Margin = new Thickness(2, 6);
        appsPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0), IsVisible = false, Children = { appsMsg } };
        appsBtn.Click += (_, _) =>
        {
            expanded = !expanded; appsBtn.Content = expanded ? "Ocultar aplicaciones  ▴" : "Volumen por aplicación  ▾";
            appsPanel.IsVisible = expanded; if (expanded) _ = RefreshAppsAsync();
        };

        foreach (var b in new[] { listenBtn, srvBtn, appsBtn }) b.Margin = new Thickness(0, 8, 0, 0);
        playback = new StackPanel { Children = { title, sub, row } };
        Child = new StackPanel { Children = { head, playback, listenBtn, srvBtn, appsBtn, appsPanel } };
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

    void SetPill(string text, IBrush c) { pill.Text = "●  " + text; pill.Foreground = c; }

    public void Apply(bool online, string? error, AudioState? s, List<ListenState>? listen, bool localIsServer)
    {
        bool up = online && s is not null;
        isServer = s?.AudioServer == true;
        srvBtn.IsVisible = up; srvBtn.Content = isServer ? "Servidor de audio  ·  Quitar" : "Usar como servidor de audio"; T.Style(srvBtn, isServer);
        appsBtn.IsVisible = up; appsPanel.IsVisible = expanded && up;
        var mine = listen?.FirstOrDefault(l => Host is not null && string.Equals(l.Host, Host, StringComparison.OrdinalIgnoreCase));
        listeningHere = mine is not null;
        // Si esa PC es el servidor, escucharla desde aquí crearía un bucle de audio; si esta PC es el servidor, ya las escucha a todas.
        listenBtn.IsVisible = up && Host is not null && !isServer;
        listenBtn.IsEnabled = !localIsServer; T.Style(listenBtn, listeningHere);
        listenBtn.Content = localIsServer ? (mine?.State == "connected" ? "Escuchada por este servidor" : "Conectando con el servidor…")
            : !listeningHere ? "Escuchar su audio aquí" : mine!.State == "connected" ? "Escuchando aquí · Detener" : "Conectando… · Cancelar";
        if (!up)
        {
            SetPill(error == "token" ? "Token rechazado" : "Sin conexión", T.Bad);
            title.Foreground = T.Muted; sub.Text = ""; prev.IsVisible = play.IsVisible = next.IsVisible = mute.IsVisible = vol.IsVisible = vv.IsVisible = false;
            title.Text = error == "token" ? "Este equipo no acepta el token guardado. Desvincúlalo y vuelve a vincularlo." : "No responde. Comprueba que AudioLan esté abierto allí y el firewall permitido.";
            return;
        }
        prev.IsVisible = play.IsVisible = next.IsVisible = mute.IsVisible = vol.IsVisible = vv.IsVisible = true;
        SetPill("En línea", T.Good);
        muted = s!.Muted;
        T.SetIcon(mute, T.Speaker, s.Muted ? T.Bad : T.Text, 34);
        vol.Opacity = s.Muted ? 0.45 : 1;
        if ((DateTime.UtcNow - touched).TotalSeconds > 1.2) { updating = true; vol.Value = Math.Clamp(s.Volume, 0, 100); updating = false; vv.Text = s.Volume.ToString(); }
        var m = s.Media;
        play.Content = T.Icon(m?.Status == "Playing" ? T.Pause : T.Play, T.AccentText, 44 * 0.45);
        if (m is null || string.IsNullOrWhiteSpace(m.Title)) { title.Text = "Sin reproducción"; title.Foreground = T.Muted; sub.Text = ""; }
        else { title.Text = m.Title; title.Foreground = T.Text; sub.Text = string.IsNullOrWhiteSpace(m.Artist) ? "" : m.Artist; }
    }
}

public class MainWindow : Window
{
    readonly ApiClient api;
    readonly StackPanel pairedPanel = new(), foundPanel = new();
    readonly TextBlock summary, foundEmpty, manualMsg;
    readonly TextBox manualUrl, manualToken;
    readonly Dictionary<string, PcCard> cards = new();
    readonly Dictionary<string, Control> foundCards = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool busy;
    readonly ScrollViewer scroll;
    public bool Quitting;

    public MainWindow(ApiClient api)
    {
        this.api = api;
        Title = $"AudioLan · {Environment.MachineName}"; Icon = new WindowIcon(T.Logo);
        Width = 580; MinWidth = 460; Height = 860; Background = T.Bg; WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // Cabecera
        var logo = new Image { Source = T.Logo, Width = 52, Height = 52 };
        summary = T.Label("Buscando equipos…", 13, FontWeight.Normal, T.Muted);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Children = { T.Label("AudioLan", 24, FontWeight.Bold), summary } };
        var settingsBtn = T.Btn("Ajustes", false, 36); settingsBtn.Width = 90; settingsBtn.HorizontalAlignment = HorizontalAlignment.Right;
        var tokenBtn = T.Btn("Copiar mi token", false, 36); tokenBtn.Width = 150;
        tokenBtn.Click += async (_, _) => { await (GetTopLevel(this)?.Clipboard?.SetTextAsync(UiBridge.Token) ?? Task.CompletedTask); tokenBtn.Content = "Copiado ✓"; await Task.Delay(1500); tokenBtn.Content = "Copiar mi token"; };
        settingsBtn.Click += async (_, _) => await new SettingsWindow(api).ShowDialog(this);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { settingsBtn, tokenBtn } };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 18) };
        Grid.SetColumn(logo, 0); Grid.SetColumn(titles, 1); Grid.SetColumn(buttons, 2);
        head.Children.Add(logo); head.Children.Add(titles); head.Children.Add(buttons);

        // Equipos detectados y vinculación manual
        foundEmpty = T.Label("No se detectó ningún otro equipo. Abre AudioLan en la otra PC y permite el firewall (en Debian: puertos 5055, 5058 TCP y 5056 UDP).", 12.5, FontWeight.Normal, T.Muted);
        foundEmpty.TextWrapping = TextWrapping.Wrap; foundEmpty.TextTrimming = TextTrimming.None;
        manualUrl = T.Input("IP o nombre del equipo, por ejemplo 192.168.1.20"); manualToken = T.Input("Token de ese equipo");
        var pairBtn = T.Btn("Vincular", true, 40); pairBtn.Width = 108;
        manualMsg = T.Label("", 12, FontWeight.Normal, T.Bad); manualMsg.TextWrapping = TextWrapping.Wrap;
        pairBtn.Click += async (_, _) => await TryAdd(manualUrl.Text ?? "", manualToken.Text ?? "", manualMsg, () => { manualUrl.Text = ""; manualToken.Text = ""; });
        var manualRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 10, 0, 0) };
        manualToken.Margin = new Thickness(0, 0, 8, 0); Grid.SetColumn(manualToken, 0); Grid.SetColumn(pairBtn, 1);
        manualRow.Children.Add(manualToken); manualRow.Children.Add(pairBtn);
        var manual = T.CardBox(new StackPanel { Children = { manualUrl, manualRow, manualMsg } });

        Section("Equipos detectados en la red", out var s1); Section("Vincular por dirección", out var s2);
        var body = new StackPanel { MaxWidth = 660, Margin = new Thickness(22, 20, 22, 24), Children = { head, pairedPanel, s1, foundEmpty, foundPanel, s2, manual } };
        scroll = new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden, Content = new Border { Child = body } };
        Content = scroll;

        timer.Tick += async (_, _) => await Refresh();
        Opened += async (_, _) => { timer.Start(); scroll.ScrollToHome(); await Refresh(); scroll.ScrollToHome(); };
        Closing += (_, e) => { if (!Quitting) { e.Cancel = true; Hide(); timer.Stop(); } };
        Activated += async (_, _) => { if (!timer.IsEnabled) timer.Start(); await Refresh(); };
    }

    static void Section(string text, out TextBlock tb)
    {
        tb = T.Label(text.ToUpperInvariant(), 11, FontWeight.Bold, T.Muted); tb.Margin = new Thickness(2, 18, 0, 10);
    }

    public void ShowFront() { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); if (!timer.IsEnabled) timer.Start(); _ = Refresh(); }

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
            bool localServer = d.Local.AudioServer;
            var tasks = new List<Task>();
            var local = Card("", null, d.Local.Host); local.Apply(true, null, d.Local, d.Listening, false); tasks.Add(local.RefreshAppsAsync());
            foreach (var p in d.Paired)
            {
                live.Add(p.Host); var c = Card(p.Host, p.Host, p.Host); c.Apply(p.Online, p.Error, p.State, d.Listening, localServer);
                if (p.Online) tasks.Add(c.RefreshAppsAsync());
            }
            await Task.WhenAll(tasks);
            foreach (var k in cards.Keys.Where(k => !live.Contains(k)).ToList()) { pairedPanel.Children.Remove(cards[k]); cards.Remove(k); }
            RenderFound(d.Found);
            int total = 1 + d.Paired.Count, up = 1 + d.Paired.Count(p => p.Online);
            summary.Text = total == 1 ? "Solo esta PC" : up == total ? $"{total} equipos en línea" : $"{up} de {total} equipos en línea";
            var srv = d.Paired.Where(p => p.State?.AudioServer == true).Select(p => p.Host).Concat(d.Local.AudioServer ? new[] { d.Local.Host } : Array.Empty<string>()).FirstOrDefault();
            if (srv is not null) summary.Text += $" · servidor de audio: {srv}";
            else if (d.Listening?.Where(l => l.State == "connected").Select(l => l.Host).ToList() is { Count: > 0 } ls) summary.Text += $" · escuchando a {string.Join(", ", ls)}";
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
        c = new PcCard(host, title, api, Refresh, Confirm) { OnServer = on => SetAudioServer(host, on) };
        cards[key] = c; pairedPanel.Children.Add(c);
        return c;
    }

    void RenderFound(List<Found> list)
    {
        var names = list.Select(f => f.Host).ToHashSet();
        foreach (var k in foundCards.Keys.Where(k => !names.Contains(k)).ToList()) { foundPanel.Children.Remove(foundCards[k]); foundCards.Remove(k); }
        foundEmpty.IsVisible = list.Count == 0;
        foreach (var f in list.Where(f => !foundCards.ContainsKey(f.Host)))
        {
            var tok = T.Input("Token de ese equipo"); var b = T.Btn("Vincular", true, 40); b.Width = 108;
            var m = T.Label("", 12, FontWeight.Normal, T.Bad); m.TextWrapping = TextWrapping.Wrap;
            b.Click += async (_, _) => await TryAdd(f.Url, tok.Text ?? "", m);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 10, 0, 0) };
            tok.Margin = new Thickness(0, 0, 8, 0); Grid.SetColumn(tok, 0); Grid.SetColumn(b, 1); row.Children.Add(tok); row.Children.Add(b);
            var card = T.CardBox(new StackPanel { Children = { T.Label(f.Host, 15, FontWeight.Bold), T.Label(f.Url.Replace("http://", ""), 12, FontWeight.Normal, T.Muted), row, m } });
            card.Margin = new Thickness(0, 0, 0, 12);
            foundCards[f.Host] = card; foundPanel.Children.Add(card);
        }
    }
}
