using Avalonia;
using GD.SaveEditor.Services.Instances;

namespace GD.SaveEditor;

internal static class Program
{
    /// <summary>
    /// Entry point. Nothing here may touch Avalonia before <see cref="AppBuilder"/> is set up: the platform (Win32, X11,
    /// macOS) is picked by <see cref="AppBuilderDesktopExtensions.UsePlatformDetect"/>.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // Only one editor per user: a second start brings the running one to the front and exits before Avalonia (and
        // its platform, fonts and DI container) is loaded at all.
        using var instance = SingleInstanceGuard.TryAcquire(
            SingleInstanceGuard.DefaultLockFilePath, SingleInstanceGuard.DefaultPipeName);
        if (instance is null)
        {
            SingleInstanceGuard.TrySignalRunningInstance(
                SingleInstanceGuard.DefaultPipeName, SingleInstanceGuard.DefaultSignalTimeout);
            return 0;
        }

        App.InstanceGuard = instance;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Used by <see cref="Main"/> and by the XAML previewer of the IDEs.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
