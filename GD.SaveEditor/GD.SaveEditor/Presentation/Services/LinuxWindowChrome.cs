using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace GD.SaveEditor.Presentation.Services;

/// <summary>
/// The app's own title bar on Linux. X11 cannot extend the client area over the window manager's frame, so the window
/// has no system decorations at all: its title bar moves it (and maximizes it on a double-click, where allowed) and,
/// for windows the user may resize, its edges resize it. Moving and resizing are done by the window manager, so
/// snapping and tiling keep working.
/// </summary>
internal static class LinuxWindowChrome
{
    /// <summary>Width of the invisible resize frame inside the window's edges.</summary>
    internal const double ResizeFrame = 6;

    /// <summary>Resize cursors, created once each (UI thread only).</summary>
    private static readonly Dictionary<WindowEdge, Cursor> ResizeCursors = [];

    /// <summary>Call before the window is shown, so the system frame never appears.</summary>
    public static void Attach(Window window, Control titleBar, bool userResizable)
    {
        window.WindowDecorations = WindowDecorations.None;
        titleBar.PointerPressed += (_, e) => OnTitleBarPressed(window, e);

        if (!userResizable)
            return;

        // Tunnel: the edges win over the controls below them.
        window.AddHandler(InputElement.PointerPressedEvent, (_, e) => OnEdgePressed(window, e), RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerMovedEvent, (_, e) => OnPointerMoved(window, e), RoutingStrategies.Tunnel);
    }

    /// <summary>The edge or corner to resize at <paramref name="point"/>; <c>null</c> inside the window.</summary>
    internal static WindowEdge? EdgeAt(Point point, Size size)
    {
        var left = point.X < ResizeFrame;
        var right = point.X >= size.Width - ResizeFrame;
        var top = point.Y < ResizeFrame;
        var bottom = point.Y >= size.Height - ResizeFrame;

        return (top, bottom, left, right) switch
        {
            (true, _, true, _) => WindowEdge.NorthWest,
            (true, _, _, true) => WindowEdge.NorthEast,
            (_, true, true, _) => WindowEdge.SouthWest,
            (_, true, _, true) => WindowEdge.SouthEast,
            (true, _, _, _) => WindowEdge.North,
            (_, true, _, _) => WindowEdge.South,
            (_, _, true, _) => WindowEdge.West,
            (_, _, _, true) => WindowEdge.East,
            _ => null
        };
    }

    /// <summary>The state a double-click on the title bar leads to; <c>null</c> when the window cannot be maximized.</summary>
    internal static WindowState? ToggledState(WindowState state, bool canMaximize) =>
        !canMaximize ? null
        : state == WindowState.Maximized ? WindowState.Normal
        : WindowState.Maximized;

    internal static StandardCursorType CursorFor(WindowEdge edge) => edge switch
    {
        WindowEdge.North => StandardCursorType.TopSide,
        WindowEdge.South => StandardCursorType.BottomSide,
        WindowEdge.West => StandardCursorType.LeftSide,
        WindowEdge.East => StandardCursorType.RightSide,
        WindowEdge.NorthWest => StandardCursorType.TopLeftCorner,
        WindowEdge.NorthEast => StandardCursorType.TopRightCorner,
        WindowEdge.SouthWest => StandardCursorType.BottomLeftCorner,
        _ => StandardCursorType.BottomRightCorner
    };

    private static void OnTitleBarPressed(Window window, PointerPressedEventArgs e)
    {
        // The buttons of the title bar handle their own presses.
        if (e.Handled || !IsInWindow(window, e) || !e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
            return;

        if (e.ClickCount == 2)
        {
            if (ToggledState(window.WindowState, window.CanResize && window.CanMaximize) is { } state)
                window.WindowState = state;
        }
        else
        {
            window.BeginMoveDrag(e);
        }

        e.Handled = true;
    }

    private static void OnEdgePressed(Window window, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed || EdgeUnderPointer(window, e) is not { } edge)
            return;

        window.BeginResizeDrag(edge, e);
        e.Handled = true;
    }

    private static void OnPointerMoved(Window window, PointerEventArgs e)
    {
        if (EdgeUnderPointer(window, e) is { } edge)
        {
            if (!ResizeCursors.TryGetValue(edge, out var cursor))
                ResizeCursors[edge] = cursor = new Cursor(CursorFor(edge));
            window.Cursor = cursor;
        }
        else if (window.Cursor is not null)
        {
            window.ClearValue(InputElement.CursorProperty);
        }
    }

    private static WindowEdge? EdgeUnderPointer(Window window, PointerEventArgs e) =>
        window.WindowState == WindowState.Normal && IsInWindow(window, e)
            ? EdgeAt(e.GetPosition(window), window.Bounds.Size)
            : null;

    /// <summary>
    /// Popups (the notification center, drop-downs) are windows of their own, but their events are routed through the
    /// control that opened them: those must neither move nor resize the window.
    /// </summary>
    private static bool IsInWindow(Window window, RoutedEventArgs e) =>
        e.Source is Visual source && ReferenceEquals(TopLevel.GetTopLevel(source), window);
}
