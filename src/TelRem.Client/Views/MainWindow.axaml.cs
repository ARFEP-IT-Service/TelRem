using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TelRem.Client.Services;
using TelRem.Client.ViewModels;

namespace TelRem.Client.Views;

public partial class MainWindow : Window
{
    private const string DialChars = "0123456789*#+";
    /// <summary>Was man ins Nummernfeld tippen oder einfügen darf: Wählzeichen und übliche Trennzeichen.</summary>
    private const string NumberChars = DialChars + " -/()";

    private IncomingCallWindow? _incoming;
    private CallWidgetWindow? _widget;
    private MainViewModel? _vm;
    /// <summary>Gerade wird im Nummernfeld selbst getippt – dann bleibt die Schreibmarke, wo sie ist.</summary>
    private bool _typingInBox;

    public MainWindow()
    {
        InitializeComponent();
        if (AppPaths.Quiet)
        {
            ShowActivated = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new Avalonia.PixelPoint(-AppPaths.QuietOffset, 100);
            Opacity = 0; // bis zum Verschieben in OnOpened unsichtbar, damit nichts aufblitzt
        }
        // Tunnel: Tastatureingaben abfangen, bevor sie bei einer zufällig fokussierten Schaltfläche landen
        AddHandler(TextInputEvent, OnWindowTextInput, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        // Erst nach dem Wechsel auswerten – im Ereignis selbst steht IsActive noch auf dem alten Wert
        Activated += (_, _) => { FocusNumber(); Dispatcher.UIThread.Post(UpdatePopups); };
        Deactivated += (_, _) => Dispatcher.UIThread.Post(UpdatePopups);
        NumberBox.PastingFromClipboard += (_, _) =>
        {
            _typingInBox = true; // auch Einfügen per Rechtsklick-Menü zählt als Benutzereingabe
            Dispatcher.UIThread.Post(() => _typingInBox = false, DispatcherPriority.Background);
        };
        NumberBox.TextChanged += (_, _) => SanitizeNumber();
    }

    /// <summary>Von der App gesetzt, wenn wirklich beendet wird (Tray-Menü) – sonst versteckt Schließen nur das Fenster.</summary>
    public bool AllowClose { get; set; }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as MainViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Wie bei Softphones üblich: Fenster schließen = in den Infobereich, damit Anrufe weiter ankommen
        if (!AllowClose && !e.IsProgrammatic)
        {
            e.Cancel = true;
            Hide();
            UpdatePopups();
        }
        base.OnClosing(e);
    }

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Minimieren/Wiederherstellen ändert, ob das Hauptfenster "im Vordergrund" ist
        if (change.Property == WindowStateProperty) Dispatcher.UIThread.Post(UpdatePopups);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        // Die vor dem Öffnen gesetzte Position übernimmt Windows nicht zuverlässig – hier noch einmal setzen
        if (!AppPaths.Quiet) return;
        Position = new Avalonia.PixelPoint(-AppPaths.QuietOffset, 100);
        Opacity = 1;
    }

    protected override void OnClosed(EventArgs e)
    {
        CloseIncoming();
        _widget?.Close();
        base.OnClosed(e);
    }

    // ------------------------------------------------------------------ Tastatur

    /// <summary>Im Wählfeld liegt der Fokus auf der Nummer, damit man sofort tippen (und einfügen) kann.</summary>
    private void FocusNumber()
    {
        if (_vm is not { IsDialerTab: true, InCall: false, HasNoAccounts: false }) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_vm is not { IsDialerTab: true, InCall: false } || FocusManager?.GetFocusedElement() is TextBox) return;
            NumberBox.Focus();
            NumberBox.CaretIndex = NumberBox.Text?.Length ?? 0;
        }, DispatcherPriority.Input);
    }

    /// <summary>Ziffern ohne Textfeld-Fokus: im Wählfeld an die Nummer anhängen, im Gespräch als Tonwahl senden.</summary>
    private void OnWindowTextInput(object? sender, TextInputEventArgs e)
    {
        MarkTyping();
        if (_vm is null || string.IsNullOrEmpty(e.Text) || FocusManager?.GetFocusedElement() is TextBox) return;
        if (!e.Text.All(DialChars.Contains)) return;

        if (_vm.InCall)
        {
            if (!_vm.IsCallActive) return;
            foreach (var c in e.Text.Where(c => c != '+'))
                _vm.DialCommand.Execute(c.ToString());
        }
        else if (_vm.IsDialerTab)
        {
            _vm.Destination += e.Text;
            FocusNumber();
        }
        else return;

        e.Handled = true;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        MarkTyping();
        if (_vm is null || FocusManager?.GetFocusedElement() is TextBox) return;
        if (!_vm.IsDialerTab || _vm.InCall) return;

        // Wählfeld ohne Textfeld-Fokus: Enter wählt, Rücktaste löscht – statt die fokussierte Schaltfläche auszulösen
        if (e.Key == Key.Enter && _vm.Destination.Length > 0)
        {
            _vm.CallCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Back)
        {
            _vm.BackspaceCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Getippte oder eingefügte Buchstaben und Sonderzeichen wieder entfernen – ins Nummernfeld gehören nur
    /// Telefonnummern. Von der App gesetzte Ziele (z. B. ein Kontakt mit SIP-Adresse) bleiben unverändert.
    /// </summary>
    private void SanitizeNumber()
    {
        if (!_typingInBox) return;
        var text = NumberBox.Text ?? "";
        if (text.All(NumberChars.Contains)) return;

        var caret = Math.Min(NumberBox.CaretIndex, text.Length);
        var removedBeforeCaret = text[..caret].Count(c => !NumberChars.Contains(c));
        NumberBox.Text = new string(text.Where(NumberChars.Contains).ToArray());
        NumberBox.CaretIndex = Math.Max(0, caret - removedBeforeCaret);
        Dispatcher.UIThread.Post(() => _typingInBox = false, DispatcherPriority.Background);
    }

    private void MarkTyping()
    {
        if (!ReferenceEquals(FocusManager?.GetFocusedElement(), NumberBox)) return;
        _typingInBox = true;
        Dispatcher.UIThread.Post(() => _typingInBox = false, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ Anruf-Fenster

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;

        if (e.PropertyName is nameof(MainViewModel.IsDialerTab) or nameof(MainViewModel.InCall) or nameof(MainViewModel.HasNoAccounts))
            FocusNumber();

        // Nummer von außen geändert (Taste der Oberfläche, Rückruf): Schreibmarke ans Ende, damit Weitertippen anhängt
        if (e.PropertyName == nameof(MainViewModel.Destination) && !_typingInBox)
            Dispatcher.UIThread.Post(() => NumberBox.CaretIndex = NumberBox.Text?.Length ?? 0);

        if (e.PropertyName is nameof(MainViewModel.ShowCallControls) or nameof(MainViewModel.HasRinging))
        {
            if (e.PropertyName == nameof(MainViewModel.ShowCallControls) && !_vm.ShowCallControls)
                CallWidgetWindow.ResetPosition(); // Gespräch vorbei: das nächste beginnt wieder unten rechts
            UpdatePopups();
        }
    }

    /// <summary>Holt das Hauptfenster hervor (auch aus dem Infobereich).</summary>
    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!AppPaths.Quiet) Activate();
    }

    /// <summary>Hauptfenster sichtbar und aktiv – dann zeigt es Anruf und Gespräch selbst, ohne zusätzliches Fenster.</summary>
    private bool InForeground => IsVisible && WindowState != WindowState.Minimized && (IsActive || AppPaths.Quiet);

    /// <summary>
    /// Die kleinen Fenster unten rechts (klingelnder Anruf bzw. laufendes Gespräch) gibt es nur, solange das
    /// Hauptfenster nicht im Vordergrund ist: versteckt, minimiert oder hinter anderen Fenstern.
    /// </summary>
    private void UpdatePopups()
    {
        var wantIncoming = _vm is { HasRinging: true } && !InForeground;
        if (wantIncoming && _incoming is null)
        {
            // Klopft jemand während eines Gesprächs an, steht unten schon das Gesprächsfenster: darüber anordnen
            _incoming = new IncomingCallWindow { DataContext = _vm, StackOffset = _vm is { ShowCallControls: true } ? 150 : 0 };
            _incoming.Closed += (_, _) => _incoming = null;
            _incoming.Show();
        }
        else if (!wantIncoming)
        {
            CloseIncoming();
        }

        var wantWidget = _vm is { ShowCallControls: true } && !InForeground;
        if (wantWidget && _widget is null)
        {
            _widget = new CallWidgetWindow { DataContext = _vm };
            _widget.OpenMainRequested += (_, _) => ShowAndActivate();
            _widget.Closed += (_, _) => _widget = null;
            _widget.Show();
        }
        else if (!wantWidget && _widget is not null)
        {
            var widget = _widget;
            _widget = null;
            widget.Close();
        }
    }

    private void CloseIncoming()
    {
        var window = _incoming;
        _incoming = null;
        window?.Close();
    }
}
