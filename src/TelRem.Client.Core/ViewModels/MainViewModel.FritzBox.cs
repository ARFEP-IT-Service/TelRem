using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TelRem.Client.Services;

namespace TelRem.Client.ViewModels;

// Anrufliste der FritzBox als Verlauf eines Kontos (enthält auch Anrufe, während der PC aus war)
public sealed partial class MainViewModel
{
    private static readonly TimeSpan BoxMinInterval = TimeSpan.FromSeconds(20);

    private readonly FritzBoxClient _fritzBox = new();
    /// <summary>Zuletzt geladene Anrufliste je Konto. Fehlt ein Konto hier, gilt sein lokal aufgezeichneter Verlauf.</summary>
    private readonly Dictionary<Guid, List<CallRecord>> _boxHistory = [];
    private readonly Dictionary<Guid, string> _boxStatus = [];
    private DateTimeOffset _boxSyncedAt = DateTimeOffset.MinValue;
    private bool _boxBusy;

    /// <summary>Hinweis unter der Kontoauswahl im Verlauf: woher die Liste stammt bzw. warum sie fehlt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHistoryStatus))]
    private string _historyStatus = "";

    public bool HasHistoryStatus => HistoryStatus.Length > 0;

    /// <summary>Die angezeigte Liste kommt (ganz oder teilweise) aus einer FritzBox und lässt sich hier nicht leeren.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowClearHistory))]
    private bool _historyFromBox;

    public bool ShowClearHistory => !HistoryEmpty && !HistoryFromBox;

    private bool UsesBox(Guid accountId) => _settings.FritzBoxLogins.ContainsKey(accountId);

    [RelayCommand]
    private Task RefreshBoxHistoryAsync() => SyncFritzBoxAsync(force: true);

    /// <summary>Holt die Anruflisten aller Konten mit hinterlegtem FritzBox-Zugang.</summary>
    private async Task SyncFritzBoxAsync(bool force = false)
    {
        if (_boxBusy || _settings.FritzBoxLogins.Count == 0) return;
        if (!force && DateTimeOffset.Now - _boxSyncedAt < BoxMinInterval) return;

        _boxBusy = true;
        try
        {
            foreach (var account in Accounts.Where(a => UsesBox(a.Config.Id)).ToList())
            {
                var id = account.Config.Id;
                var login = _settings.FritzBoxLogins[id];
                try
                {
                    var list = await _fritzBox.FetchAsync(account.Config.Domain, login, account.Config.Username);
                    _boxHistory[id] = list.Calls
                        .Select(c => new CallRecord(c.Time, c.Direction, c.Number, c.Name ?? LookupName(c.Number), c.DurationSeconds, id, account.Label, c.CalledNumber))
                        .ToList();
                    _boxStatus[id] = $"Anrufliste der FritzBox · abgeglichen {DateTime.Now:HH:mm}" +
                                     (login.AllDevices || list.OwnDevice is null ? " · alle Telefone" : $" · {list.OwnDevice}");

                    // Beim ersten Abruf das Zertifikat der Box merken
                    if (login.PinnedCertificate is null && list.Certificate is not null && _settings.FritzBoxLogins.ContainsKey(id))
                    {
                        _settings.FritzBoxLogins[id] = login with { PinnedCertificate = list.Certificate };
                        _store.Save(_settings);
                    }
                }
                catch (FritzBoxException ex)
                {
                    // Vorhandene Liste behalten (bzw. lokal aufgezeichneten Verlauf zeigen) und den Grund nennen
                    _boxStatus[id] = _boxHistory.ContainsKey(id)
                        ? $"Anrufliste der FritzBox · nicht aktualisiert: {ex.Message}"
                        : $"FritzBox-Anrufliste nicht verfügbar ({ex.Message}) – es wird der hier aufgezeichnete Verlauf gezeigt.";
                }
            }
            _boxSyncedAt = DateTimeOffset.Now;
        }
        finally { _boxBusy = false; }
        RefreshHistory();
    }

    /// <summary>Zugang aus dem Konto-Formular übernehmen (leer = keine FritzBox-Anrufliste für dieses Konto).</summary>
    private void SaveFritzBoxLogin(Guid accountId, AccountEditViewModel form)
    {
        var user = form.FritzUser.Trim();
        var existing = _settings.FritzBoxLogins.GetValueOrDefault(accountId);
        if (user.Length == 0)
        {
            _settings.FritzBoxLogins.Remove(accountId);
            _boxHistory.Remove(accountId);
            _boxStatus.Remove(accountId);
        }
        else
        {
            var password = form.FritzPassword.Length > 0 ? form.FritzPassword : existing?.Password ?? "";
            // Zertifikat nicht übernehmen: erneutes Speichern ist der Weg, einem geänderten Zertifikat wieder zu vertrauen
            _settings.FritzBoxLogins[accountId] = new FritzBoxLogin(user, password, form.FritzAllDevices);
            _boxHistory.Remove(accountId);
        }
    }

    private void ForgetFritzBox(Guid accountId)
    {
        _settings.FritzBoxLogins.Remove(accountId);
        _boxHistory.Remove(accountId);
        _boxStatus.Remove(accountId);
    }
}
