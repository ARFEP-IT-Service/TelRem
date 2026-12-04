using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TelRem.Controller.Data;
using TelRem.Shared;

namespace TelRem.Controller.Services;

/// <summary>Standardwerte aus appsettings.json ("Provisioning"), solange in der Verwaltung nichts gespeichert wurde.</summary>
public sealed record ProvisioningDefaults(ProvisioningSettings Value);

/// <summary>Liest und speichert die verteilten Einstellungen in der Datenbank.</summary>
public sealed class SettingsService(TelRemDb db, ProvisioningDefaults defaults)
{
    private const string ProvisioningKey = "provisioning";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ProvisioningSettings> GetProvisioningAsync()
    {
        var row = await db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == ProvisioningKey);
        return row is null
            ? defaults.Value
            : JsonSerializer.Deserialize<ProvisioningSettings>(row.Value, Json) ?? defaults.Value;
    }

    public async Task SaveProvisioningAsync(ProvisioningSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, Json);
        var row = await db.Settings.SingleOrDefaultAsync(s => s.Key == ProvisioningKey);
        if (row is null) db.Settings.Add(new Setting { Key = ProvisioningKey, Value = json });
        else row.Value = json;
        await db.SaveChangesAsync();
    }
}
