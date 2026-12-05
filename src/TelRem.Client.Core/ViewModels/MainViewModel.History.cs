using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TelRem.Client.Services;

namespace TelRem.Client.ViewModels;

/// <summary>Auswahl über dem Verlauf: ein Konto oder alle (<c>AccountId == null</c>).</summary>
public sealed record HistoryFilter(Guid? AccountId, string Label)
{
    public override string ToString() => Label;
}

// Verlauf: jedes SIP-Konto hat seine eigene Anrufliste; "Alle Konten" zeigt alles zusammen
public sealed partial class MainViewModel
{
    private static readonly HistoryFilter AllAccounts = new(null, "Alle Konten");

    /// <summary>Alle gespeicherten Anrufe, neueste zuerst. <see cref="History"/> ist der gefilterte Ausschnitt.</summary>
    private readonly List<CallRecord> _allHistory = [];

    public ObservableCollection<HistoryFilter> HistoryFilters { get; } = [AllAccounts];

    [ObservableProperty] private HistoryFilter _selectedHistoryFilter = AllAccounts;

    /// <summary>Bei nur einem Konto ist die Auswahl überflüssig.</summary>
    public bool ShowHistoryFilter => Accounts.Count > 1;

    partial void OnSelectedHistoryFilterChanged(HistoryFilter value) => RefreshHistory();

    /// <summary>Der Verlauf folgt dem oben gewählten Konto.</summary>
    partial void OnSelectedAccountChanged(AccountItem? value)
    {
        if (Accounts.Count > 1 && value is not null && HistoryFilters.FirstOrDefault(f => f.AccountId == value.Config.Id) is { } filter)
            SelectedHistoryFilter = filter;
    }

    /// <summary>Kontenliste hat sich geändert: Auswahl neu aufbauen, bisherige Wahl möglichst behalten.</summary>
    private void RebuildHistoryFilters()
    {
        var wanted = SelectedHistoryFilter.AccountId;
        HistoryFilters.Clear();
        HistoryFilters.Add(AllAccounts);
        foreach (var a in Accounts) HistoryFilters.Add(new HistoryFilter(a.Config.Id, a.Label));

        // Erst leeren, dann setzen: das Auswahlfeld hat beim Neuaufbau seine Auswahl verloren
        SelectedHistoryFilter = null!;
        // Mit nur einem Konto gibt es nichts zu trennen: alles zeigen (auch Einträge aus älteren Versionen ohne Konto)
        SelectedHistoryFilter = Accounts.Count <= 1 ? AllAccounts
                             : HistoryFilters.FirstOrDefault(f => f.AccountId == wanted && wanted is not null)
                             ?? HistoryFilters.FirstOrDefault(f => f.AccountId == SelectedAccount?.Config.Id && f.AccountId is not null)
                             ?? AllAccounts;
        OnPropertyChanged(nameof(ShowHistoryFilter));
    }

    private void RefreshHistory()
    {
        if (SelectedHistoryFilter is not { } filter) return; // kurzzeitig leer während des Neuaufbaus

        // Konten mit FritzBox-Zugang zeigen die Anrufliste der Box, alle anderen den hier aufgezeichneten Verlauf
        IEnumerable<CallRecord> records;
        if (filter.AccountId is { } id)
        {
            records = _boxHistory.TryGetValue(id, out var box) ? box : _allHistory.Where(r => r.AccountId == id);
            HistoryFromBox = _boxHistory.ContainsKey(id);
            HistoryStatus = _boxStatus.GetValueOrDefault(id, "");
        }
        else
        {
            records = _allHistory.Where(r => r.AccountId is not { } a || !_boxHistory.ContainsKey(a))
                .Concat(_boxHistory.Values.SelectMany(list => list))
                .OrderByDescending(r => r.Time);
            HistoryFromBox = _boxHistory.Count > 0;
            // Gibt es nur eine FritzBox-Quelle, deren genauen Stand zeigen (auch Fehler) – sonst einen allgemeinen Hinweis
            HistoryStatus = _boxStatus.Count == 1 ? _boxStatus.Values.First()
                          : _boxStatus.Count > 1 ? "Enthält Anruflisten aus der FritzBox – Stand je Konto über die Auswahl oben."
                          : "";
        }

        History.Clear();
        foreach (var record in records.Take(HistoryStore.MaxEntries))
            History.Add(new HistoryItem(record, showAccount: filter.AccountId is null && Accounts.Count > 1));
    }

    [RelayCommand]
    private void CallBack(HistoryItem? item)
    {
        if (item is null || InCall) return;
        // Über das Konto zurückrufen, über das der Anruf lief (falls es noch existiert)
        if (Accounts.FirstOrDefault(a => a.Config.Id == item.Record.AccountId) is { } account)
            SelectedAccount = account;
        Destination = item.Record.Number;
        SelectedTab = TabDialer;
        Call();
    }

    /// <summary>Leert die gerade angezeigte Liste: den Verlauf des gewählten Kontos bzw. bei "Alle Konten" alles.</summary>
    [RelayCommand]
    private void ClearHistory()
    {
        var filter = SelectedHistoryFilter;
        if (filter.AccountId is null) _allHistory.Clear();
        else _allHistory.RemoveAll(r => r.AccountId == filter.AccountId);
        SaveHistory();
        RefreshHistory();
    }

    private void AddHistory(CallDirection direction, string number, string? name, int seconds, Guid accountId, string? calledNumber = null)
    {
        var label = Accounts.FirstOrDefault(a => a.Config.Id == accountId)?.Label;
        _allHistory.Insert(0, new CallRecord(DateTimeOffset.Now, direction, number, name, seconds, accountId, label, calledNumber));
        if (_allHistory.Count > HistoryStore.MaxEntries) _allHistory.RemoveRange(HistoryStore.MaxEntries, _allHistory.Count - HistoryStore.MaxEntries);
        SaveHistory();
        RefreshHistory();

        if (direction == CallDirection.Missed && !IsHistoryTab) MissedCalls++;
    }

    private void SaveHistory()
    {
        try { _historyStore.Save(_allHistory); }
        catch (IOException ex) { Status = $"Verlauf konnte nicht gespeichert werden: {ex.Message}"; }
    }
}
