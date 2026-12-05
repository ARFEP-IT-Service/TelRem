using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using TelRem.Client.Services;
using TelRem.Client.ViewModels;

namespace TelRem.Client.Views;

public partial class MainWindow : Window
{
    private IncomingCallWindow? _incoming;
    private CallWidgetWindow? _widget;
    private MainViewModel? _vm;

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
        // Erst nach dem Wechsel auswerten – im Ereignis selbst steht IsActive noch auf dem alten Wert
        Activated += (_, _) => { View.FocusNumber(); Dispatcher.UIThread.Post(UpdatePopups); };
        Deactivated += (_, _) => Dispatcher.UIThread.Post(UpdatePopups);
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

    // ------------------------------------------------------------------ Anruf-Fenster

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;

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
