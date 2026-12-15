using Avalonia;
using GD.SaveEditor.Presentation.Views;

namespace GD.SaveEditor.Tests.Presentation;

public sealed class MainWindowSizeTests
{
    [Theory]
    [InlineData(584, 66, 960, 640)]
    [InlineData(1200, 66, 1200, 640)]
    [InlineData(584, 800, 960, 800)]
    [InlineData(1200, 800, 1200, 800)]
    public void AtLeast_NeverAsksForLessThanTheMinimumSize(
        double width, double height, double expectedWidth, double expectedHeight)
    {
        Assert.Equal(new Size(expectedWidth, expectedHeight), MainWindow.AtLeast(new Size(width, height), 960, 640));
    }
}
