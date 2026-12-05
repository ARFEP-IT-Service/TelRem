using System.ComponentModel;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.Net.Wifi;
using Android.OS;
using Avalonia.Threading;
using TelRem.Client;
using TelRem.Client.ViewModels;

namespace TelRem.Mobile;

/// <summary>
/// Hält TelRem für eingehende Anrufe am Leben (Vordergrunddienst mit dauerhafter Benachrichtigung), meldet
/// klingelnde Anrufe mit Klingelton und Benachrichtigung und stellt das Gerät während eines Gesprächs auf
/// Telefonie um. Die Telefonie selbst macht weiterhin der gemeinsame Kern.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypePhoneCall | ForegroundService.TypeMicrophone)]
public class CallService : Service
{
    private const string StatusChannel = "status", CallChannel = "calls";
    private const int StatusId = 1, CallId = 2;
    /// <summary>Annehmen läuft über das Fenster der App: Android lässt einen Dienst im Hintergrund kein Fenster öffnen.</summary>
    public const string ActionAnswer = "de.arfep.telrem.ANSWER";
    private const string ActionReject = "de.arfep.telrem.REJECT",
                         ActionHangup = "de.arfep.telrem.HANGUP", ActionQuit = "de.arfep.telrem.QUIT";

    private MainViewModel? _vm;
    private PowerManager.WakeLock? _wakeLock, _proximityLock;
    private WifiManager.WifiLock? _wifiLock;
    private Ringtone? _ringtone;
    private bool _ringing, _inCall;

    public static void Start(Context context)
    {
        var intent = new Intent(context, typeof(CallService));
        context.StartForegroundService(intent);
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        CreateChannels();

        // Prozessor und WLAN wach halten, sonst kommen SIP-Pakete im Ruhezustand nicht an
        var power = (PowerManager)GetSystemService(PowerService)!;
        _wakeLock = power.NewWakeLock(WakeLockFlags.Partial, "TelRem:sip");
        _wakeLock?.Acquire();
        if (power.IsWakeLockLevelSupported((int)WakeLockFlags.ProximityScreenOff))
            _proximityLock = power.NewWakeLock(WakeLockFlags.ProximityScreenOff, "TelRem:proximity");
        var wifi = (WifiManager?)ApplicationContext?.GetSystemService(WifiService);
        _wifiLock = wifi?.CreateWifiLock(OperatingSystem.IsAndroidVersionAtLeast(29) ? global::Android.Net.WifiMode.FullLowLatency : global::Android.Net.WifiMode.FullHighPerf, "TelRem:sip");
        _wifiLock?.Acquire();

    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        GoForeground();
        if (_vm is null)
        {
            // Die App entsteht mit dem ersten Öffnen der Oberfläche. Hat Android nur den Dienst neu gestartet,
            // gibt es noch keine Telefonie – dann endet er wieder, statt eine Bereitschaft vorzutäuschen.
            _vm = App.ViewModel;
            if (_vm is null)
            {
                StopForeground(StopForegroundFlags.Remove);
                StopSelf();
                return StartCommandResult.NotSticky;
            }
            _vm.PropertyChanged += OnViewModelChanged;
        }
        switch (intent?.Action)
        {
            case ActionReject: Dispatcher.UIThread.Post(() => _vm?.RejectRingingCommand.Execute(null)); break;
            case ActionHangup: Dispatcher.UIThread.Post(() => _vm?.HangupCommand.Execute(null)); break;
            case ActionQuit: Quit(); break;
        }
        Dispatcher.UIThread.Post(Update);
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        StopRinging();
        if (_inCall) CallAudio.Leave(this);
        if (_proximityLock is { IsHeld: true }) _proximityLock.Release();
        if (_wifiLock is { IsHeld: true }) _wifiLock.Release();
        if (_wakeLock is { IsHeld: true }) _wakeLock.Release();
        base.OnDestroy();
    }

