using System.Drawing;
using System.Windows.Forms;

namespace AudioLan;

public class SettingsForm : Form
{
    readonly ApiClient api;
    readonly Label status;
    readonly TextButton check, install;
    string? updateHost;
    readonly TextButton[] latBtns, gainBtns;
    readonly Label latHint;
    readonly Dictionary<string, (Label Desc, TextButton Btn)> hkRows = new();
    readonly Label hkHint;
    string? capturingId;
    readonly TextButton[] muteBtns;
    bool muteSource = true, allPhones = true;
    readonly TextButton[] phoneBtns = new TextButton[2];
    bool unattended, hideBanner;
    readonly TextButton[] unBtns = new TextButton[2], bnBtns = new TextButton[2];
    string latency = "normal"; double gain = 1.0;
    static readonly string[] LatKeys = { "low", "normal", "stable" };
    static readonly double[] GainVals = { 1.0, 1.5, 2.0 };
    static readonly string[] LatHints =
    {
        "Menor retraso (unos 70 ms). Puede cortarse si el Wi-Fi no es estable.",
        "Equilibrado (unos 120 ms). Recomendado.",
        "Sin cortes y mejor calidad (unos 250 ms), pero el sonido llega más tarde que la imagen."
    };

    public SettingsForm(ApiClient api)
    {
        this.api = api;
        Icon = AppIcon.Window; Text = "Ajustes";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(500, 690);
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(9.5f);

        var sec = Theme.Lbl("ACTUALIZACIONES", Theme.F(8, FontStyle.Bold), Theme.Muted, Theme.Bg, 20, 6, 300, 18);
        var card = new RoundPanel { Left = 20, Top = 32, Width = 420, Height = 176 };
        var ver = Theme.Lbl($"AudioLan {AppInfo.Version.ToString(3)}", Theme.F(12, FontStyle.Bold), Theme.Text, card.Fill, 20, 16, 380, 24);
        var sub = Theme.Lbl("Busca versiones nuevas en GitHub.", Theme.F(9), Theme.Muted, card.Fill, 20, 42, 380, 18);
        status = Theme.Lbl("", Theme.F(9.5f), Theme.Text, card.Fill, 20, 70, 380, 40);
        check = new TextButton("Buscar actualizaciones", 190) { Left = 20, Top = 120 };
        install = new TextButton("Instalar y reiniciar", 170, true) { Left = 220, Top = 120, Visible = false };
        check.Click += async (_, _) => await Check();
        install.Click += async (_, _) => await Install();
        card.Controls.AddRange(new Control[] { ver, sub, status, check, install });

        var sec2 = Theme.Lbl("AUDIO RECIBIDO DE OTRA PC", Theme.F(8, FontStyle.Bold), Theme.Muted, Theme.Bg, 20, 6, 300, 18);
        var card2 = new RoundPanel { Left = 20, Top = 32, Width = 420, Height = 490 };
        var t1 = Theme.Lbl("Latencia", Theme.F(10.5f, FontStyle.Bold), Theme.Text, card2.Fill, 20, 16, 200, 22);
        latBtns = new TextButton[3];
        var latNames = new[] { "Baja", "Normal", "Estable" };
        for (int i = 0; i < 3; i++)
        {
            int k = i;
            latBtns[i] = new TextButton(latNames[i], 120) { Left = 20 + i * 128, Top = 44 };
            latBtns[i].Click += async (_, _) => { latency = LatKeys[k]; ShowSelection(); await Save(); };
        }
        latHint = Theme.Lbl("", Theme.F(9), Theme.Muted, card2.Fill, 20, 86, 380, 36);
        var t2 = Theme.Lbl("Potenciar volumen", Theme.F(10.5f, FontStyle.Bold), Theme.Text, card2.Fill, 20, 132, 250, 22);
        gainBtns = new TextButton[3];
        var gainNames = new[] { "100 %", "150 %", "200 %" };
        for (int i = 0; i < 3; i++)
        {
            int k = i;
            gainBtns[i] = new TextButton(gainNames[i], 120) { Left = 20 + i * 128, Top = 160 };
            gainBtns[i].Click += async (_, _) => { gain = GainVals[k]; ShowSelection(); await Save(); };
        }
        var gainHint = Theme.Lbl("Sube lo que se recibe por encima del 100 % sin que distorsione. Solo afecta a este equipo.", Theme.F(9), Theme.Muted, card2.Fill, 20, 202, 380, 34);
        var t3 = Theme.Lbl("Silenciar el otro equipo", Theme.F(10.5f, FontStyle.Bold), Theme.Text, card2.Fill, 20, 238, 300, 22);
        muteBtns = new TextButton[2];
        var muteNames = new[] { "Sí", "No" };
        for (int i = 0; i < 2; i++)
        {
            bool val = i == 0;
            muteBtns[i] = new TextButton(muteNames[i], 120) { Left = 20 + i * 128, Top = 266 };
            muteBtns[i].Click += async (_, _) => { muteSource = val; ShowSelection(); await Save(); };
        }
        var muteHint = Theme.Lbl("Mientras escuchas su audio aquí, ese equipo no suena por sus altavoces. Recupera su volumen al dejar de escuchar.", Theme.F(9), Theme.Muted, card2.Fill, 20, 306, 380, 40);
        card2.Controls.AddRange(new Control[] { t3, muteBtns[0], muteBtns[1], muteHint });
        var t8 = Theme.Lbl("Sonar en todos los audífonos", Theme.F(10.5f, FontStyle.Bold), Theme.Text, card2.Fill, 20, 356, 300, 22);
        for (int i = 0; i < 2; i++)
        {
            bool val = i == 0;
            phoneBtns[i] = new TextButton(muteNames[i], 120) { Left = 20 + i * 128, Top = 384 };
            phoneBtns[i].Click += async (_, _) => { allPhones = val; ShowSelection(); await Save(); };
            card2.Controls.Add(phoneBtns[i]);
        }
        var found = HeadphoneService.Detected();
        var phoneHint = Theme.Lbl("Con dos o más conectados a esta PC, suenan a la vez. Detectados ahora: " + (found.Count == 0 ? "ninguno." : $"{found.Count} ({string.Join(", ", found)})."), Theme.F(9), Theme.Muted, card2.Fill, 20, 424, 380, 54);
        phoneHint.AutoEllipsis = true;
        card2.Controls.AddRange(new Control[] { t8, phoneHint });
        card2.Controls.AddRange(new Control[] { t1, latBtns[0], latBtns[1], latBtns[2], latHint, t2, gainBtns[0], gainBtns[1], gainBtns[2], gainHint });

        var sec3 = Theme.Lbl("ATAJOS DE TECLADO", Theme.F(8, FontStyle.Bold), Theme.Muted, Theme.Bg, 20, 6, 300, 18);
        var card3 = new RoundPanel { Left = 20, Top = 32, Width = 420 };
        int ry = 14;
        foreach (var h in HotkeyManager.Status)
        {
            var d = Theme.Lbl(h.Desc, Theme.F(9.5f), Theme.Text, card3.Fill, 20, ry + 4, 200, 22);
            var b = new TextButton("", 172) { Left = 228, Top = ry, Height = 28 };
            string id = h.Id; b.Click += (_, _) => BeginCapture(id);
            hkRows[id] = (d, b); card3.Controls.Add(d); card3.Controls.Add(b);
            ry += 36;
        }
        hkHint = Theme.Lbl("", Theme.F(9), Theme.Muted, card3.Fill, 20, ry + 2, 380, 48);
        var reset = new TextButton("Restablecer atajos", 172) { Left = 20, Top = ry + 56, Height = 28 };
        reset.Click += (_, _) => { if (capturingId != null) EndCapture(null); SettingsStore.Set(SettingsStore.Current with { Keys = new() }); HotkeyManager.Current?.Register(); RefreshHotkeyRows(); };
        card3.Controls.Add(hkHint); card3.Controls.Add(reset);
        card3.Height = ry + 56 + 28 + 16;
        RefreshHotkeyRows();

        var sec4 = Theme.Lbl("CONTROL REMOTO", Theme.F(8, FontStyle.Bold), Theme.Muted, Theme.Bg, 20, 6, 300, 18);
        var card4 = new RoundPanel { Left = 20, Top = sec4.Top + 26, Width = 420, Height = 280 };
        var t4 = Theme.Lbl("Aceptar control sin preguntar", Theme.F(10.5f, FontStyle.Bold), Theme.Text, card4.Fill, 20, 16, 300, 22);
        var unNames = new[] { "Sí", "No" };
        for (int i = 0; i < 2; i++)
        {
            bool val = i == 0;
            unBtns[i] = new TextButton(unNames[i], 120) { Left = 20 + i * 128, Top = 44 };
            unBtns[i].Click += async (_, _) => { unattended = val; ShowSelection(); await Save(); };
            card4.Controls.Add(unBtns[i]);
        }
        var unHint = Theme.Lbl("Pensado para una PC sin monitor o sin nadie delante: quien tenga su token puede ver y controlar esta PC sin aviso. Con «No», aparece una petición que hay que aceptar.", Theme.F(9), Theme.Muted, card4.Fill, 20, 86, 380, 52);
        card4.Controls.AddRange(new Control[] { t4, unHint });
        var t5 = Theme.Lbl("Mostrar aviso «está controlando esta PC»", Theme.F(10.5f, FontStyle.Bold), Theme.Text, card4.Fill, 20, 150, 380, 22);
        var bnNames = new[] { "Sí", "No" };
        for (int i = 0; i < 2; i++)
        {
            bool val = i == 0;
            bnBtns[i] = new TextButton(bnNames[i], 120) { Left = 20 + i * 128, Top = 178 };
            bnBtns[i].Click += async (_, _) => { hideBanner = !val; ShowSelection(); await Save(); };
            card4.Controls.Add(bnBtns[i]);
        }
        var bnHint = Theme.Lbl("La barra roja con el botón «Detener» que sale en esta PC mientras alguien la controla. Si la ocultas, quien esté delante no se entera de que la controlan.", Theme.F(9), Theme.Muted, card4.Fill, 20, 220, 380, 52);
        card4.Controls.AddRange(new Control[] { t5, bnHint });

        var sec5 = Theme.Lbl("ESTE EQUIPO", Theme.F(8, FontStyle.Bold), Theme.Muted, Theme.Bg, 20, 6, 300, 18);
        var card5 = new RoundPanel { Left = 20, Top = 32, Width = 420, Height = 232 };
        var pcName = Theme.Lbl(Environment.MachineName, Theme.F(12, FontStyle.Bold), Theme.Text, card5.Fill, 20, 16, 380, 24);
        var pcInfo = Theme.Lbl("Para vincular otro equipo con este, copia su token y pégalo allí. Si tienes varias PCs, vincúlalas una sola vez en cada sentido.", Theme.F(9), Theme.Muted, card5.Fill, 20, 46, 380, 40);
        var copyTok = new TextButton("Copiar token de esta PC", 220) { Left = 20, Top = 100 };
        copyTok.Click += (_, _) =>
        {
            try { Clipboard.SetText(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("AUDIOLAN_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioLan"), "token.txt")).Trim()); copyTok.Text = "Token copiado"; }
            catch { copyTok.Text = "No se pudo copiar"; }
            copyTok.Invalidate();
        };
        var qrBtn = new TextButton("Vincular un celular (QR)…", 220) { Left = 20, Top = 140 };
        qrBtn.Click += (_, _) =>
        {
            try { using var f = new PairForm(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("AUDIOLAN_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioLan"), "token.txt")).Trim(), api.Port); f.ShowDialog(this); } catch { }
        };
        var installBtn = new TextButton(Installer.IsInstalledCopy ? "Instalado en este equipo" : "Instalar en este equipo…", 220) { Left = 20, Top = 180, Enabled = Installer.CanOffer };
        installBtn.Click += (_, _) => Installer.LaunchFromApp();
        card5.Controls.AddRange(new Control[] { pcName, pcInfo, copyTok, qrBtn, installBtn });

        var sec6 = Theme.Lbl("VENTANAS DE ADMINISTRADOR", Theme.F(8, FontStyle.Bold), Theme.Muted, Theme.Bg, 20, card4.Top + card4.Height + 18, 300, 18);
        var card6 = new RoundPanel { Left = 20, Top = sec6.Top + 26, Width = 420, Height = 214 };
        var t6 = Theme.Lbl("Control de ventanas de administrador", Theme.F(10.5f, FontStyle.Bold), Theme.Text, card6.Fill, 20, 16, 380, 22);
        admStatus = Theme.Lbl("", Theme.F(9.5f, FontStyle.Bold), Theme.Muted, card6.Fill, 20, 42, 380, 20);
        var admHint = Theme.Lbl("Permite ver y usar los avisos de permisos de Windows (UAC) y los programas de administrador cuando alguien controla esta PC. Instala un componente con permisos de sistema; Windows pide permiso de administrador una vez. Quien pueda controlar esta PC podrá aceptar esos avisos.", Theme.F(9), Theme.Muted, card6.Fill, 20, 68, 380, 80);
        admBtn = new TextButton("Activar", 190) { Left = 20, Top = 158 };
        admBtn.Click += (_, _) =>
        {
            var st = HelperAdmin.Status();
            admBusy = true; admBtn.Enabled = false; admStatus.ForeColor = Theme.Muted; admStatus.Text = "Esperando el permiso de Windows…";
            if (!HelperAdmin.Request(st == "none" || st == "outdated" ? "--install-helper" : "--remove-helper")) { admBusy = false; admBtn.Enabled = true; admStatus.Text = "Cancelado."; return; }
            admUntil = DateTime.UtcNow.AddSeconds(40);
        };
        card6.Controls.AddRange(new Control[] { t6, admStatus, admHint, admBtn });
        admTimer.Interval = 1000; admTimer.Tick += (_, _) => RefreshAdmin(); admTimer.Start();
        FormClosed += (_, _) => admTimer.Dispose();
        RefreshAdmin();

        var sec7 = Theme.Lbl("Conectar por Bluetooth", Theme.F(9, FontStyle.Bold), Theme.Muted, Theme.Bg, 20, 6, 300, 18);
        var card7 = new RoundPanel { Left = 20, Top = 32, Width = 420, Height = 520 };
        card7.Controls.Add(Theme.Lbl("Sin red compartida: control, audio y escritorio entre dos PCs con Windows.", Theme.F(9.5f, FontStyle.Bold), Theme.Text, card7.Fill, 20, 14, 380, 40));
        var steps = new[]
        {
            "1. Activa el Bluetooth en las dos PCs y ponlas cerca.",
            "2. Empareja las dos PCs en Windows: Agregar dispositivo → Bluetooth, y confirma el código en las dos. AudioLan no empareja por sí solo.",
            "3. Abre AudioLan 1.21 o posterior en las dos PCs.",
            "4. En la ventana principal, en «Conexión por Bluetooth · equipos detectados», espera hasta 20 segundos a que aparezca la otra PC.",
            "5. En la otra PC pulsa «Copiar mi token», pégalo en la tarjeta de esta y pulsa Vincular.",
            "6. Para que se vean las dos entre sí, repite el paso 5 en el otro sentido.",
            "Celular Android: empareja el celular con la PC, abre la app y pulsa «Compartir audio» (acepta el permiso de Bluetooth). Aparece en la lista de Bluetooth de la PC; su token está en «Dirección y token de este celular». Luego pulsa «Escuchar su audio» en su tarjeta."
        };
        int sy = 58;
        foreach (var st in steps)
        {
            int lines = st.Length > 200 ? 5 : st.Length > 110 ? 3 : st.Length > 62 ? 2 : 1;
            card7.Controls.Add(Theme.Lbl(st, Theme.F(9.5f), Theme.Text, card7.Fill, 20, sy, 380, 8 + lines * 18));
            sy += 14 + lines * 18;
        }
        card7.Controls.Add(Theme.Lbl("Si el audio del celular suena doble o adelantado: en el celular, Ajustes → Bluetooth → toca esta PC → desactiva «Audio multimedia» (y «Llamadas»). Así el celular solo manda el sonido por AudioLan y no también como parlante Bluetooth de la PC. Deja activado el resto.", Theme.F(9, FontStyle.Bold), Theme.Text, card7.Fill, 20, sy + 4, 380, 76)); sy += 82;
        card7.Controls.Add(Theme.Lbl("Por Bluetooth el audio llega comprimido, con unos 200 a 450 ms de retraso, y el escritorio va a unos 10 fotogramas por segundo. Si algo falla, mira las líneas que empiezan por «bluetooth:» en el registro.", Theme.F(9), Theme.Muted, card7.Fill, 20, sy + 4, 380, 56));
        var btSet = new TextButton("Abrir ajustes de Bluetooth de Windows", 300) { Left = 20, Top = sy + 70 };
        btSet.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { } };
        var btLog = new TextButton("Abrir la carpeta del registro", 300) { Left = 20, Top = sy + 112 };
        btLog.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + (Environment.GetEnvironmentVariable("AUDIOLAN_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioLan")) + "\"") { UseShellExecute = true }); } catch { } };
        card7.Controls.AddRange(new Control[] { btSet, btLog });
        card7.Height = sy + 112 + 28 + 28;

        // Acceso desde otra red: un túnel cifrado (Cloudflare Tunnel) publica el control por HTTPS; el audio y el escritorio van dentro de un WebSocket sobre ese mismo túnel.
        var sec8 = Theme.Lbl("Entrar desde otra red", Theme.F(9, FontStyle.Bold), Theme.Muted, Theme.Bg, 20, card7.Top + card7.Height + 18, 300, 18);
        var card8 = new RoundPanel { Left = 20, Top = sec8.Top + 26, Width = 420, Height = 300 };
        card8.Controls.Add(Theme.Lbl("Controla una PC que está en otra red, por un túnel cifrado (HTTPS) y sin abrir puertos del router.", Theme.F(9.5f, FontStyle.Bold), Theme.Text, card8.Fill, 20, 14, 380, 40));
        var remoteSteps = new[]
        {
            "1. En la PC que quieres controlar instala Cloudflare Tunnel: en una terminal, «winget install Cloudflare.cloudflared».",
            "2. Para probar sin cuenta, ejecuta en esa PC el comando de abajo. Muestra una dirección https://….trycloudflare.com (cambia cada vez). Para una dirección fija, crea un túnel con nombre en tu cuenta de Cloudflare que apunte a http://localhost:5055.",
            "3. En esta PC, en «Vincular por dirección», pega esa dirección https:// y el token de la otra PC, y pulsa Vincular.",
            "4. Usa volumen, música, escuchar audio y escritorio como siempre. El audio y el escritorio van comprimidos, como por Bluetooth."
        };
        int ny = 58;
        foreach (var st in remoteSteps)
        {
            int lines = st.Length > 200 ? 5 : st.Length > 110 ? 3 : st.Length > 62 ? 2 : 1;
            card8.Controls.Add(Theme.Lbl(st, Theme.F(9.5f), Theme.Text, card8.Fill, 20, ny, 380, 8 + lines * 18));
            ny += 14 + lines * 18;
        }
        card8.Controls.Add(Theme.Lbl("Quien conozca la dirección y el token controla esa PC. No compartas el token; con Cloudflare Access puedes añadir otra capa de protección.", Theme.F(9), Theme.Muted, card8.Fill, 20, ny + 2, 380, 40));
        var cfCopy = new TextButton("Copiar el comando del túnel de prueba", 300) { Left = 20, Top = ny + 48 };
        cfCopy.Click += (_, _) => { try { Clipboard.SetText("cloudflared tunnel --url http://localhost:5055"); cfCopy.Text = "Comando copiado"; } catch { } };
        card8.Controls.Add(cfCopy);
        card8.Height = ny + 48 + 34 + 24;

        // Seis páginas que caben sin desplazamiento; la navegación va arriba.
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        pages = new Panel[6];
        for (int i = 0; i < 6; i++) { pages[i] = i == 5 ? new QuietPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = false } : new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = i == 0 }; host.Controls.Add(pages[i]); }
        pages[0].Controls.AddRange(new Control[] { sec, card });
        pages[4].Controls.AddRange(new Control[] { sec4, card4, sec6, card6 });
        pages[1].Controls.AddRange(new Control[] { sec2, card2 });
        pages[2].Controls.AddRange(new Control[] { sec3, card3 });
        pages[3].Controls.AddRange(new Control[] { sec5, card5 });
        pages[5].Controls.AddRange(new Control[] { sec7, card7, sec8, card8 });
        var nav = new Panel { Dock = DockStyle.Top, Height = 62, BackColor = Theme.Bg };
        var tabNames = new[] { "General", "Audio", "Atajos", "Equipos", "Remoto", "Conexión" };
        tabs = new TextButton[6];
        for (int i = 0; i < 6; i++)
        {
            int k = i;
            tabs[i] = new TextButton(tabNames[i], 74) { Left = 20 + i * 78, Top = 14, Primary = i == 0 };
            tabs[i].Click += (_, _) => ShowPage(k);
            nav.Controls.Add(tabs[i]);
        }
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.Bg };
        var close = new TextButton("Cerrar", 100) { Left = 380, Top = 12 };
        close.Click += (_, _) => Close();
        bottom.Controls.Add(close);
        Controls.Add(host); Controls.Add(nav); Controls.Add(bottom);
        ShowSelection();
        Shown += async (_, _) =>
        {
            var cur = await api.GetSettingsAsync();
            if (cur is not null) { latency = cur.Latency; gain = cur.Gain; muteSource = cur.MuteSource; unattended = cur.Unattended == true; hideBanner = cur.HideBanner == true; allPhones = cur.AllHeadphones != false; ShowSelection(); }
        };
        CancelButton = null;
    }

    Label admStatus = null!; TextButton admBtn = null!; bool admBusy; DateTime admUntil;
    readonly System.Windows.Forms.Timer admTimer = new();

    void RefreshAdmin()
    {
        var st = HelperAdmin.Status();
        if (admBusy && (DateTime.UtcNow > admUntil || st == "active" && admBtn.Text == "Activar" || st == "none" && admBtn.Text != "Activar")) admBusy = false;
        if (admBusy) return;
        admBtn.Enabled = true;
        switch (st)
        {
            case "active": admStatus.Text = "Activo"; admStatus.ForeColor = Theme.Good; admBtn.Text = "Desactivar"; break;
            case "starting": admStatus.Text = "Instalado, iniciando…"; admStatus.ForeColor = Theme.Muted; admBtn.Text = "Desactivar"; break;
            case "outdated": admStatus.Text = "De otra versión: reactívalo para actualizarlo"; admStatus.ForeColor = Theme.Bad; admBtn.Text = "Reactivar"; break;
            default: admStatus.Text = "Desactivado"; admStatus.ForeColor = Theme.Muted; admBtn.Text = "Activar"; break;
        }
        admBtn.Invalidate();
    }

    Panel[] pages = Array.Empty<Panel>();
    TextButton[] tabs = Array.Empty<TextButton>();

    void ShowPage(int i)
    {
        if (capturingId != null) EndCapture(null);
        for (int k = 0; k < pages.Length; k++) { pages[k].Visible = k == i; tabs[k].Primary = k == i; tabs[k].Invalidate(); }
    }

    void RefreshHotkeyRows()
    {
        bool conflict = false;
        foreach (var h in HotkeyManager.Status)
        {
            if (!hkRows.TryGetValue(h.Id, out var row)) continue;
            row.Desc.Text = h.Ok ? h.Desc : h.Desc + " (en uso)";
            row.Desc.ForeColor = h.Ok ? Theme.Text : Theme.Bad;
            if (capturingId != h.Id) { row.Btn.Text = HotkeyCombo.Pretty(h.Keys); row.Btn.Primary = false; row.Btn.Invalidate(); }
            conflict |= !h.Ok;
        }
        hkHint.ForeColor = conflict ? Theme.Bad : Theme.Muted;
        hkHint.Text = conflict
            ? "Algún atajo lo usa ya otro programa de este equipo. Pulsa su botón y elige otra combinación."
            : "Pulsa un atajo y escribe la combinación nueva (con Ctrl o Alt). Esc cancela. Actúan sobre el equipo elegido con «Cambiar de equipo».";
    }

    void BeginCapture(string id)
    {
        if (capturingId != null) EndCapture(null);
        capturingId = id;
        HotkeyManager.Current?.Unregister();            // para que el atajo actual no se dispare mientras se elige otro
        var row = hkRows[id].Btn; row.Text = "Pulsa la combinación…"; row.Primary = true; row.Invalidate();
        hkHint.ForeColor = Theme.Muted; hkHint.Text = "Pulsa Ctrl o Alt junto con otra tecla. Esc cancela.";
        ActiveControl = null; Focus();
    }

    void EndCapture(string? combo)
    {
        var id = capturingId; capturingId = null;
        if (id != null && combo != null)
        {
            var cur = SettingsStore.Current;
            var keys = new Dictionary<string, string>(cur.Keys ?? new());
            keys[id] = combo;
            SettingsStore.Set(cur with { Keys = keys });
        }
        HotkeyManager.Current?.Register();
        RefreshHotkeyRows();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (capturingId is null) return base.ProcessCmdKey(ref msg, keyData);
        var key = keyData & Keys.KeyCode; var mods = keyData & Keys.Modifiers;
        if (key == Keys.Escape && mods == 0) { EndCapture(null); return true; }
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return true;   // espera a la tecla principal
        if ((mods & (Keys.Control | Keys.Alt)) == 0) { hkHint.ForeColor = Theme.Bad; hkHint.Text = "Usa Ctrl o Alt junto con otra tecla para no interferir al escribir."; return true; }
        EndCapture(HotkeyCombo.Format(mods, key));
        return true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (capturingId != null) EndCapture(null);
        base.OnFormClosing(e);
    }

    void ShowSelection()
    {
        for (int i = 0; i < 3; i++)
        {
            latBtns[i].Primary = LatKeys[i] == latency; latBtns[i].Invalidate();
            gainBtns[i].Primary = Math.Abs(GainVals[i] - gain) < 0.01; gainBtns[i].Invalidate();
        }
        unBtns[0].Primary = unattended; unBtns[1].Primary = !unattended; unBtns[0].Invalidate(); unBtns[1].Invalidate();
        bnBtns[0].Primary = !hideBanner; bnBtns[1].Primary = hideBanner; bnBtns[0].Invalidate(); bnBtns[1].Invalidate();
        muteBtns[0].Primary = muteSource; muteBtns[1].Primary = !muteSource; muteBtns[0].Invalidate(); muteBtns[1].Invalidate();
        phoneBtns[0].Primary = allPhones; phoneBtns[1].Primary = !allPhones; phoneBtns[0].Invalidate(); phoneBtns[1].Invalidate();
        latHint.Text = LatHints[Math.Max(0, Array.IndexOf(LatKeys, latency))];
    }

    Task Save() => api.SetSettingsAsync(new AudioSettings(latency, gain, muteSource, null, unattended, null, hideBanner, allPhones));

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }

    async Task Check()
    {
        check.Enabled = false; install.Visible = false; status.ForeColor = Theme.Muted; status.Text = "Buscando…";
        var u = await api.CheckUpdateAsync();
        check.Enabled = true;
        if (u is null) { status.ForeColor = Theme.Bad; status.Text = "El agente local no respondió. Inténtalo otra vez."; return; }
        if (u.Host is not null)
        {
            updateHost = u.Host; status.ForeColor = Theme.Good;
            status.Text = $"Hay una versión nueva: {u.Version} (tienes {u.Current}).\nSe descargará de GitHub.";
            install.Visible = true;
        }
        else if (u.Reachable == 0)
        {
            status.ForeColor = Theme.Muted;
            status.Text = "No se pudo consultar GitHub. Revisa tu conexión a internet.";
        }
        else { status.ForeColor = Theme.Good; status.Text = $"Estás al día ({u.Current})."; }
    }

    async Task Install()
    {
        if (updateHost is null) return;
        check.Enabled = false; install.Enabled = false; status.ForeColor = Theme.Muted; status.Text = "Descargando la actualización…";
        var (ok, msg) = await api.ApplyUpdateAsync(updateHost);
        if (ok) { status.ForeColor = Theme.Good; status.Text = "Instalada. AudioLan se reiniciará en unos segundos…"; return; }
        status.ForeColor = Theme.Bad; status.Text = msg; check.Enabled = true; install.Enabled = true;
    }
}
