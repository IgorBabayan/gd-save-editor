using System.Buffers.Binary;
using GD.SaveEditor.Services.Desktop;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.Desktop;

public sealed class LinuxDesktopEntryServiceTests : IDisposable
{
    private const string Executable = "/opt/GD Save Editor/GD.SaveEditor";

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private LinuxDesktopEntryService CreateService(Func<Stream>? openIcon = null, string? executable = Executable) =>
        new(_folder.Path, () => executable, openIcon ?? (() => new MemoryStream(BuildIco())));

    [Fact]
    public async Task Create_WritesTheDesktopFileAndTheIcon()
    {
        var service = CreateService();

        var path = await service.CreateAsync();

        Assert.Equal(_folder.Combine("applications", "gd-save-editor.desktop"), path);
        var content = await File.ReadAllTextAsync(path);
        Assert.StartsWith("[Desktop Entry]\n", content);
        Assert.Contains("Type=Application\n", content);
        Assert.Contains("Name=GD Save Editor\n", content);
        Assert.Contains("Exec=\"/opt/GD Save Editor/GD.SaveEditor\"\n", content);
        Assert.Contains($"Icon={service.IconFilePath}\n", content);
        Assert.Contains("Categories=Game;\n", content);
        Assert.Contains("StartupWMClass=GD.SaveEditor\n", content);
        Assert.DoesNotContain("\r", content);

        // The largest PNG of the icon is the menu icon.
        Assert.Equal(Png(256, 0xAB), await File.ReadAllBytesAsync(service.IconFilePath));

        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public async Task Create_Again_DoesNotRewriteUnchangedFiles()
    {
        var service = CreateService();
        var path = await service.CreateAsync();

        var written = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);
        File.SetLastWriteTimeUtc(service.IconFilePath, written);

        await service.CreateAsync();

        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(service.IconFilePath));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task Create_ReplacesAnEntryThatPointsAtAnotherExecutable()
    {
        var path = await CreateService(executable: "/old/GD.SaveEditor").CreateAsync();

        await CreateService(executable: "/new/GD.SaveEditor").CreateAsync();

        var content = await File.ReadAllTextAsync(path);
        Assert.Contains("Exec=\"/new/GD.SaveEditor\"\n", content);
        Assert.DoesNotContain("/old/", content);
    }

    [Fact]
    public async Task Create_Throws_WhenTheExecutableIsUnknown()
    {
        var service = CreateService(executable: null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync());
        Assert.False(Directory.Exists(_folder.Combine("applications")));
    }

    [Fact]
    public async Task Create_Throws_WhenTheIconHasNoPng()
    {
        var service = CreateService(() => new MemoryStream([1, 2, 3]));

        await Assert.ThrowsAsync<InvalidDataException>(() => service.CreateAsync());
        Assert.False(File.Exists(service.DesktopFilePath));
    }

    [Theory]
    [InlineData("/opt/gd/GD.SaveEditor", "\"/opt/gd/GD.SaveEditor\"")]
    [InlineData("/home/u/my games/GD.SaveEditor", "\"/home/u/my games/GD.SaveEditor\"")]
    // Exec quoting escapes " ` $ \ with a backslash and doubles %; the key file then doubles every backslash.
    [InlineData("/a\"b", "\"/a\\\\\"b\"")]
    [InlineData("/a$b`c", "\"/a\\\\$b\\\\`c\"")]
    [InlineData("/a\\b", "\"/a\\\\\\\\b\"")]
    [InlineData("/100%/gd", "\"/100%%/gd\"")]
    public void QuoteExecArgument_FollowsTheDesktopEntrySpecification(string path, string expected) =>
        Assert.Equal(expected, LinuxDesktopEntryService.QuoteExecArgument(path));

