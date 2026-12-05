using System.Text.Json;

namespace TelRem.Client.Services;

public enum CallDirection { Outgoing, Incoming, Missed }

/// <param name="AccountId">SIP-Konto, über das der Anruf lief; null bei Einträgen aus älteren Versionen.</param>
/// <param name="CalledNumber">Bei eingehenden Anrufen die gewählte eigene Rufnummer, soweit bekannt.</param>
/// <param name="AccountLabel">Bezeichnung des Kontos zum Zeitpunkt des Anrufs (bleibt lesbar, wenn das Konto gelöscht wird).</param>
public sealed record CallRecord(DateTimeOffset Time, CallDirection Direction, string Number, string? Name, int DurationSeconds,
    Guid? AccountId = null, string? AccountLabel = null, string? CalledNumber = null);

/// <summary>Anrufliste als JSON-Datei, neueste Einträge zuerst.</summary>
public sealed class HistoryStore
{
    public const int MaxEntries = 500;

    private readonly string _path = Path.Combine(AppPaths.DataDir, "history.json");

    public List<CallRecord> Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<List<CallRecord>>(File.ReadAllText(_path), AppPaths.Json) ?? []
                : [];
        }
        catch (JsonException)
        {
            return []; // beschädigte Datei: lieber leerer Verlauf als kein Start
        }
    }

    public void Save(IEnumerable<CallRecord> records)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(records.Take(MaxEntries), AppPaths.Json));
    }
}
