using Microsoft.AspNetCore.DataProtection;

namespace TelRem.Controller.Services;

/// <summary>Verschlüsselt SIP-Passwörter in der Datenbank.</summary>
public sealed class SecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("TelRem.SipPasswords.v1");

    public string Protect(string plain) => _protector.Protect(plain);

    public string Unprotect(string protectedValue) =>
        string.IsNullOrEmpty(protectedValue) ? "" : _protector.Unprotect(protectedValue);
}
