using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TelRem.Client.ViewModels;

namespace TelRem.Client.Views;

/// <summary>Die gesamte Oberfläche des Softphones – unter Windows im Hauptfenster, auf dem Handy als einzige Ansicht.</summary>
public partial class MainView : UserControl
{
    private const string DialChars = "0123456789*#+";
    /// <summary>Was man ins Nummernfeld tippen oder einfügen darf: Wählzeichen und übliche Trennzeichen.</summary>
    private const string NumberChars = DialChars + " -/()";

    private MainViewModel? _vm;
    /// <summary>Gerade wird im Nummernfeld selbst getippt – dann bleibt die Schreibmarke, wo sie ist.</summary>
    private bool _typingInBox;

    public MainView()
    {
        InitializeComponent();
        // Tunnel: Tastatureingaben abfangen, bevor sie bei einer zufällig fokussierten Schaltfläche landen
        AddHandler(TextInputEvent, OnWindowTextInput, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        NumberBox.PastingFromClipboard += (_, _) =>
        {
            _typingInBox = true; // auch Einfügen per Rechtsklick-Menü zählt als Benutzereingabe
            Dispatcher.UIThread.Post(() => _typingInBox = false, DispatcherPriority.Background);
        };
        NumberBox.TextChanged += (_, _) => SanitizeNumber();
    }

    /// <summary>Auf dem Handy öffnet der Fokus die Bildschirmtastatur – dort wird die Nummer nicht von selbst fokussiert.</summary>
    private static bool AutoFocusNumber => !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();

    private IFocusManager? FocusManager => TopLevel.GetTopLevel(this)?.FocusManager;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as MainViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;

        if (e.PropertyName is nameof(MainViewModel.IsDialerTab) or nameof(MainViewModel.InCall) or nameof(MainViewModel.HasNoAccounts))
            FocusNumber();

        // Das Konto-Formular beginnt immer oben, nicht dort, wo beim letzten Mal gespeichert wurde
        if (e.PropertyName == nameof(MainViewModel.IsEditingAccount) && _vm.IsEditingAccount)
            AccountEditorScroll.Offset = default;

        // Nummer von außen geändert (Taste der Oberfläche, Rückruf): Schreibmarke ans Ende, damit Weitertippen anhängt
        if (e.PropertyName == nameof(MainViewModel.Destination) && !_typingInBox)
            Dispatcher.UIThread.Post(() => NumberBox.CaretIndex = NumberBox.Text?.Length ?? 0);
    }

    // ------------------------------------------------------------------ Tastatur

    /// <summary>Im Wählfeld liegt der Fokus auf der Nummer, damit man sofort tippen (und einfügen) kann.</summary>
    public void FocusNumber()
    {
        if (!AutoFocusNumber) return;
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
}
