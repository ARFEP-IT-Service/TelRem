using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using TelRem.Client.Services;
using TelRem.Client.Sip;
using TelRem.Client.ViewModels;
using TelRem.Client.Views;

namespace TelRem.Client;

public partial class App : Application
{
    private TrayIcon? _tray;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var (engine, engineNote) = CreateEngine();
            var vm = new MainViewModel(engine, new SettingsStore(), new HistoryStore(), new ContactsStore(), new ControllerClient());
            if (engineNote is not null) vm.Status = engineNote;
            vm.ApplyTheme = theme => RequestedThemeVariant = theme switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };

            var icon = new WindowIcon(AssetLoader.Open(new Uri("avares://TelRem.Client/Assets/telrem.ico")));
            var window = new MainWindow { DataContext = vm, Icon = icon };
            // Autostart mit Windows: ohne Fenster starten, nur im Infobereich
            var background = desktop.Args?.Contains(AutoStart.BackgroundArg) == true;
            if (!background) desktop.MainWindow = window;
            Program.Instance?.Listen(() => Dispatcher.UIThread.Post(() => ShowWindow(window)));

            // Schließen versteckt das Fenster nur – beendet wird über das Tray-Menü
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => engine.Dispose();
            _tray = CreateTray(icon, window, desktop, vm);
            TrayIcon.SetIcons(this, [_tray]);

            // Selbst-Update: Das Setup läuft bereits, die App macht ihm Platz
            vm.IsWindowVisible = () => window.IsVisible;
            vm.ExitRequested += () =>
            {
                window.AllowClose = true;
                desktop.Shutdown();
            };

            vm.Initialize();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void ShowWindow(MainWindow window) => window.ShowAndActivate();

    private static TrayIcon CreateTray(WindowIcon icon, MainWindow window, IClassicDesktopStyleApplicationLifetime desktop, MainViewModel vm)
    {
        var dnd = new NativeMenuItem("Nicht stören") { ToggleType = NativeMenuItemToggleType.CheckBox, IsChecked = vm.DoNotDisturb };
        dnd.Click += (_, _) => vm.DoNotDisturb = !vm.DoNotDisturb;

        var open = new NativeMenuItem("Öffnen");
        open.Click += (_, _) => ShowWindow(window);
        var exit = new NativeMenuItem("Beenden");
        exit.Click += (_, _) =>
        {
            window.AllowClose = true;
            desktop.Shutdown();
        };

        var tray = new TrayIcon
        {
            Icon = icon,
            ToolTipText = "TelRem",
            Menu = new NativeMenu { Items = { open, dnd, new NativeMenuItemSeparator(), exit } },
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.DoNotDisturb)) dnd.IsChecked = vm.DoNotDisturb;
            if (e.PropertyName == nameof(MainViewModel.TrayToolTip)) tray.ToolTipText = vm.TrayToolTip;
        };
        tray.Clicked += (_, _) => ShowWindow(window);
        return tray;
    }

    /// <summary>PJSIP verwenden, falls einkompiliert und ladbar; sonst Simulation. TELREM_SIMULATE=1 erzwingt die Simulation.</summary>
    private static (ISipEngine Engine, string? Note) CreateEngine()
    {
        if (Environment.GetEnvironmentVariable("TELREM_SIMULATE") == "1")
            return (new SimulatedSipEngine(), "Simulationsmodus (TELREM_SIMULATE=1)");
#if HAS_PJSUA2
        try
        {
            return (new PjsipEngine(), null);
        }
        catch (Exception ex)
        {
            return (new SimulatedSipEngine(), $"PJSIP nicht verfügbar ({ex.GetBaseException().Message}) – Simulationsmodus");
        }
#else
        return (new SimulatedSipEngine(), "Ohne PJSIP gebaut – Simulationsmodus (build/pjsip/build-pjsip.ps1 ausführen)");
#endif
    }
}
