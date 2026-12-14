using System.Buffers.Binary;
using System.IO;
using System.Text;
using Avalonia.Platform;

namespace GD.SaveEditor.Services.Desktop;

/// <summary>
/// Writes <c>$XDG_DATA_HOME/applications/gd-save-editor.desktop</c> and its icon
/// (<c>$XDG_DATA_HOME/icons/hicolor/256x256/apps/gd-save-editor.png</c>), following the freedesktop Desktop Entry
/// specification. Desktop environments watch the applications folder, so the editor appears in the menu right away.
/// </summary>
public sealed class LinuxDesktopEntryService : IDesktopEntryService
{
    internal const string AppId = "gd-save-editor";
    internal const string DesktopFileName = AppId + ".desktop";
    internal const string IconFileName = AppId + ".png";

    /// <summary>Avalonia's X11 <c>WM_CLASS</c> is the entry assembly name; it lets the dock group the window with the launcher.</summary>
    internal const string WmClass = "GD.SaveEditor";

    private const int IcoHeaderSize = 6;
    private const int IcoEntrySize = 16;
    private const int IcoTypeIcon = 1;

    private static readonly Uri IconUri = new("avares://GD.SaveEditor/App.ico");
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const UnixFileMode DesktopFileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly string _dataHome;
    private readonly Func<string?> _resolveExecutable;
    private readonly Func<Stream> _openIcon;

    public LinuxDesktopEntryService()
        : this(ResolveDataHome(), ResolveExecutablePath, () => AssetLoader.Open(IconUri))
    {
    }

