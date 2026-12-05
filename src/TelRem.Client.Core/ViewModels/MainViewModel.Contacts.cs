using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TelRem.Client.Services;

namespace TelRem.Client.ViewModels;

public sealed partial class ContactItem(Guid id, string name, string number, bool isLocal, string? source = null) : ObservableObject
{
    /// <summary>Art und Herkunft der Nummer, z. B. "Arbeit · CardDAV" oder "zentral"; leer bei eigenen Kontakten.</summary>
    public string SourceLabel { get; } = source ?? "";
    public bool HasSourceLabel => SourceLabel.Length > 0;
    public Guid Id { get; } = id;
    public string Name { get; } = name;
    public string Number { get; } = number;
    /// <summary>Eigener Kontakt (bearbeitbar) – im Gegensatz zu Einträgen aus dem zentralen Telefonbuch.</summary>
    public bool IsLocal { get; } = isLocal;
    public string Initials { get; } = MainViewModel.Initials(name);

    [ObservableProperty] private bool _confirmingDelete;
}

/// <summary>Eine Person in der Kontaktliste mit allen ihren Nummern (aus allen Quellen).</summary>
public sealed class ContactGroup(string name, IReadOnlyList<ContactItem> numbers)
{
    public string Name { get; } = name;
    public string Initials { get; } = MainViewModel.Initials(name);
    public IReadOnlyList<ContactItem> Numbers { get; } = numbers;
}

public sealed partial class ContactEditViewModel(Contact? existing) : ObservableObject
{
    public Guid Id { get; } = existing?.Id ?? Guid.NewGuid();
    public string Title => existing is null ? "Neuer Kontakt" : "Kontakt bearbeiten";

    [ObservableProperty] private string _name = existing?.Name ?? "";
    [ObservableProperty] private string _number = existing?.Number ?? "";
    [ObservableProperty] private string _error = "";

    public Contact? Build()
    {
        if (Name.Trim().Length == 0) { Error = "Bitte einen Namen eintragen."; return null; }
        if (Number.Trim().Length == 0) { Error = "Bitte eine Nummer eintragen."; return null; }
        Error = "";
        return new Contact(Id, Name.Trim(), Number.Trim());
    }
}

// Telefonbuch: eigene Kontakte (contacts.json) + zentrales Telefonbuch aus dem Controller-Profil
public sealed partial class MainViewModel
{
    private List<Contact> _localContacts = [];
    private List<ContactItem> _allContacts = [];

    /// <summary>Gefilterte Liste für die Kontaktseite: je Person ein Eintrag mit allen Nummern.</summary>
    public ObservableCollection<ContactGroup> Contacts { get; } = [];

    private const int MaxShownContacts = 200;