    // ------------------------------------------------------------------ Zustand des Kerns verfolgen

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.HasIncoming) or nameof(MainViewModel.HasRinging) or nameof(MainViewModel.InCall)
            or nameof(MainViewModel.ShowCallControls) or nameof(MainViewModel.IsSpeakerOn) or nameof(MainViewModel.CallState))
            Dispatcher.UIThread.Post(Update);
    }

    private void Update()
    {
        if (_vm is null) return;

        // Klingeln: nur der erste Anruf – wer während eines Gesprächs anklopft, wird im Hörer gemeldet
        var ringing = _vm.HasIncoming;
        if (ringing != _ringing)
        {
            _ringing = ringing;
            if (ringing) StartRinging(_vm);
            else StopRinging();
        }

        // Gespräch (auch der Aufbau eines ausgehenden): Hörer, Gesprächslautstärke, Bildschirm aus am Ohr
        var inCall = _vm.ShowCallControls;
        if (inCall != _inCall)
        {
            _inCall = inCall;
            if (inCall) CallAudio.Enter(this);
            else CallAudio.Leave(this);
            Notifications.Notify(StatusId, StatusNotification());
        }

        var atEar = inCall && !_vm.IsSpeakerOn;
        if (atEar && _proximityLock is { IsHeld: false }) _proximityLock.Acquire();
        else if (!atEar && _proximityLock is { IsHeld: true }) _proximityLock.Release();
    }

    private void StartRinging(MainViewModel vm)
    {
        Notifications.Notify(CallId, IncomingNotification(vm));

        var audio = (AudioManager)GetSystemService(AudioService)!;
        if (audio.RingerMode == RingerMode.Normal)
        {
            _ringtone = RingtoneManager.GetRingtone(this, RingtoneManager.GetDefaultUri(RingtoneType.Ringtone));
            if (_ringtone is not null)
            {
                _ringtone.AudioAttributes = new AudioAttributes.Builder()
                    .SetUsage(AudioUsageKind.NotificationRingtone)!.SetContentType(AudioContentType.Sonification)!.Build();
                if (OperatingSystem.IsAndroidVersionAtLeast(28)) _ringtone.Looping = true;
                _ringtone.Play();
            }
        }
        if (audio.RingerMode != RingerMode.Silent) Vibrate(true);
    }

    private void StopRinging()
    {
        _ringtone?.Stop();
        _ringtone = null;
        Vibrate(false);
        Notifications.Cancel(CallId);
    }

    private void Vibrate(bool on)
    {
        var vibrator = OperatingSystem.IsAndroidVersionAtLeast(31)
            ? ((VibratorManager?)GetSystemService(VibratorManagerService))?.DefaultVibrator
#pragma warning disable CA1422 // vor Android 12 der übliche Weg
            : (Vibrator?)GetSystemService(VibratorService);
#pragma warning restore CA1422
        if (vibrator is null) return;
        if (on) vibrator.Vibrate(VibrationEffect.CreateWaveform([0, 800, 1200], 0));
        else vibrator.Cancel();
    }

    // ------------------------------------------------------------------ Benachrichtigungen

    private NotificationManager Notifications => (NotificationManager)GetSystemService(NotificationService)!;

    private void CreateChannels()
    {
        var status = new NotificationChannel(StatusChannel, "Bereitschaft", NotificationImportance.Low)
        {
            Description = "Zeigt, dass TelRem läuft und Anrufe annehmen kann",
        };
        status.SetShowBadge(false);
        var calls = new NotificationChannel(CallChannel, "Eingehende Anrufe", NotificationImportance.High)
        {
            Description = "Meldet klingelnde Anrufe",
            LockscreenVisibility = NotificationVisibility.Public,
        };
        calls.SetSound(null, null); // den Klingelton spielt der Dienst selbst, in Schleife
        Notifications.CreateNotificationChannel(status);
        Notifications.CreateNotificationChannel(calls);
    }

    /// <summary>Mit Mikrofon-Recht meldet sich der Dienst auch als Mikrofon-Dienst an – ohne das Recht verbietet Android diese Art.</summary>
    private void GoForeground()
    {
        var notification = StatusNotification();
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            StartForeground(StatusId, notification);
            return;
        }
        var type = ForegroundService.TypePhoneCall;
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && CheckSelfPermission(Manifest.Permission.RecordAudio) == Permission.Granted)
            type |= ForegroundService.TypeMicrophone;
        try { StartForeground(StatusId, notification, type); }
        catch (Java.Lang.SecurityException)
        {
            // Aus dem Hintergrund neu gestartet: das Mikrofon gibt Android dann erst wieder frei, wenn die App geöffnet wird
            StartForeground(StatusId, notification, ForegroundService.TypePhoneCall);
        }
    }

    private Notification StatusNotification()
    {
        var builder = new Notification.Builder(this, StatusChannel)
            .SetSmallIcon(Resource.Drawable.ic_stat_call)
            .SetContentTitle(_inCall ? "Gespräch läuft" : "TelRem ist bereit")
            .SetContentText(_inCall ? _vm?.CallTitle : "Eingehende Anrufe kommen an")
            .SetContentIntent(AppIntent())
            .SetOngoing(true)
            .SetOnlyAlertOnce(true);
        if (_inCall) builder.AddAction(Action("Auflegen", ActionHangup, 3));
        else builder.AddAction(Action("Beenden", ActionQuit, 4));
        return builder.Build();
    }

    private Notification IncomingNotification(MainViewModel vm)
    {
        var builder = new Notification.Builder(this, CallChannel)
            .SetSmallIcon(Resource.Drawable.ic_stat_call)
            .SetContentTitle(vm.RingingCaller)
            .SetContentText(vm.RingingLine)
            .SetCategory(Notification.CategoryCall)
            .SetOngoing(true)
            .SetContentIntent(AppIntent())
            .SetFullScreenIntent(AppIntent(), true)
            .SetVisibility(NotificationVisibility.Public);
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            var caller = new Person.Builder().SetName(vm.RingingCaller).SetImportant(true).Build();
            builder.SetStyle(Notification.CallStyle.ForIncomingCall(caller, ServiceIntent(ActionReject, 2), AnswerIntent()));
        }
        else
        {
            builder.AddAction(Action("Ablehnen", ActionReject, 2));
            builder.AddAction(new Notification.Action.Builder(null, "Annehmen", AnswerIntent()).Build());
        }
        return builder.Build();
    }

    private Notification.Action Action(string title, string action, int requestCode) =>
        new Notification.Action.Builder(null, title, ServiceIntent(action, requestCode)).Build();

    private PendingIntent ServiceIntent(string action, int requestCode) =>
        PendingIntent.GetService(this, requestCode, new Intent(this, typeof(CallService)).SetAction(action),
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;

    private PendingIntent AppIntent() =>
        PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)).AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop),
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;

    private PendingIntent AnswerIntent() =>
        PendingIntent.GetActivity(this, 1, new Intent(this, typeof(MainActivity)).SetAction(ActionAnswer).AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop),
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;

    /// <summary>"Beenden" in der Benachrichtigung: abmelden und den Prozess schließen – danach kommen keine Anrufe mehr an.</summary>
    private void Quit()
    {
        StopForeground(StopForegroundFlags.Remove);
        StopSelf();
        Java.Lang.JavaSystem.Exit(0);
    }
}
