namespace GD.SaveEditor.Services.Desktop;

/// <summary>Windows and macOS: the installer / the .app bundle already integrate the editor with the system.</summary>
public sealed class NullDesktopEntryService : IDesktopEntryService
{
    public bool IsSupported => false;

    public Task<string> CreateAsync(CancellationToken cancellationToken = default) =>
        throw new PlatformNotSupportedException("Desktop entries are only created on Linux.");
}