    [Theory]
    [InlineData("/xdg/data", "/home/u", "/xdg/data")]
    [InlineData(null, "/home/u", "/home/u/.local/share")]
    [InlineData("", "/home/u", "/home/u/.local/share")]
    // Relative values are invalid and must be ignored.
    [InlineData("relative/data", "/home/u", "/home/u/.local/share")]
    public void ResolveDataHome_UsesXdgDataHome_OnlyWhenAbsolute(string? xdgDataHome, string profile, string expected) =>
        Assert.Equal(
            expected.Replace('/', Path.DirectorySeparatorChar),
            LinuxDesktopEntryService.ResolveDataHome(xdgDataHome, profile).Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public async Task ExtractLargestPng_PicksTheBiggestPngImage()
    {
        var png = await LinuxDesktopEntryService.ExtractLargestPngAsync(new MemoryStream(BuildIco()));

        Assert.Equal(Png(256, 0xAB), png);
    }

    [Fact]
    public async Task ExtractLargestPng_SkipsBitmapImages()
    {
        // The 256px image is a BMP (no PNG signature): the next PNG is used.
        var ico = BuildIco((256, Bitmap(64)), (48, Png(48, 0x30)), (32, Png(32, 0x20)));

        var png = await LinuxDesktopEntryService.ExtractLargestPngAsync(new MemoryStream(ico));

        Assert.Equal(Png(48, 0x30), png);
    }

    [Fact]
    public async Task ExtractLargestPng_ReadsNonSeekableStreams()
    {
        var png = await LinuxDesktopEntryService.ExtractLargestPngAsync(new ForwardOnlyStream(BuildIco()));

        Assert.Equal(Png(256, 0xAB), png);
    }

    [Fact]
    public async Task ExtractLargestPng_ReturnsNull_ForEntriesOutsideTheFile()
    {
        var ico = BuildIco((256, Png(256, 0xAB)));
        // Size of the only entry now points past the end of the file.
        BinaryPrimitives.WriteUInt32LittleEndian(ico.AsSpan(6 + 8), 1_000_000);

        Assert.Null(await LinuxDesktopEntryService.ExtractLargestPngAsync(new MemoryStream(ico)));
    }

    [Fact]
    public async Task ExtractLargestPng_ReadsTheApplicationIcon()
    {
        var path = Path.Combine(FindProjectFolder(), "App.ico");
        await using var ico = File.OpenRead(path);

        var png = await LinuxDesktopEntryService.ExtractLargestPngAsync(ico);

        Assert.NotNull(png);
        Assert.True(png.AsSpan().StartsWith(PngSignature));
        // IHDR width and height: the menu gets the 256px image.
        Assert.Equal(256u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(256u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)));
    }

    [Fact]
    public async Task NullService_IsNotSupported()
    {
        var service = new NullDesktopEntryService();

        Assert.False(service.IsSupported);
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => service.CreateAsync());
    }

    private static byte[] BuildIco() => BuildIco((32, Png(32, 0x20)), (256, Png(256, 0xAB)), (48, Png(48, 0x30)));

    /// <summary>An .ico file with the given images (size 256 is stored as 0, as in real icons).</summary>
    private static byte[] BuildIco(params (int Size, byte[] Data)[] images)
    {
        var offset = 6 + 16 * images.Length;
        using var stream = new MemoryStream();
        var header = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)images.Length);
        stream.Write(header);

        foreach (var (size, data) in images)
        {
            var entry = new byte[16];
            entry[0] = entry[1] = (byte)(size >= 256 ? 0 : size);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(6), 32);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8), (uint)data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(12), (uint)offset);
            stream.Write(entry);
            offset += data.Length;
        }

        foreach (var (_, data) in images)
            stream.Write(data);

        return stream.ToArray();
    }

    private static byte[] Png(int size, byte fill) => [.. PngSignature, .. Enumerable.Repeat(fill, size)];

    private static byte[] Bitmap(int length) => [40, 0, 0, 0, .. new byte[length]];

    private static string FindProjectFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "GD.SaveEditor", "App.ico");
            if (File.Exists(candidate))
                return Path.GetDirectoryName(candidate)!;
        }

        throw new DirectoryNotFoundException("GD.SaveEditor project folder not found.");
    }

    /// <summary>Like an asset stream that cannot seek.</summary>
    private sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}