    /// <summary>For tests: a temporary data folder, a fixed executable and an in-memory icon.</summary>
    internal LinuxDesktopEntryService(string dataHome, Func<string?> resolveExecutable, Func<Stream> openIcon)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataHome);
        _dataHome = dataHome;
        _resolveExecutable = resolveExecutable;
        _openIcon = openIcon;
    }

    public bool IsSupported => true;

    internal string DesktopFilePath => Path.Combine(_dataHome, "applications", DesktopFileName);

    internal string IconFilePath => Path.Combine(_dataHome, "icons", "hicolor", "256x256", "apps", IconFileName);

    public async Task<string> CreateAsync(CancellationToken cancellationToken = default)
    {
        var executable = _resolveExecutable();
        if (string.IsNullOrWhiteSpace(executable))
            throw new InvalidOperationException("Cannot determine the path of the editor's executable.");

        byte[]? png;
        await using (var ico = _openIcon())
            png = await ExtractLargestPngAsync(ico, cancellationToken).ConfigureAwait(false);

        if (png is null)
            throw new InvalidDataException("The application icon has no PNG image.");

        var iconPath = IconFilePath;
        await WriteIfChangedAsync(iconPath, png, null, cancellationToken).ConfigureAwait(false);

        var desktopPath = DesktopFilePath;
        var content = Utf8NoBom.GetBytes(BuildContent(executable, iconPath));
        await WriteIfChangedAsync(desktopPath, content, DesktopFileMode, cancellationToken).ConfigureAwait(false);

        return desktopPath;
    }

    /// <summary>Text of the <c>.desktop</c> file (LF line endings, as the specification requires).</summary>
    internal static string BuildContent(string executablePath, string iconPath) =>
        new StringBuilder(512)
            .Append("[Desktop Entry]\n")
            .Append("Type=Application\n")
            .Append("Version=1.5\n")
            .Append("Name=GD Save Editor\n")
            .Append("GenericName=Save Editor\n")
            .Append("Comment=Save editor for Grim Dawn offline characters\n")
            .Append("Exec=").Append(QuoteExecArgument(executablePath)).Append('\n')
            .Append("Icon=").Append(EscapeString(iconPath)).Append('\n')
            .Append("Terminal=false\n")
            // One main category only: with two, some menus list the editor twice.
            .Append("Categories=Game;\n")
            .Append("Keywords=Grim Dawn;save;editor;character;\n")
            .Append("StartupNotify=true\n")
            .Append("StartupWMClass=").Append(WmClass).Append('\n')
            .ToString();

    /// <summary>
    /// Quotes one <c>Exec</c> argument: inside double quotes <c>"</c>, <c>`</c>, <c>$</c> and <c>\</c> are escaped with
    /// a backslash and <c>%</c> is doubled; the result is then escaped again as a "string" value of the key file,
    /// so a backslash ends up as four of them.
    /// </summary>
    internal static string QuoteExecArgument(string value)
    {
        var quoted = new StringBuilder(value.Length + 8).Append('"');

        foreach (var c in value)
        {
            switch (c)
            {
                case '"' or '`' or '$' or '\\':
                    quoted.Append('\\').Append(c);
                    break;
                case '%':
                    quoted.Append("%%");
                    break;
                default:
                    quoted.Append(c);
                    break;
            }
        }

        return EscapeString(quoted.Append('"').ToString());
    }

    /// <summary>Escapes a "string" value of a key file (<c>\\ \n \t \r</c>).</summary>
    internal static string EscapeString(string value)
    {
        if (value.AsSpan().IndexOfAny("\\\n\t\r") < 0)
            return value;

        var builder = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            _ = c switch
            {
                '\\' => builder.Append(@"\\"),
                '\n' => builder.Append(@"\n"),
                '\t' => builder.Append(@"\t"),
                '\r' => builder.Append(@"\r"),
                _ => builder.Append(c)
            };
        }

        return builder.ToString();
    }

    /// <summary>
    /// The largest PNG image of an <c>.ico</c> file (Windows Vista+ icons store the big sizes as PNG), or <c>null</c>.
    /// Only the directory and the chosen image are read.
    /// </summary>
    internal static async Task<byte[]?> ExtractLargestPngAsync(Stream ico, CancellationToken cancellationToken = default)
    {
        if (!ico.CanSeek)
        {
            var buffered = new MemoryStream();
            await ico.CopyToAsync(buffered, cancellationToken).ConfigureAwait(false);
            buffered.Position = 0;
            ico = buffered;
        }

        var header = new byte[IcoHeaderSize];
        if (!await TryReadExactlyAsync(ico, 0, header, cancellationToken).ConfigureAwait(false))
            return null;

        if (BinaryPrimitives.ReadUInt16LittleEndian(header) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2)) != IcoTypeIcon)
            return null;

        int count = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4));
        var directory = new byte[count * IcoEntrySize];
        if (!await TryReadExactlyAsync(ico, IcoHeaderSize, directory, cancellationToken).ConfigureAwait(false))
            return null;

        var entries = new (int Area, int BitCount, long Offset, int Size)[count];
        for (var i = 0; i < count; i++)
        {
            var entry = directory.AsSpan(i * IcoEntrySize, IcoEntrySize);
            // A width or height of 0 means 256.
            var width = entry[0] == 0 ? 256 : entry[0];
            var height = entry[1] == 0 ? 256 : entry[1];
            entries[i] = (width * height,
                BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]),
                BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]),
                (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]), int.MaxValue));
        }

        Array.Sort(entries, static (a, b) => a.Area != b.Area ? b.Area.CompareTo(a.Area) : b.BitCount.CompareTo(a.BitCount));

        var signature = new byte[PngSignature.Length];
        foreach (var (_, _, offset, size) in entries)
        {
            if (size <= PngSignature.Length || offset < 0 || offset + size > ico.Length)
                continue;

            if (!await TryReadExactlyAsync(ico, offset, signature, cancellationToken).ConfigureAwait(false)
                || !signature.AsSpan().SequenceEqual(PngSignature))
                continue;

            var png = new byte[size];
            if (await TryReadExactlyAsync(ico, offset, png, cancellationToken).ConfigureAwait(false))
                return png;
        }

        return null;
    }

    private static async Task<bool> TryReadExactlyAsync(Stream stream, long offset, byte[] buffer, CancellationToken cancellationToken)
    {
        stream.Position = offset;
        return await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false) == buffer.Length;
    }

    /// <summary>
    /// Replaces <paramref name="path"/> atomically (temporary file + rename) unless it already holds
    /// <paramref name="content"/>: pressing the button again does not touch the files, so the desktop does not reload them.
    /// </summary>
    private static async Task WriteIfChangedAsync(string path, byte[] content, UnixFileMode? mode, CancellationToken cancellationToken)
    {
        if (!await HasContentAsync(path, content, cancellationToken).ConfigureAwait(false))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var tempPath = path + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(tempPath, content, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, path, overwrite: true);
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }
        }

        if (mode is { } unixMode && !OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != unixMode)
            File.SetUnixFileMode(path, unixMode);
    }

    private static async Task<bool> HasContentAsync(string path, byte[] content, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != content.Length)
            return false;

        var existing = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return existing.AsSpan().SequenceEqual(content);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>An AppImage runs from a temporary mount: the launcher must start the AppImage file itself.</summary>
    private static string? ResolveExecutablePath() =>
        Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage ? appImage : Environment.ProcessPath;

    /// <summary><c>$XDG_DATA_HOME</c>, or <c>~/.local/share</c> when it is unset or not absolute (as the spec says).</summary>
    internal static string ResolveDataHome(string? xdgDataHome, string userProfile) =>
        !string.IsNullOrWhiteSpace(xdgDataHome) && Path.IsPathRooted(xdgDataHome)
            ? xdgDataHome
            : Path.Combine(userProfile, ".local", "share");

    private static string ResolveDataHome() =>
        ResolveDataHome(
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}
