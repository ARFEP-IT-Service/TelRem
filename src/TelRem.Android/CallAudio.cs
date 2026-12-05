using Android.Content;
using Android.Media;

namespace TelRem.Mobile;

/// <summary>Stellt Android auf "Gespräch" um: Hörer statt Medienlautsprecher, Lautstärketasten regeln die Gesprächslautstärke.</summary>
internal static class CallAudio
{
    private static AudioFocusRequestClass? _focus;

    private static AudioManager Manager(Context context) => (AudioManager)context.GetSystemService(Context.AudioService)!;

    public static void Enter(Context context)
    {
        var audio = Manager(context);
        if (_focus is null)
        {
            var attributes = new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.VoiceCommunication)!
                .SetContentType(AudioContentType.Speech)!
                .Build()!;
            _focus = new AudioFocusRequestClass.Builder(AudioFocus.GainTransient).SetAudioAttributes(attributes)!.Build()!;
            audio.RequestAudioFocus(_focus);
        }
        audio.Mode = Mode.InCommunication;
    }

    public static void Leave(Context context)
    {
        var audio = Manager(context);
        SetSpeaker(context, false);
        audio.Mode = Mode.Normal;
        if (_focus is not null)
        {
            audio.AbandonAudioFocusRequest(_focus);
            _focus = null;
        }
    }

    public static void SetSpeaker(Context context, bool on)
    {
        var audio = Manager(context);
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            var speaker = on ? audio.AvailableCommunicationDevices.FirstOrDefault(d => d.Type == AudioDeviceType.BuiltinSpeaker) : null;
            if (speaker is not null) audio.SetCommunicationDevice(speaker);
            else audio.ClearCommunicationDevice();
        }
        else
        {
#pragma warning disable CA1422 // vor Android 12 der übliche Weg
            audio.SpeakerphoneOn = on;
#pragma warning restore CA1422
        }
    }
}
