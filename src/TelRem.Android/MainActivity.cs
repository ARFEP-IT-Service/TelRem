using System.ComponentModel;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using TelRem.Client;
using TelRem.Client.Services;
using TelRem.Client.ViewModels;

namespace TelRem.Mobile;

[Activity(Label = "TelRem", Theme = "@style/TelRem.Theme", Icon = "@mipmap/ic_launcher", MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity<App>
{
    private const int PermissionRequest = 1;

    /// <summary>
    /// Läuft einmal je Prozess, bevor die App entsteht. Ansichtsmodell und SIP-Engine gehören danach dem Prozess,
    /// nicht diesem Fenster: Schließt Android die Oberfläche, hält <see cref="CallService"/> beides am Leben.
    /// </summary>
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        var context = global::Android.App.Application.Context;
        PlatformHooks.Protect = KeystoreProtector.Protect;
        PlatformHooks.Unprotect = KeystoreProtector.Unprotect;
        PlatformHooks.RingsItself = true;
        PlatformHooks.SetSpeaker = on => CallAudio.SetSpeaker(context, on);
        PlatformHooks.OpenUrl = url =>
            context.StartActivity(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(url)).AddFlags(ActivityFlags.NewTask));
        App.EngineFactory = () =>
        {
            // Über Java laden, damit PJSIP die Java-Umgebung kennt (JNI_OnLoad) – darüber spricht es Mikrofon und Hörer an
            try { Java.Lang.JavaSystem.LoadLibrary("pjsua2"); }
            catch (Java.Lang.UnsatisfiedLinkError) { /* ohne Bibliothek gebaut: CreateEngine meldet den Simulationsmodus */ }
            return App.CreateEngine();
        };
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        RequestMissingPermissions();
        CallService.Start(this);
        if (App.ViewModel is { } vm)
        {
            vm.PropertyChanged += OnViewModelChanged;
            UpdateLockScreen(vm);
        }
        HandleIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleIntent(intent);
    }

    /// <summary>"Annehmen" in der Anruf-Benachrichtigung öffnet die App und nimmt das Gespräch an.</summary>
    private static void HandleIntent(Intent? intent)
    {
        if (intent?.Action != CallService.ActionAnswer) return;
        intent.SetAction(null); // nicht noch einmal auswerten, wenn Android das Fenster neu aufbaut
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (App.ViewModel is { HasRinging: true } vm) vm.AnswerRingingCommand.Execute(null);
        });
    }

    protected override void OnDestroy()
    {
        if (App.ViewModel is { } vm) vm.PropertyChanged -= OnViewModelChanged;
        base.OnDestroy();
    }

    /// <summary>Mikrofon für Gespräche, Benachrichtigungen für eingehende Anrufe – beides fragt Android zur Laufzeit ab.</summary>
    private void RequestMissingPermissions()
    {
        var wanted = new List<string> { Manifest.Permission.RecordAudio };
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) wanted.Add(Manifest.Permission.PostNotifications);
        var missing = wanted.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
        if (missing.Length > 0) RequestPermissions(missing, PermissionRequest);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        // Mit erteiltem Mikrofon-Recht darf der Dienst auch dann aufnehmen, wenn die App nicht im Vordergrund ist
        if (requestCode == PermissionRequest) CallService.Start(this);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.InCall) or nameof(MainViewModel.HasRinging) && sender is MainViewModel vm)
            RunOnUiThread(() => UpdateLockScreen(vm));
    }

    /// <summary>Während es klingelt oder gesprochen wird, liegt die App über dem Sperrbildschirm – wie die Telefon-App.</summary>
    private void UpdateLockScreen(MainViewModel vm)
    {
        var active = vm.InCall || vm.HasRinging;
        if (OperatingSystem.IsAndroidVersionAtLeast(27))
        {
            SetShowWhenLocked(active);
            SetTurnScreenOn(active);
        }
        if (active) Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        else Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }
}
