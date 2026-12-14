namespace GD.SaveEditor.Services.Desktop;

/// <summary>
/// Creates a launcher (freedesktop <c>.desktop</c> file and icon) so the editor shows up in the application menu of
/// Linux desktop environments. The tar.gz release has no installer, so this is the only way to get one.
/// </summary>
public interface IDesktopEntryService
{
    /// <summary>True on platforms that use <c>.desktop</c> files (Linux).</summary>
    bool IsSupported { get; }

    /// <summary>
    /// Writes (or refreshes) the <c>.desktop</c> file and its icon for the running executable.
    /// </summary>
    /// <returns>Path of the written <c>.desktop</c> file.</returns>
    /// <exception cref="PlatformNotSupportedException">When <see cref="IsSupported"/> is <c>false</c>.</exception>
    Task<string> CreateAsync(CancellationToken cancellationToken = default);
}
