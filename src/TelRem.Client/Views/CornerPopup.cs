using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using TelRem.Client.Services;

namespace TelRem.Client.Views;

/// <summary>
/// Kleines Fenster, das unten rechts erscheint und sich mit der Maus verschieben lässt.
/// Wächst der Inhalt, bleibt die Unterkante stehen (solange es nicht verschoben wurde) bzw. im Bildschirm.
/// </summary>
public class CornerPopup : Window
{
    private const int MarginRight = 24, MarginBottom = 48;

    /// <summary>Zusätzlicher Abstand nach oben, wenn darunter schon ein anderes kleines Fenster steht.</summary>
    public int StackOffset { get; set; }

    /// <summary>Vom Benutzer gewählte Position, mit der das Fenster statt unten rechts öffnen soll.</summary>
    protected PixelPoint? StartPosition { get; set; }

    /// <summary>Der Benutzer hat das Fenster verschoben – dann bestimmt er die Position, nicht mehr die Ecke.</summary>
    public bool WasMoved { get; private set; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (StartPosition is { } position)
        {
            WasMoved = true;
            Position = position;
            KeepOnScreen();
        }
        else
        {
            PlaceBottomRight();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ClientSizeProperty || !IsVisible) return;
        if (WasMoved) KeepOnScreen();
        else PlaceBottomRight();
    }

    /// <summary>Für PointerPressed auf dem Hintergrund: Fenster mit gedrückter linker Maustaste ziehen.</summary>
    protected void OnDragStart(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        WasMoved = true;
        BeginMoveDrag(e);
    }

    private (PixelRect Area, PixelSize Size)? Metrics()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return null;
        var area = screen.WorkingArea;
        // Stiller Testmodus: dieselbe Anordnung, nur weit außerhalb des sichtbaren Bildschirms
        if (AppPaths.Quiet) area = new PixelRect(area.X - AppPaths.QuietOffset, area.Y, area.Width, area.Height);
        return (area, PixelSize.FromSize(ClientSize, screen.Scaling));
    }

    private void PlaceBottomRight()
    {
        if (Metrics() is not var (area, size)) return;
        Position = new PixelPoint(area.Right - size.Width - MarginRight, area.Bottom - size.Height - MarginBottom - StackOffset);
    }

    private void KeepOnScreen()
    {
        if (Metrics() is not var (area, size)) return;
        var x = Math.Clamp(Position.X, area.X, Math.Max(area.X, area.Right - size.Width));
        var y = Math.Clamp(Position.Y, area.Y, Math.Max(area.Y, area.Bottom - size.Height - 8));
        if (x != Position.X || y != Position.Y) Position = new PixelPoint(x, y);
    }
}
