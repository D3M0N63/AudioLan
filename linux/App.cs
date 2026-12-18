using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;

namespace AudioLan;

public class App : Application
{
    MainWindow? main;

    public override void Initialize()
    {
        Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            life.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var api = new ApiClient(UiBridge.Port, UiBridge.Token);
            main = new MainWindow(api);
            UiBridge.ShowRequested += () => Dispatcher.UIThread.Post(() => main?.ShowFront());

            var open = new NativeMenuItem("Abrir AudioLan"); open.Click += (_, _) => main.ShowFront();
            var token = new NativeMenuItem("Copiar mi token");
            token.Click += async (_, _) => { if (main is not null) await (TopLevel.GetTopLevel(main)?.Clipboard?.SetTextAsync(UiBridge.Token) ?? Task.CompletedTask); };
            var auto = new NativeMenuItem("Iniciar con la sesión") { ToggleType = NativeMenuItemToggleType.CheckBox, IsChecked = Autostart.Enabled };
            auto.Click += (_, _) => { Autostart.Set(!Autostart.Enabled); auto.IsChecked = Autostart.Enabled; };
            var quit = new NativeMenuItem("Salir");
            quit.Click += (_, _) => { main.Quitting = true; life.Shutdown(); };
            var menu = new NativeMenu { open, token, auto, new NativeMenuItemSeparator(), quit };
            var icon = new TrayIcon { Icon = new WindowIcon(T.Logo), ToolTipText = $"AudioLan - {Environment.MachineName}", Menu = menu };
            icon.Clicked += (_, _) => main.ShowFront();
            TrayIcon.SetIcons(this, new TrayIcons { icon });

            // Permiso, aviso de control remoto y mensajes de los atajos: siempre desde el hilo de la interfaz.
            UiBridge.AskConsent = async viewer => await Dispatcher.UIThread.InvokeAsync(() => new ConsentWindow(viewer).Ask());
            UiBridge.ShowBanner = (viewer, stop) => Dispatcher.UIThread.Invoke(() => { var b = new BannerWindow(viewer, stop); b.Show(); return (IDisposable?)b; });
            OsdWindow? osd = null;
            UiBridge.Osd = (h, l, bar) => Dispatcher.UIThread.Post(() => { osd ??= new OsdWindow(); osd.Display(h, l, bar); });
            UiBridge.Quit = () => Dispatcher.UIThread.Post(() => { main.Quitting = true; life.Shutdown(); });
            if (HotkeyService.Supported) new HotkeyService(api).Start();

            if (!UiBridge.StartMinimized) main.Show();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
