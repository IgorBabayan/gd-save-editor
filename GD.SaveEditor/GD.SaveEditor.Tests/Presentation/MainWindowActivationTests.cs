using Avalonia.Controls;
using GD.SaveEditor.Presentation.Services;

namespace GD.SaveEditor.Tests.Presentation;

public sealed class MainWindowActivationTests
{
    [Theory]
    [InlineData(WindowState.Normal, WindowState.Maximized, WindowState.Maximized)]
    [InlineData(WindowState.Maximized, WindowState.Normal, WindowState.Normal)]
    [InlineData(WindowState.Normal, WindowState.FullScreen, WindowState.FullScreen)]
    [InlineData(WindowState.Maximized, WindowState.Minimized, WindowState.Maximized)]
    [InlineData(WindowState.FullScreen, WindowState.Minimized, WindowState.FullScreen)]
    [InlineData(WindowState.Normal, WindowState.Minimized, WindowState.Normal)]
    public void RememberShownState_RestoresAMinimizedWindowToItsLastShownState(
        WindowState lastShown, WindowState newState, WindowState expected)
    {
        Assert.Equal(expected, MainWindowActivation.RememberShownState(lastShown, newState));
    }
}
