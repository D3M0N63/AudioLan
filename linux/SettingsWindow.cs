using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace AudioLan;

// Inicio automático con la sesión (estándar XDG: ~/.config/autostart).
public static class Autostart
{
    static string FilePath => Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "autostart", "audiolan.desktop");
    public static bool Enabled => File.Exists(FilePath);

    public static void Set(bool on)
    {
        try
        {
            if (!on) { File.Delete(FilePath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var exe = Environment.ProcessPath ?? "audiolan";
            File.WriteAllText(FilePath, $"[Desktop Entry]\nType=Application\nName=AudioLan\nComment=Audio, música y volumen de tus PCs\nExec=\"{exe}\" --minimized\nIcon=audiolan\nTerminal=false\nX-GNOME-Autostart-enabled=true\n");
        }
        catch { }
    }
}

public class SettingsWindow : Window
{
    readonly ApiClient api;
    string latency = "normal"; double gain = 1.0; bool muteSource = true;
    readonly Dictionary<string, Button> latBtns = new(), gainBtns = new(), muteBtns = new(), autoBtns = new();
    bool unattended, hideBanner; Dictionary<string, string> keys = new();
    readonly Dictionary<string, Button> tabBtns = new();
    readonly Dictionary<string, Button> unBtns = new(), bnBtns = new(), keyBtns = new();
    string? capturing;
    readonly TextBlock latHint = T.Label("", 12, FontWeight.Normal, T.Muted);

    public SettingsWindow(ApiClient api)
    {
        this.api = api;
        Title = "Ajustes"; Icon = new WindowIcon(T.Logo); Width = 480; SizeToContent = SizeToContent.Height; CanResize = false;
        Background = T.Bg; WindowStartupLocation = WindowStartupLocation.CenterOwner;

        latHint.TextWrapping = TextWrapping.Wrap; latHint.TextTrimming = TextTrimming.None;
        var audio = T.CardBox(new StackPanel { Spacing = 8, Children =
        {
            T.Label("Latencia", 14, FontWeight.Bold),
            Seg(latBtns, new[] { ("low", "Baja"), ("normal", "Normal"), ("stable", "Estable") }, v => { latency = v; Save(); Paint(); }),
            latHint,
            Gap(), T.Label("Potenciar volumen", 14, FontWeight.Bold),
            Seg(gainBtns, new[] { ("1", "100 %"), ("1.5", "150 %"), ("2", "200 %") }, v => { gain = double.Parse(v, System.Globalization.CultureInfo.InvariantCulture); Save(); Paint(); }),
            Note("Sube lo que se recibe por encima del 100 % sin que distorsione. Solo afecta a este equipo."),
            Gap(), T.Label("Silenciar el otro equipo", 14, FontWeight.Bold),
            Seg(muteBtns, new[] { ("1", "Sí"), ("0", "No") }, v => { muteSource = v == "1"; Save(); Paint(); }),
            Note("Mientras escuchas su audio aquí, ese equipo no suena por sus altavoces. Recupera su volumen al dejar de escuchar."),
        } });

        var sys = T.CardBox(new StackPanel { Spacing = 6, Children =
        {
            T.Label("Iniciar con la sesión", 14, FontWeight.Bold),
            Seg(autoBtns, new[] { ("1", "Sí"), ("0", "No") }, v => { Autostart.Set(v == "1"); Paint(); }),
            Note("AudioLan arranca minimizado en la bandeja."),
        } });

        var tokenBox = T.Input(""); tokenBox.Text = UiBridge.Token; tokenBox.IsReadOnly = true; tokenBox.FontFamily = new FontFamily("monospace");
        var copy = T.Btn("Copiar token", false, 38);
        copy.Click += async (_, _) => { await (GetTopLevel(this)?.Clipboard?.SetTextAsync(UiBridge.Token) ?? Task.CompletedTask); copy.Content = "Copiado ✓"; await Task.Delay(1500); copy.Content = "Copiar token"; };
        var qrPhone = T.Btn("Vincular un celular (QR)…", false, 38);
        qrPhone.Click += async (_, _) => await new PairWindow().ShowDialog(this);
        var me = T.CardBox(new StackPanel { Spacing = 8, Children =
        {
            T.Label(Environment.MachineName, 15, FontWeight.Bold),
            Note($"AudioLan {AppInfo.Version.ToString(3)} para Linux · puerto 5055. Pega este token en los otros equipos para vincularlos."),
            tokenBox, copy, qrPhone
        } });

        var remote = T.CardBox(new StackPanel { Spacing = 6, Children =
        {
            T.Label("Aceptar control sin preguntar", 14, FontWeight.Bold),
            Seg(unBtns, new[] { ("1", "Sí"), ("0", "No") }, v => { unattended = v == "1"; SaveRemote(); Paint(); }),
            Note(X11Note()),
            T.Label("Mostrar aviso «está controlando esta PC»", 14, FontWeight.Bold),
            Seg(bnBtns, new[] { ("1", "Sí"), ("0", "No") }, v => { hideBanner = v == "0"; SaveRemote(); Paint(); }),
            Note("La barra roja con el botón «Detener» que sale en esta PC mientras alguien la controla. Si la ocultas, quien esté delante no se entera de que la controlan."),
        } });

        var keyRows = new StackPanel { Spacing = 6 };
        foreach (var (id, def, desc) in HotkeyService.Defs)
        {
            var b = T.Btn("", false, 32); b.MinWidth = 190; b.HorizontalAlignment = HorizontalAlignment.Right; keyBtns[id] = b;
            b.Click += (_, _) => { capturing = id; Paint(); Focus(); };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var l = T.Label(desc, 13); l.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(b, 1); row.Children.Add(l); row.Children.Add(b); keyRows.Children.Add(row);
        }
        var reset = T.Btn("Restablecer atajos", false, 34); T.Ghost(reset); reset.Click += (_, _) => { keys = new(); SaveKeys(); };
        var hot = T.CardBox(new StackPanel { Spacing = 8, Children =
        {
            T.Label("Atajos globales", 14, FontWeight.Bold),
            Note(HotkeyService.Supported ? "Funcionan con AudioLan minimizado. Pulsa uno y luego la nueva combinación (con Ctrl o Alt); Esc cancela." : "Los atajos globales necesitan una sesión Xorg (X11). En Wayland no están disponibles."),
            keyRows, reset
        } });
        hot.IsVisible = true;

        updMsg = Note("");
        updCheck = T.Btn("Buscar actualizaciones", false, 38); updInstall = T.Btn("Instalar", true, 38); updInstall.IsVisible = false; updInstall.Margin = new Thickness(0, 6, 0, 0);
        updCheck.Click += async (_, _) =>
        {
            updCheck.IsEnabled = false; updMsg.Text = "Buscando…";
            var u = await api.CheckUpdateAsync();
            updCheck.IsEnabled = true;
            if (u is null) { updMsg.Text = "No se pudo comprobar."; return; }
            if (u.Host is not null) { updMsg.Text = $"Hay una versión nueva: {u.Version} (tienes {u.Current})."; updInstall.Content = $"Instalar {u.Version}"; updInstall.IsVisible = true; }
            else updMsg.Text = u.Reachable == 0 ? "No se pudo consultar GitHub." : $"Estás al día ({u.Current}).";
        };
        updInstall.Click += async (_, _) =>
        {
            updInstall.IsEnabled = false; updCheck.IsEnabled = false; updMsg.Text = "Descargando e instalando… se pedirá tu contraseña de administrador.";
            var (ok, msg) = await api.ApplyUpdateAsync(LinuxUpdate.GhHost);
            if (ok) updMsg.Text = "Instalado. AudioLan se reinicia…"; else { updMsg.Text = msg; updInstall.IsEnabled = true; updCheck.IsEnabled = true; }
        };
        var upd = T.CardBox(new StackPanel { Spacing = 6, Children = { T.Label("Actualizaciones", 14, FontWeight.Bold), Note("Se descargan de GitHub y se comprueba su suma SHA-256 antes de instalar."), updMsg, updCheck, updInstall } });

        const string fw = "sudo ufw allow 5055/tcp && sudo ufw allow 5058/tcp && sudo ufw allow 5059/tcp && sudo ufw allow 5056/udp";
        var fwBox = T.Input(""); fwBox.Text = fw; fwBox.IsReadOnly = true; fwBox.FontFamily = new FontFamily("monospace"); fwBox.FontSize = 12;
        var fwCopy = T.Btn("Copiar comando", false, 38);
        fwCopy.Click += async (_, _) => { await (GetTopLevel(this)?.Clipboard?.SetTextAsync(fw) ?? Task.CompletedTask); fwCopy.Content = "Copiado ✓"; await Task.Delay(1500); fwCopy.Content = "Copiar comando"; };
        var net = T.CardBox(new StackPanel { Spacing = 8, Children =
        {
            T.Label("Liberar puertos del cortafuegos", 14, FontWeight.Bold),
            Note("Si usas ufw, pega esta línea en una terminal para que las otras PCs te vean (5055, 5058 y 5059 TCP; 5056 UDP). Si ves «token equivocado» o «no se pudo conectar», suele ser esto."),
            fwBox, fwCopy
        } });

        var btLog = T.Btn("Copiar ruta del registro", false, 38);
        var logPath = Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } cfg ? cfg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "audiolan", "desktop.log");
        btLog.Click += async (_, _) => { await (GetTopLevel(this)?.Clipboard?.SetTextAsync(logPath) ?? Task.CompletedTask); btLog.Content = "Copiado ✓"; await Task.Delay(1500); btLog.Content = "Copiar ruta del registro"; };
        var btCard = T.CardBox(new StackPanel { Spacing = 8, Children =
        {
            T.Label("Conectar dos equipos por Bluetooth", 14, FontWeight.Bold),
            Note("Sin red compartida: control, audio y escritorio entre PCs con Debian o Windows, y celulares Android."),
            Note("1. Activa el Bluetooth en los dos equipos y ponlos cerca."),
            Note("2. Empareja los dos equipos (ajustes de Bluetooth del escritorio, o en una terminal: bluetoothctl → scan on → pair DIRECCIÓN → trust DIRECCIÓN). Confirma el código en los dos. AudioLan no empareja por sí solo."),
            Note("3. Abre AudioLan 1.23 o posterior en los dos."),
            Note("4. En la ventana principal, en «Conexión por Bluetooth · equipos detectados», espera hasta 20 segundos a que aparezca el otro."),
            Note("5. En el otro equipo pulsa «Copiar mi token», pégalo en la tarjeta de este y pulsa Vincular."),
            Note("6. Para que se vean entre sí, repite el paso 5 en el otro sentido."),
            Note("Celular Android: empareja el celular, abre la app y pulsa «Compartir audio» (acepta el permiso de Bluetooth). Su token está en «Dirección y token de este celular»."),
            Note("Si el audio del celular suena doble o adelantado: en el celular, Ajustes → Bluetooth → toca esta PC → desactiva «Audio multimedia» (y «Llamadas»). Así el celular solo manda el sonido por AudioLan y no también como parlante Bluetooth de la PC. Deja activado el resto."),
            Note("Por Bluetooth el audio llega comprimido, con unos 200 a 450 ms de retraso, y el escritorio va a unos 10 fotogramas por segundo. Si algo falla, mira las líneas que empiezan por «bluetooth:» en el registro:"),
            T.Label("Entrar desde otra red", 14, FontWeight.Bold),
            Note("Controla un equipo que está en otra red, por un túnel cifrado (HTTPS) y sin abrir puertos del router."),
            Note("1. En el equipo que quieres controlar instala Cloudflare Tunnel (cloudflared; para Debian, el paquete .deb de developers.cloudflare.com/cloudflare-one/connections/connect-networks/downloads) o en Windows: winget install Cloudflare.cloudflared."),
            Note("2. Para probar sin cuenta, ejecuta en ese equipo: cloudflared tunnel --url http://localhost:5055. Muestra una dirección https://….trycloudflare.com (cambia cada vez). Para una dirección fija, crea un túnel con nombre en tu cuenta de Cloudflare que apunte a http://localhost:5055."),
            Note("3. En este equipo, en «Vincular por dirección», pega esa dirección https:// y el token del otro, y pulsa Vincular."),
            Note("4. Usa volumen, música, escuchar audio y escritorio como siempre. El audio y el escritorio van comprimidos, como por Bluetooth. Quien conozca la dirección y el token controla ese equipo: no compartas el token."),
            T.Label(logPath, 11.5, FontWeight.Normal, T.Muted),
            btLog
        } });

        var close = T.Btn("Cerrar", false, 38); close.Click += (_, _) => Close();
        // Pestañas: cada grupo de ajustes en su panel, para que la ventana no sea una lista interminable.
        var panels = new (string Key, string Title, Control Body)[]
        {
            ("audio", "Audio", audio), ("keys", "Atajos", hot), ("remote", "Remoto", remote), ("bt", "Conexión", btCard),
            ("general", "General", new StackPanel { Spacing = 12, Children = { sys, net, upd, me } })
        };
        var tabGrid = new UniformGrid { Columns = panels.Length };
        foreach (var (key, title, body) in panels)
        {
            var tb = T.SegBtn(title); tabBtns[key] = tb; tabGrid.Children.Add(tb);
            tb.Click += (_, _) => { foreach (var p in panels) p.Body.IsVisible = p.Key == key; foreach (var (k, bt) in tabBtns) T.SegStyle(bt, k == key); };
            body.IsVisible = key == "audio";
        }
        foreach (var (k, bt) in tabBtns) T.SegStyle(bt, k == "audio");
        var stack = new StackPanel { Spacing = 14 };
        foreach (var p in panels) p.Body.MinHeight = 0;
        stack.Children.Add(T.SegBox(tabGrid));
        var holder = new Panel { MinHeight = 470 };
        foreach (var p in panels) { p.Body.VerticalAlignment = VerticalAlignment.Top; holder.Children.Add(p.Body); }
        stack.Children.Add(holder);
        stack.Children.Add(close);
        Content = new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, MaxHeight = 760, Content = new Border { Padding = new Thickness(20), Child = stack } };
        KeyDown += OnCaptureKey;

        Opened += async (_, _) =>
        {
            var s = await api.GetSettingsAsync();
            if (s is not null) { latency = s.Latency; gain = s.Gain; muteSource = s.MuteSource; unattended = s.Unattended == true; hideBanner = s.HideBanner == true; keys = s.Keys is null ? new() : new(s.Keys); }
            Paint();
        };
        Paint();
    }

    static TextBlock Head(string t) { var b = T.Label(t, 11, FontWeight.Bold, T.Muted); b.Margin = new Thickness(2, 6, 0, -4); return b; }
    static TextBlock Note(string t) { var b = T.Label(t, 12, FontWeight.Normal, T.Muted); b.TextWrapping = TextWrapping.Wrap; b.TextTrimming = TextTrimming.None; return b; }
    static Control Gap() => new Border { Height = 8 };

    static Control Seg(Dictionary<string, Button> store, (string Key, string Text)[] items, Action<string> pick)
    {
        var g = new UniformGrid { Columns = items.Length };
        foreach (var (k, t) in items) { var b = T.SegBtn(t); b.Click += (_, _) => pick(k); store[k] = b; g.Children.Add(b); }
        return T.SegBox(g);
    }

    void Paint()
    {
        foreach (var (k, b) in latBtns) T.SegStyle(b, k == latency);
        foreach (var (k, b) in gainBtns) T.SegStyle(b, Math.Abs(double.Parse(k, System.Globalization.CultureInfo.InvariantCulture) - gain) < 0.01);
        foreach (var (k, b) in muteBtns) T.SegStyle(b, (k == "1") == muteSource);
        foreach (var (k, b) in autoBtns) T.SegStyle(b, (k == "1") == Autostart.Enabled);
        foreach (var (k, b) in unBtns) T.SegStyle(b, (k == "1") == unattended);
        foreach (var (k, b) in bnBtns) T.SegStyle(b, (k == "1") == !hideBanner);
        foreach (var (id, def, _) in HotkeyService.Defs)
        {
            var combo = keys.TryGetValue(id, out var c) && !string.IsNullOrWhiteSpace(c) ? c : def;
            var st = HotkeyService.Status.FirstOrDefault(x => x.Id == id);
            keyBtns[id].Content = capturing == id ? "Pulsa la combinación…" : Combo.Pretty(combo) + (st is { Ok: false } && HotkeyService.Supported ? "  ⚠" : "");
            T.Style(keyBtns[id], capturing == id);
        }
        latHint.Text = latency switch { "low" => "Poco retraso (unos 60 ms); puede cortarse si la red va justa.", "stable" => "Más margen (unos 250 ms): sonido continuo aunque la red falle un poco.", _ => "Equilibrado (unos 120 ms). Recomendado." };
    }

    static string X11Note() => "Si está en «No», cada petición de control pide permiso en esta PC. En «Sí» se acepta sola con la sesión visible: útil para un equipo sin teclado ni monitor, pero cualquiera con el token podría controlarla.";

    void SaveRemote() => _ = api.SetSettingsAsync(new AudioSettings(latency, gain, muteSource, null, unattended, null, hideBanner));
    void SaveKeys() { _ = api.SetSettingsAsync(new AudioSettings(latency, gain, muteSource, new Dictionary<string, string>(keys))); capturing = null; Paint(); _ = Task.Delay(500).ContinueWith(_ => Avalonia.Threading.Dispatcher.UIThread.Post(Paint)); }

    void OnCaptureKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (capturing is null) return;
        e.Handled = true;
        if (e.Key == Avalonia.Input.Key.Escape) { capturing = null; Paint(); return; }
        if (e.Key is Avalonia.Input.Key.LeftCtrl or Avalonia.Input.Key.RightCtrl or Avalonia.Input.Key.LeftAlt or Avalonia.Input.Key.RightAlt or Avalonia.Input.Key.LeftShift or Avalonia.Input.Key.RightShift or Avalonia.Input.Key.LWin or Avalonia.Input.Key.RWin) return;
        bool ctrl = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control), alt = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt), shift = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift);
        var combo = Combo.Format(ctrl, alt, shift, e.Key.ToString());
        if (!Combo.TryParse(combo, out _, out _)) return;           // exige Ctrl o Alt y una tecla conocida
        keys[capturing] = combo; SaveKeys();
    }

    Button updCheck = null!, updInstall = null!; TextBlock updMsg = null!;

    void Save() => _ = api.SetSettingsAsync(new AudioSettings(latency, gain, muteSource));
}
