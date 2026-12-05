using System.Text;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace TelRem.Mobile;

/// <summary>
/// Verschlüsselt die gespeicherten Passwörter (SIP, CardDAV, FRITZ!Box) mit einem Schlüssel aus dem Android-Keystore.
/// Der Schlüssel verlässt das Gerät nicht; die Einstellungsdatei allein ist damit wertlos.
/// </summary>
internal static class KeystoreProtector
{
    private const string Store = "AndroidKeyStore";
    private const string Alias = "telrem-settings";
    private const string Transformation = "AES/GCM/NoPadding";
    private const int IvLength = 12, TagBits = 128;

    public static string Protect(string plain)
    {
        var cipher = Cipher.GetInstance(Transformation)!;
        cipher.Init(CipherMode.EncryptMode, GetKey());
        var iv = cipher.GetIV()!;
        var data = cipher.DoFinal(Encoding.UTF8.GetBytes(plain))!;
        return Convert.ToBase64String([.. iv, .. data]);
    }

    public static string Unprotect(string stored)
    {
        var bytes = Convert.FromBase64String(stored);
        var cipher = Cipher.GetInstance(Transformation)!;
        cipher.Init(CipherMode.DecryptMode, GetKey(), new GCMParameterSpec(TagBits, bytes, 0, IvLength));
        return Encoding.UTF8.GetString(cipher.DoFinal(bytes, IvLength, bytes.Length - IvLength)!);
    }

    private static IKey GetKey()
    {
        var store = KeyStore.GetInstance(Store)!;
        store.Load(null);
        if (store.GetKey(Alias, null) is { } existing) return existing;

        var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Store)!;
        generator.Init(new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!
            .Build());
        return generator.GenerateKey()!;
    }
}
