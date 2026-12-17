using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AudioLan;

// Instalación por usuario (sin administrador): copia el .exe a %LOCALAPPDATA%\Programs\AudioLan, crea accesos directos,
// arranque con Windows y la entrada de «Aplicaciones instaladas». El mismo .exe sirve de instalador y desinstalador.
//   AudioLan.exe --install [--replace <pid>]       ventana de instalación
//   AudioLan.exe --install --silent [--no-autostart --no-shortcuts --no-start --firewall --desktop]
//   AudioLan.exe --uninstall [--silent --delete-data --firewall]
// Un .exe cuyo nombre empiece por «Instalar» o «AudioLan-Setup» ofrece instalarse al abrirlo.
public static class Installer
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AudioLan";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string InstallDir => Environment.GetEnvironmentVariable("AUDIOLAN_INSTALLDIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "AudioLan");
    public static string InstalledExe => Path.Combine(InstallDir, "AudioLan.exe");
    static string Self => Environment.ProcessPath ?? "";
    static string StartMenuLnk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "AudioLan.lnk");
    static string DesktopLnk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AudioLan.lnk");

    static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    public static bool IsInstalledCopy => Same(Self, InstalledExe);
    public static bool CanOffer => !IsInstalledCopy && AppInfo.ExePath is not null;

    record Options(bool Autostart, bool StartMenu, bool Desktop, bool Firewall, bool Start, bool DeleteData);

    public static void LaunchFromApp()
    {
        try { Process.Start(new ProcessStartInfo(Self, $"--install --replace {Environment.ProcessId}") { UseShellExecute = false }); } catch { }
    }

    // Devuelve true si se atendió un modo de instalación (y el programa debe terminar).
    public static bool Handle(string[] args)
    {
        bool Has(string a) => args.Contains(a, StringComparer.OrdinalIgnoreCase);
        var name = Path.GetFileNameWithoutExtension(Self);
        bool offer = name.StartsWith("Instalar", StringComparison.OrdinalIgnoreCase) || name.StartsWith("AudioLan-Setup", StringComparison.OrdinalIgnoreCase);
        int replace = 0; var ri = Array.FindIndex(args, a => a.Equals("--replace", StringComparison.OrdinalIgnoreCase));
        if (ri >= 0 && ri + 1 < args.Length) int.TryParse(args[ri + 1], out replace);

        if (Has("--uninstall")) { Uninstall(Has("--silent"), Has("--delete-data"), Has("--firewall")); return true; }
        if (Has("--install") || (offer && !IsInstalledCopy))
        {
            if (Has("--silent"))
            {
                var o = new Options(!Has("--no-autostart"), !Has("--no-shortcuts"), Has("--desktop"), Has("--firewall"), !Has("--no-start"), false);
                try { Install(o, replace); Console.Error.WriteLine("instalado"); } catch (Exception e) { Diag.Log("instalación: " + e); }
            }
            else RunUi(() => new Wizard(replace));
            return true;
        }
        return false;
    }

    static void RunUi(Func<Form> make)
    {
        var t = new Thread(() => { Application.EnableVisualStyles(); Application.Run(make()); });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
    }

    // ---------------- instalar ----------------
    static void StopInstalled(int alsoPid)
    {
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                bool target = Same(p.MainModule?.FileName, InstalledExe) || (alsoPid != 0 && p.Id == alsoPid && Same(p.MainModule?.FileName, Self));
                if (target) { p.Kill(); p.WaitForExit(5000); }
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    static void Shortcut(string lnk, string target)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell no disponible");
        dynamic sh = Activator.CreateInstance(t)!;
        dynamic l = sh.CreateShortcut(lnk);
        l.TargetPath = target; l.WorkingDirectory = Path.GetDirectoryName(target); l.Description = "AudioLan"; l.IconLocation = target + ",0";
        l.Save();
    }

    public static readonly string[] Steps = { "Cerrar la versión anterior", "Copiar los archivos", "Crear accesos directos", "Registrar en Windows", "Configurar el arranque", "Abrir el firewall" };

    static void Install(Options o, int replacePid, Action<int>? step = null)
    {
        step?.Invoke(0);
        StopInstalled(replacePid);
        step?.Invoke(1);
        Directory.CreateDirectory(InstallDir);
        if (!Same(Self, InstalledExe))
        {
            for (int i = 0; ; i++)
            {
                try { File.Copy(Self, InstalledExe, true); break; }
                catch (IOException) when (i < 10) { Thread.Sleep(300); }
            }
        }
        try { File.Delete(InstalledExe + ".old"); File.Delete(InstalledExe + ".new"); } catch { }

        step?.Invoke(2);
        if (o.StartMenu) Shortcut(StartMenuLnk, InstalledExe); else TryDelete(StartMenuLnk);
        if (o.Desktop) Shortcut(DesktopLnk, InstalledExe);

        step?.Invoke(3);
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "AudioLan");
            k.SetValue("DisplayVersion", AppInfo.Version.ToString(3));
            k.SetValue("Publisher", "AudioLan");
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("DisplayIcon", InstalledExe);
            k.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
        }
        step?.Invoke(4);
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)!)
        {
            if (o.Autostart) k.SetValue("AudioLan", $"\"{InstalledExe}\" --minimized");
            else if (k.GetValue("AudioLan") is string cur && Same(cur.Trim('"').Split('"')[0], InstalledExe)) k.DeleteValue("AudioLan", false);   // sin la casilla, no queda arranque hacia la copia instalada
        }
        step?.Invoke(5);
        if (o.Firewall) Tray.OpenFirewall();
        step?.Invoke(6);
        if (o.Start) Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = false, WorkingDirectory = InstallDir });
    }

    static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

    // ---------------- desinstalar ----------------
    static void Uninstall(bool silent, bool deleteData, bool firewall)
    {
        // El .exe en uso no puede borrarse a sí mismo: desde la carpeta instalada se relanza una copia temporal.
        if (Directory.Exists(InstallDir) && Self.StartsWith(Path.GetFullPath(InstallDir), StringComparison.OrdinalIgnoreCase))
        {
            var tmp = Path.Combine(Path.GetTempPath(), $"AudioLan-desinstalar-{Guid.NewGuid():N}.exe");
            File.Copy(Self, tmp, true);
            var a = "--uninstall" + (silent ? " --silent" : "") + (deleteData ? " --delete-data" : "") + (firewall ? " --firewall" : "");
            Process.Start(new ProcessStartInfo(tmp, a) { UseShellExecute = false });
            return;
        }
        if (silent) { DoUninstall(deleteData, firewall); return; }
        RunUi(() => new InstallForm(true, 0));
    }

    static void DoUninstall(bool deleteData, bool firewall)
    {
        StopInstalled(0);
        TryDelete(StartMenuLnk); TryDelete(DesktopLnk);
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (k?.GetValue("AudioLan") is string s && s.Contains(InstallDir, StringComparison.OrdinalIgnoreCase)) k.DeleteValue("AudioLan", false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        for (int i = 0; i < 10 && Directory.Exists(InstallDir); i++)
        {
            try { Directory.Delete(InstallDir, true); } catch { Thread.Sleep(300); }
        }
        if (deleteData)
        {
            var data = Environment.GetEnvironmentVariable("AUDIOLAN_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioLan");
            try { Directory.Delete(data, true); } catch { }
        }
        if (firewall)
        {
            const string a = "/c netsh advfirewall firewall delete rule name=AudioLan-TCP & netsh advfirewall firewall delete rule name=AudioLan-Audio & netsh advfirewall firewall delete rule name=AudioLan-Desktop & netsh advfirewall firewall delete rule name=AudioLan-UDP";
            try { Process.Start(new ProcessStartInfo("powershell", $"-NoProfile -WindowStyle Hidden -Command Start-Process cmd -Verb RunAs -WindowStyle Hidden -ArgumentList '{a}'") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
        }
        // La copia temporal se borra a sí misma al terminar.
        try { Process.Start(new ProcessStartInfo("cmd", $"/c ping -n 3 127.0.0.1 >nul & del /f /q \"{Self}\"") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
    }

    // ---------------- asistente de instalación ----------------
    sealed class Wizard : Form
    {
        readonly int replace;
        readonly RoundPanel[] pg = new RoundPanel[4];
        readonly TextButton back, next, cancel;
        readonly CheckBox cAuto = new(), cMenu = new(), cDesk = new(), cFw = new(), cOpen = new();
        readonly Label[] stepLbl = new Label[Steps.Length];
        readonly Label doneMsg, errMsg;
        int page; float progress; bool installing, finished; string? old;
        readonly Panel bar;

        static string Shown(string d) { var l = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); return d.StartsWith(l, StringComparison.OrdinalIgnoreCase) ? "%LOCALAPPDATA%" + d[l.Length..] : d; }

        static CheckBox Box(CheckBox b, string text, bool on, int top, Color back)
        {
            b.Text = text; b.Checked = on; b.Left = 20; b.Top = top; b.Width = 400; b.Height = 26;
            b.ForeColor = Theme.Text; b.BackColor = back; b.FlatStyle = FlatStyle.Flat; b.Font = Theme.F(9.5f);
            return b;
        }

        public Wizard(int replace)
        {
            this.replace = replace;
            if (File.Exists(InstalledExe) && !Same(Self, InstalledExe))
            { try { old = FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion; if (old is not null && Version.TryParse(old, out var ov)) old = ov.ToString(3); } catch { old = "anterior"; } }
            string ver = AppInfo.Version.ToString(3);
            Icon = AppIcon.Window; Text = old is null ? "Instalar AudioLan" : "Actualizar AudioLan";
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(9.5f); ClientSize = new Size(480, 430);
            for (int i = 0; i < 4; i++) { pg[i] = new RoundPanel { Left = 16, Top = 16, Width = 448, Height = 340, Visible = i == 0 }; Controls.Add(pg[i]); }

            // 1 · Bienvenida
            var p = pg[0];
            p.Controls.Add(new PictureBox { Image = AppIcon.Logo(60), Left = 20, Top = 20, Width = 60, Height = 60, BackColor = p.Fill });
            p.Controls.Add(Theme.Lbl(old is null ? "Asistente de instalación" : "Asistente de actualización", Theme.F(14, FontStyle.Bold), Theme.Text, p.Fill, 96, 24, 340, 28));
            p.Controls.Add(Theme.Lbl($"AudioLan {ver}", Theme.F(10), Theme.Muted, p.Fill, 98, 54, 300, 20));
            p.Controls.Add(Theme.Lbl("Controla el volumen, la música y el escritorio de todas tus PCs desde una sola ventana, y escucha en una el audio de otra.", Theme.F(10), Theme.Text, p.Fill, 20, 100, 408, 50));
            string notes = old is null
                ? "•  Se instala solo para tu usuario.\n•  No necesita permisos de administrador.\n•  Después se abre en la bandeja, junto al reloj."
                : $"•  Ya hay una versión {old} instalada.\n•  Se reemplaza por la {ver}.\n•  Tus equipos vinculados y ajustes se conservan.";
            p.Controls.Add(Theme.Lbl(notes.Replace("\\n", "\n"), Theme.F(9.5f), Theme.Muted, p.Fill, 20, 168, 408, 80));
            p.Controls.Add(Theme.Lbl("Pulsa Siguiente para continuar.", Theme.F(9.5f), Theme.Muted, p.Fill, 20, 296, 400, 20));

            // 2 · Opciones
            p = pg[1];
            p.Controls.Add(Theme.Lbl("Opciones", Theme.F(14, FontStyle.Bold), Theme.Text, p.Fill, 20, 20, 400, 28));
            p.Controls.Add(Theme.Lbl("Elige qué se configura. Puedes cambiarlo después desde Ajustes o la bandeja.", Theme.F(9.5f), Theme.Muted, p.Fill, 20, 54, 408, 36));
            p.Controls.Add(Box(cAuto, "Iniciar con Windows", true, 104, p.Fill));
            p.Controls.Add(Box(cMenu, "Acceso directo en el menú Inicio", true, 138, p.Fill));
            p.Controls.Add(Box(cDesk, "Acceso directo en el escritorio", false, 172, p.Fill));
            p.Controls.Add(Box(cFw, "Permitir en el firewall (pide permiso de administrador)", true, 206, p.Fill));
            p.Controls.Add(Theme.Lbl("Se instala en:", Theme.F(9), Theme.Muted, p.Fill, 20, 258, 400, 18));
            p.Controls.Add(Theme.Lbl(Shown(InstallDir), Theme.F(9.5f), Theme.Text, p.Fill, 20, 278, 408, 36));

            // 3 · Instalando
            p = pg[2];
            p.Controls.Add(Theme.Lbl("Instalando…", Theme.F(14, FontStyle.Bold), Theme.Text, p.Fill, 20, 20, 400, 28));
            for (int i = 0; i < Steps.Length; i++) { stepLbl[i] = Theme.Lbl("○   " + Steps[i], Theme.F(10), Theme.Muted, p.Fill, 20, 72 + i * 30, 400, 24); p.Controls.Add(stepLbl[i]); }
            bar = new Panel { Left = 20, Top = 268, Width = 408, Height = 10, BackColor = p.Fill };
            bar.Paint += (_, e) =>
            {
                var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = Theme.Round(new RectangleF(0, 0, bar.Width - 1, bar.Height - 1), 5)) using (var b = new SolidBrush(Theme.FieldBg)) g.FillPath(b, path);
                int w = (int)((bar.Width - 1) * progress);
                if (w > 10) using (var path = Theme.Round(new RectangleF(0, 0, w, bar.Height - 1), 5)) using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
            };
            p.Controls.Add(bar);
            errMsg = Theme.Lbl("", Theme.F(9.5f), Theme.Bad, p.Fill, 20, 288, 408, 40); p.Controls.Add(errMsg);

            // 4 · Final
            p = pg[3];
            p.Controls.Add(new PictureBox { Image = AppIcon.Logo(60), Left = 20, Top = 20, Width = 60, Height = 60, BackColor = p.Fill });
            p.Controls.Add(Theme.Lbl(old is null ? "Instalación completada" : "Actualización completada", Theme.F(14, FontStyle.Bold), Theme.Text, p.Fill, 96, 32, 340, 28));
            doneMsg = Theme.Lbl("", Theme.F(10), Theme.Muted, p.Fill, 20, 112, 408, 90); p.Controls.Add(doneMsg);
            p.Controls.Add(Box(cOpen, "Abrir AudioLan ahora", true, 232, p.Fill));

            cancel = new TextButton("Cancelar", 110) { Left = 16, Top = 372 };
            back = new TextButton("Atrás", 100) { Left = 238, Top = 372, Enabled = false };
            next = new TextButton("Siguiente", 116, true) { Left = 348, Top = 372 };
            cancel.Click += (_, _) => Close(); back.Click += (_, _) => Go(page - 1); next.Click += (_, _) => Next();
            Controls.AddRange(new Control[] { cancel, back, next });
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }
        protected override void OnFormClosing(FormClosingEventArgs e) { if (installing) e.Cancel = true; base.OnFormClosing(e); }

        void Go(int i)
        {
            page = i;
            for (int k = 0; k < pg.Length; k++) pg[k].Visible = k == i;
            back.Enabled = i == 1; back.Visible = i < 2;
            next.Text = i == 1 ? (old is null ? "Instalar" : "Actualizar") : i == 3 ? "Finalizar" : "Siguiente"; next.Invalidate();
            cancel.Visible = i < 2;
        }

        void Next()
        {
            if (page == 0) Go(1);
            else if (page == 1) StartInstall();
            else if (page == 3)
            {
                if (cOpen.Checked) { try { Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = false, WorkingDirectory = InstallDir }); } catch { } }
                Close();
            }
            else if (page == 2 && finished == false && errMsg.Text.Length > 0) Close();
        }

        void StartInstall()
        {
            Go(2); installing = true; next.Enabled = false; next.Visible = false; back.Visible = false; cancel.Visible = false;
            var o = new Options(cAuto.Checked, cMenu.Checked, cDesk.Checked, cFw.Checked, false, false);
            Task.Run(() =>
            {
                try
                {
                    Install(o, replace, i => BeginInvoke(() =>
                    {
                        for (int k = 0; k < stepLbl.Length; k++)
                        {
                            bool done = k < i, cur = k == i;
                            stepLbl[k].Text = (done ? "✓   " : cur ? "›   " : "○   ") + Steps[k];
                            stepLbl[k].ForeColor = done ? Theme.Good : cur ? Theme.Text : Theme.Muted;
                        }
                        progress = Math.Min(1f, i / (float)Steps.Length); bar.Invalidate();
                    }));
                    Thread.Sleep(450);
                    BeginInvoke(() =>
                    {
                        installing = false; finished = true;
                        doneMsg.Text = $"AudioLan {AppInfo.Version.ToString(3)} está instalado.\n\nSe abre en la bandeja, junto al reloj. Desde ahí puedes abrir la ventana, copiar tu token para vincular otras PCs o salir.".Replace("\\n", "\n");
                        Go(3); next.Visible = true; next.Enabled = true; next.Text = "Finalizar"; next.Invalidate();
                    });
                }
                catch (Exception e)
                {
                    BeginInvoke(() =>
                    {
                        installing = false; errMsg.Text = "No se pudo completar: " + e.Message;
                        next.Visible = true; next.Enabled = true; next.Text = "Cerrar"; next.Invalidate();
                    });
                }
            });
        }
    }

    // ---------------- ventana (desinstalar) ----------------
    class InstallForm : Form
    {
        readonly bool uninstall; readonly int replace; bool done;
        readonly CheckBox c1 = new(), c2 = new(), c3 = new(), c4 = new();
        readonly TextButton go, cancel; readonly Label msg;

        static CheckBox Box(CheckBox b, string text, bool on, int top, Color back)
        {
            b.Text = text; b.Checked = on; b.Left = 20; b.Top = top; b.Width = 390; b.Height = 26;
            b.ForeColor = Theme.Text; b.BackColor = back; b.FlatStyle = FlatStyle.Flat; b.Font = Theme.F(9.5f);
            return b;
        }

        public InstallForm(bool uninstall, int replace)
        {
            this.uninstall = uninstall; this.replace = replace;
            string? old = null;
            if (!uninstall && File.Exists(InstalledExe) && !Same(Self, InstalledExe))
            { try { old = FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion; if (old is not null && Version.TryParse(old, out var ov)) old = ov.ToString(3); } catch { old = "anterior"; } }
            string title = uninstall ? "Desinstalar AudioLan" : old is null ? "Instalar AudioLan" : "Actualizar AudioLan";
            Icon = AppIcon.Window; Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(9.5f);
            var card = new RoundPanel { Left = 16, Top = 16, Width = 448 };
            var head = Theme.Lbl(title, Theme.F(14, FontStyle.Bold), Theme.Text, card.Fill, 20, 16, 400, 28);
            var shown = InstallDir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase)
                ? "%LOCALAPPDATA%" + InstallDir[Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData).Length..] : InstallDir;
            string sub = uninstall ? "Se quitará el programa, el acceso directo y el arranque con Windows. Tus datos se conservan salvo que marques borrarlos."
                : old is null ? $"Se instala solo para tu usuario en {shown}. No hace falta ser administrador."
                : $"Hay una versión {old} instalada. Se reemplaza por la {AppInfo.Version.ToString(3)} y se conservan tus equipos vinculados y ajustes.";
            var s = Theme.Lbl(sub, Theme.F(9), Theme.Muted, card.Fill, 20, 48, 410, 36);
            card.Controls.AddRange(new Control[] { head, s });
            int y = 94;
            if (uninstall)
            {
                card.Controls.Add(Box(c1, "Borrar también mis datos (token, equipos vinculados y ajustes)", false, y, card.Fill)); y += 30;
                card.Controls.Add(Box(c2, "Quitar las reglas del firewall (pide permiso de administrador)", false, y, card.Fill)); y += 30;
            }
            else
            {
                card.Controls.Add(Box(c1, "Iniciar con Windows", true, y, card.Fill)); y += 30;
                card.Controls.Add(Box(c2, "Acceso directo en el menú Inicio", true, y, card.Fill)); y += 30;
                card.Controls.Add(Box(c3, "Acceso directo en el escritorio", false, y, card.Fill)); y += 30;
                card.Controls.Add(Box(c4, "Permitir en el firewall (pide permiso de administrador)", true, y, card.Fill)); y += 30;
            }
            msg = Theme.Lbl("", Theme.F(9), Theme.Muted, card.Fill, 20, y + 4, 410, 34);
            go = new TextButton(uninstall ? "Desinstalar" : old is null ? "Instalar" : "Actualizar", 200, true) { Left = 20, Top = y + 44 };
            cancel = new TextButton("Cancelar", 200) { Left = 228, Top = y + 44 };
            go.Click += (_, _) => Go(); cancel.Click += (_, _) => Close();
            card.Controls.AddRange(new Control[] { msg, go, cancel });
            card.Height = y + 44 + 44 + 16;
            Controls.Add(card);
            ClientSize = new Size(480, card.Height + 32);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }

        void Go()
        {
            if (done) { Close(); return; }
            go.Enabled = cancel.Enabled = false; msg.ForeColor = Theme.Muted; msg.Text = uninstall ? "Desinstalando…" : "Instalando…";
            bool a = c1.Checked, b = c2.Checked, c = c3.Checked, d = c4.Checked;
            Task.Run(() =>
            {
                try
                {
                    if (uninstall) DoUninstall(a, b);
                    else Install(new Options(a, b, c, d, true, false), replace);
                    BeginInvoke(() =>
                    {
                        done = true; msg.ForeColor = Theme.Good;
                        msg.Text = uninstall ? "AudioLan se desinstaló." : "Listo. AudioLan está instalado y se abrió en la bandeja.";
                        go.Text = "Cerrar"; go.Enabled = true; go.Invalidate(); cancel.Visible = false;
                        var t = new System.Windows.Forms.Timer { Interval = 4000 }; t.Tick += (_, _) => { t.Dispose(); if (!IsDisposed) Close(); }; t.Start();
                    });
                }
                catch (Exception e)
                {
                    BeginInvoke(() => { msg.ForeColor = Theme.Bad; msg.Text = "No se pudo completar: " + e.Message; cancel.Text = "Cerrar"; cancel.Enabled = true; cancel.Invalidate(); });
                }
            });
        }
    }
}
