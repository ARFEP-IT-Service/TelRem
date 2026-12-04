using Avalonia;
using TelRem.Client.Services;

namespace TelRem.Client;

internal static class Program
{
    /// <summary>Für die App: weitere Startversuche melden sich hierüber.</summary>
    public static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        using var instance = new SingleInstance();
        if (!instance.IsFirst)
        {
            instance.SignalFirst(); // läuft schon: nur das vorhandene Fenster nach vorn holen
            return;
        }

        Instance = instance;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
