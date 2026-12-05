namespace TelRem.Client.Services;

/// <summary>
/// Was sich je nach Plattform unterscheidet und der gemeinsame Kern nicht selbst kann. Der Start der jeweiligen
/// Plattform setzt die Haken, bevor die App läuft; unter Windows bleiben sie leer.
/// </summary>
public static class PlatformHooks
{
    /// <summary>Handy: eine einzige Ansicht, kein Infobereich, Audiogeräte und Updates regelt das System.</summary>
    public static bool IsMobile { get; } = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    /// <summary>Verschlüsselt ein Passwort mit dem Schlüsselspeicher der Plattform (unter Windows übernimmt das DPAPI).</summary>
    public static Func<string, string>? Protect { get; set; }
    public static Func<string, string>? Unprotect { get; set; }

    /// <summary>Öffnet eine Adresse im Browser.</summary>
    public static Action<string>? OpenUrl { get; set; }

    /// <summary>Schaltet im Gespräch zwischen Hörer und Lautsprecher um.</summary>
    public static Action<bool>? SetSpeaker { get; set; }

    /// <summary>Die Plattform klingelt selbst (Klingelton des Handys) – die Engine spielt dann keinen eigenen Klingelton.</summary>
    public static bool RingsItself { get; set; }
}
