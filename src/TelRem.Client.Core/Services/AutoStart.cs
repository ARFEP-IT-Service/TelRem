using Microsoft.Win32;

namespace TelRem.Client.Services;

/// <summary>Start mit Windows über den Run-Schlüssel des angemeldeten Benutzers (keine Administratorrechte nötig).</summary>
public static class AutoStart
{
    /// <summary>Mit diesem Argument startet die App ohne Fenster, nur im Infobereich.</summary>
    public const string BackgroundArg = "--background";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TelRem";

    public static bool IsSupported => OperatingSystem.IsWindows() && Environment.ProcessPath is not null;

    private static string Command => $"\"{Environment.ProcessPath}\" {BackgroundArg}";

    /// <summary>true, wenn der Autostart auf genau diese Programmdatei zeigt.</summary>
    public static bool IsEnabled
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
