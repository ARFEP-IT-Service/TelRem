using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TelRem.Client.Services;
using TelRem.Client.ViewModels;

namespace TelRem.Client.Views;

/// <summary>Kleines Fenster für das laufende Gespräch: Stumm, Halten, Weiterleiten, Auflegen.</summary>
public partial class CallWidgetWindow : CornerPopup
{
    /// <summary>
    /// Wohin der Benutzer das Fenster in diesem Gespräch geschoben hat. Es schließt und öffnet sich, wenn das
    /// Hauptfenster in den Vordergrund kommt bzw. ihn verlässt – dabei soll es nicht zurück in die Ecke springen.
    /// </summary>
    private static PixelPoint? _positionInThisCall;

    private MainViewModel? _vm;

    public CallWidgetWindow()
    {
        InitializeComponent();
        StartPosition = _positionInThisCall;
    }

    /// <summary>Klick auf Name/Zeit: Hauptfenster zeigen.</summary>
    public event EventHandler? OpenMainRequested;

    /// <summary>Neues Gespräch: wieder unten rechts beginnen.</summary>
    public static void ResetPosition() => _positionInThisCall = null;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as MainViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (WasMoved) _positionInThisCall = Position;
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        base.OnClosing(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Weiterleiten geöffnet: gleich ins Feld schreiben können
        if (e.PropertyName == nameof(MainViewModel.IsTransferring) && _vm is { IsTransferring: true })
            Dispatcher.UIThread.Post(() => { if (!AppPaths.Quiet) Activate(); TransferBox.Focus(); }, DispatcherPriority.Input);
    }

    private void OnOpenMain(object? sender, RoutedEventArgs e) => OpenMainRequested?.Invoke(this, EventArgs.Empty);
}
