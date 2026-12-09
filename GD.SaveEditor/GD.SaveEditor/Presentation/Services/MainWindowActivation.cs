using Avalonia;
using Avalonia.Controls;

namespace GD.SaveEditor.Presentation.Services;

/// <summary>
/// Brings the main window to the front when another start of the editor asks for it: restores it from the taskbar
/// (back to maximized or full screen if it was), activates it, and then activates an open dialog so it stays on top.
/// </summary>
internal sealed class MainWindowActivation
{
    private readonly Window _mainWindow;
    private WindowState _lastShownState;

    public MainWindowActivation(Window mainWindow)
    {
        _mainWindow = mainWindow;
        _lastShownState = RememberShownState(WindowState.Normal, mainWindow.WindowState);
        mainWindow.PropertyChanged += OnMainWindowPropertyChanged;
    }

    /// <summary>Must run on the UI thread.</summary>
    public void Activate(IReadOnlyList<Window> openWindows)
    {
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = _lastShownState;
        if (!_mainWindow.IsVisible)
            _mainWindow.Show();
        _mainWindow.Activate();

        // A dialog opened last sits above the others (modal dialogs block the main window anyway).
        for (var i = openWindows.Count - 1; i >= 0; i--)
        {
            var window = openWindows[i];
            if (ReferenceEquals(window, _mainWindow) || !window.IsVisible)
                continue;

            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
            break;
        }
    }

    /// <summary>The state to restore a minimized window to: the last state it was shown in.</summary>
    internal static WindowState RememberShownState(WindowState lastShownState, WindowState newState) =>
        newState == WindowState.Minimized ? lastShownState : newState;

    private void OnMainWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty)
            _lastShownState = RememberShownState(_lastShownState, _mainWindow.WindowState);
    }
}
