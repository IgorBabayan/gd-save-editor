using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using GD.SaveEditor.Presentation.Services;

namespace GD.SaveEditor.Tests.Presentation;

public sealed class LinuxWindowChromeTests
{
    private static readonly Size WindowSize = new(400, 300);

    [Theory]
    [InlineData(0, 0, WindowEdge.NorthWest)]
    [InlineData(399, 0, WindowEdge.NorthEast)]
    [InlineData(0, 299, WindowEdge.SouthWest)]
    [InlineData(399, 299, WindowEdge.SouthEast)]
    [InlineData(200, 5, WindowEdge.North)]
    [InlineData(200, 294, WindowEdge.South)]
    [InlineData(5, 150, WindowEdge.West)]
    [InlineData(394, 150, WindowEdge.East)]
    public void EdgeAt_OnTheResizeFrame_ReturnsItsEdge(double x, double y, WindowEdge expected)
    {
        Assert.Equal(expected, LinuxWindowChrome.EdgeAt(new Point(x, y), WindowSize));
    }

    [Theory]
    [InlineData(6, 6)]
    [InlineData(200, 16)]
    [InlineData(200, 150)]
    [InlineData(393, 293)]
    public void EdgeAt_InsideTheWindow_ReturnsNull(double x, double y)
    {
        Assert.Null(LinuxWindowChrome.EdgeAt(new Point(x, y), WindowSize));
    }

    [Theory]
    [InlineData(WindowState.Normal, true, WindowState.Maximized)]
    [InlineData(WindowState.Maximized, true, WindowState.Normal)]
    [InlineData(WindowState.Normal, false, null)]
    public void ToggledState_OnlyChangesWindowsThatCanBeMaximized(
        WindowState state, bool canMaximize, WindowState? expected)
    {
        Assert.Equal(expected, LinuxWindowChrome.ToggledState(state, canMaximize));
    }

    [Fact]
    public void CursorFor_EveryEdge_HasItsOwnCursor()
    {
        var cursors = Enum.GetValues<WindowEdge>().Select(LinuxWindowChrome.CursorFor).ToList();

        Assert.Equal(cursors.Count, cursors.Distinct().Count());
        Assert.DoesNotContain(StandardCursorType.Arrow, cursors);
    }
}
