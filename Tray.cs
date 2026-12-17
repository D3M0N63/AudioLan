using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AudioLan;

public static class Tray
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // Si ya hay otra instancia, le pide que muestre su ventana.
    public static void SignalExisting(int port)
    {
        try { EventWaitHandle.OpenExisting($"AudioLan-show-{port}").Set(); } catch { }
    }

    static bool AutostartEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue("AudioLan") is string;
    }

    static void SetAutostart(bool on)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, true)!;
        if (on) k.SetValue("AudioLan", $"\"{Environment.ProcessPath}\" --minimized");
        else k.DeleteValue("AudioLan", false);
    }

    public static void OpenFirewall()
    {
        const string args = "/c netsh advfirewall firewall add rule name=AudioLan-TCP dir=in action=allow protocol=TCP localport=5055 profile=private,domain" +
                            " & netsh advfirewall firewall add rule name=AudioLan-Audio dir=in action=allow protocol=TCP localport=5058 profile=private,domain" +
                            " & netsh advfirewall firewall add rule name=AudioLan-Desktop dir=in action=allow protocol=TCP localport=5059 profile=private,domain" +
                            " & netsh advfirewall firewall add rule name=AudioLan-UDP dir=in action=allow protocol=UDP localport=5056 profile=private,domain";
        try
        {
            Process.Start(new ProcessStartInfo("powershell", $"-NoProfile -WindowStyle Hidden -Command Start-Process cmd -Verb RunAs -WindowStyle Hidden -ArgumentList '{args}'") { CreateNoWindow = true, UseShellExecute = false });
        }
        catch { }
    }

    static MainForm? mainForm;
    // Ejecuta algo en el hilo de la interfaz y devuelve su resultado.
    public static T Ui<T>(Func<T> f) => mainForm is { } m ? (T)m.Invoke(f)! : throw new InvalidOperationException("sin interfaz");

    public static void RequestExit()
    {
        var f = mainForm;
        if (f is null) return;
        f.BeginInvoke(() => { f.Quitting = true; Application.ExitThread(); });
    }

    public static void Run(int port, string token, Action stop, bool showWindow)
    {
        var t = new Thread(() =>
        {
            Application.EnableVisualStyles();
            var form = new MainForm(new ApiClient(port, token), token);
            mainForm = form;
            _ = form.Handle;                      // crea el handle sin mostrar la ventana
            var menu = new ContextMenuStrip();
            var ni = new NotifyIcon { Icon = AppIcon.Small, Text = $"AudioLan - {Environment.MachineName}", Visible = true, ContextMenuStrip = menu };

            menu.Items.Add("Abrir AudioLan", null, (_, _) => form.ShowFront());
            menu.Items.Add("Copiar token de esta PC", null, (_, _) => Clipboard.SetText(token));
            var auto = new ToolStripMenuItem("Iniciar con Windows") { Checked = AutostartEnabled(), CheckOnClick = true };
            auto.CheckedChanged += (_, _) => SetAutostart(auto.Checked);
            menu.Items.Add(auto);
            menu.Items.Add("Permitir en el firewall (pide admin)", null, (_, _) => OpenFirewall());
            if (Installer.CanOffer) menu.Items.Add("Instalar en este equipo…", null, (_, _) => Installer.LaunchFromApp());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Salir", null, (_, _) => { form.Quitting = true; Application.ExitThread(); });
            ni.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) form.ShowFront(); };

            // Una segunda instancia pide mostrar la ventana de esta.
            using var showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, $"AudioLan-show-{port}");
            var reg = ThreadPool.RegisterWaitForSingleObject(showEvt, (_, _) => form.BeginInvoke(form.ShowFront), null, -1, false);

            if (showWindow) form.ShowFront();
            Application.Run();
            reg.Unregister(null);
            ni.Visible = false;
            ni.Dispose();
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        stop();
    }
}
