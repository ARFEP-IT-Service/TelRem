using Avalonia;
using TelRem.Client.Services;

namespace TelRem.Client;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        using var instance = new SingleInstance();
        if (!instance.IsFirst)
        {
            instance.SignalFirst(); // läuft schon: nur das vorhandene Fenster nach vorn holen
            return;
        }

        App.Instance = instance; // weitere Startversuche melden sich hierüber bei der App
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