    [ObservableProperty] private string _contactSearch = "";
    [ObservableProperty] private string _moreContactsHint = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingContact), nameof(ShowContactsPage))]
    private ContactEditViewModel? _editingContact;

    public bool IsEditingContact => EditingContact is not null;
    public bool ShowContactsPage => IsContactsTab && !IsEditingContact;
    public bool NoContacts => _allContacts.Count == 0;
    public bool NoContactMatches => _allContacts.Count > 0 && Contacts.Count == 0;

    partial void OnContactSearchChanged(string value) => FilterContacts();

    /// <summary>Baut die Gesamtliste neu auf: eigene Kontakte und zentrale Einträge, alphabetisch.</summary>
    private void RebuildContacts()
    {
        var central = IsManaged ? _settings.CachedProfile?.Directory ?? [] : [];
        _allContacts = _localContacts.Select(c => new ContactItem(c.Id, c.Name, c.Number, isLocal: true))
            .Concat(central.Select(d => new ContactItem(Guid.Empty, d.Name, d.Number, isLocal: false, "zentral")))
            .Concat(_cardDavContacts.Select(d => new ContactItem(Guid.Empty, d.Name, d.Number, isLocal: false,
                d.Kind is null ? "CardDAV" : $"{d.Kind} · CardDAV")))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        FilterContacts();
    }

    private void FilterContacts()
    {
        var term = ContactSearch.Trim();
        var digits = PhoneNumbers.Normalize(term);
        // Gleicher Name = dieselbe Person: ihre Nummern (Arbeit, Privat, …) stehen zusammen in einem Eintrag.
        // Trifft die Suche den Namen oder eine der Nummern, erscheint die Person mit allen Nummern.
        var matches = _allContacts
            .GroupBy(c => c.Name.Trim(), StringComparer.CurrentCultureIgnoreCase)
            .Where(g => term.Length == 0
                || g.Key.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                || (digits.Length > 0 && g.Any(c => PhoneNumbers.Normalize(c.Number).Contains(digits))))
            .Select(g => new ContactGroup(g.First().Name, g.OrderByDescending(c => c.IsLocal).ToList()))
            .ToList();

        // Große Adressbücher: nur den Anfang anzeigen, der Rest ist über die Suche erreichbar
        Contacts.Clear();
        foreach (var c in matches.Take(MaxShownContacts)) Contacts.Add(c);
        MoreContactsHint = matches.Count > MaxShownContacts
            ? $"{matches.Count - MaxShownContacts} weitere Kontakte – bitte die Suche verfeinern."
            : "";
        OnPropertyChanged(nameof(NoContacts));
        OnPropertyChanged(nameof(NoContactMatches));
    }

    /// <summary>Name zum Anzeigen, wenn die Nummer im Telefonbuch steht (eigene Kontakte haben Vorrang).</summary>
    private string? LookupName(string number) =>
        _allContacts.OrderByDescending(c => c.IsLocal).FirstOrDefault(c => PhoneNumbers.Match(c.Number, number))?.Name;

    [RelayCommand] private void ShowContacts() => SelectedTab = TabContacts;

    [RelayCommand]
    private void CallContact(ContactItem? item)
    {
        if (item is null || InCall) return;
        Destination = item.Number;
        SelectedTab = TabDialer;
        Call();
    }

    [RelayCommand]
    private void NewContact() => EditingContact = new ContactEditViewModel(null);

    /// <summary>Aus dem Verlauf: unbekannte Nummer als Kontakt speichern.</summary>
    [RelayCommand]
    private void AddContactFromHistory(HistoryItem? item)
    {
        if (item is null) return;
        SelectedTab = TabContacts;
        EditingContact = new ContactEditViewModel(null) { Number = item.Record.Number, Name = item.Record.Name ?? "" };
    }

    [RelayCommand]
    private void EditContact(ContactItem? item)
    {
        if (item is { IsLocal: true } && _localContacts.FirstOrDefault(c => c.Id == item.Id) is { } contact)
            EditingContact = new ContactEditViewModel(contact);
    }

    [RelayCommand]
    private void CancelEditContact() => EditingContact = null;

    [RelayCommand]
    private void SaveContact()
    {
        if (EditingContact is not { } form || form.Build() is not { } contact) return;

        _localContacts.RemoveAll(c => c.Id == contact.Id);
        _localContacts.Add(contact);
        SaveContacts();
        EditingContact = null;
    }

    [RelayCommand]
    private void AskRemoveContact(ContactItem? item)
    {
        if (item is { IsLocal: true }) item.ConfirmingDelete = true;
    }

    [RelayCommand]
    private void CancelRemoveContact(ContactItem? item)
    {
        if (item is not null) item.ConfirmingDelete = false;
    }

    [RelayCommand]
    private void RemoveContact(ContactItem? item)
    {
        if (item is not { IsLocal: true }) return;
        _localContacts.RemoveAll(c => c.Id == item.Id);
        SaveContacts();
    }

    private void SaveContacts()
    {
        try { _contactsStore.Save(_localContacts); }
        catch (IOException ex) { Status = $"Kontakte konnten nicht gespeichert werden: {ex.Message}"; }
        RebuildContacts();
    }
}
