using GD.SaveEditor.Services.Theming;

namespace GD.SaveEditor.Services.Settings;

/// <summary>
/// User preferences persisted between application runs. Treat an instance as read-only and change it with a
/// <c>with</c> expression: the properties have setters only because the source generated JSON reader (Native AOT)
/// gives every <c>init</c> property missing from settings.json its type's default (0, false) instead of the default
/// written here.
/// </summary>
public sealed record AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.DefaultNight;

    /// <summary>Folder with Grim Dawn character saves (one <c>_Name\player.gdc</c> folder per character).</summary>
    public string? SaveFolderPath { get; set; }

    /// <summary>
    /// Grim Dawn installation folder. The database generator copies the game's .arz / .arc files from here
    /// when they cannot be downloaded.
    /// </summary>
    public string? GameFolderPath { get; set; }

    /// <summary>
    /// When enabled, the latest GitHub release is checked on every start and, if newer,
    /// downloaded, installed and the app restarted automatically.
    /// </summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>Longest allowed delay for <see cref="RestartDelaySeconds"/>.</summary>
    public const int MaxRestartDelaySeconds = 300;

    /// <summary>
    /// Countdown (in seconds) shown before the editor closes to install a downloaded update.
    /// 0 restarts immediately.
    /// </summary>
    public int RestartDelaySeconds { get; set; } = 5;
}
