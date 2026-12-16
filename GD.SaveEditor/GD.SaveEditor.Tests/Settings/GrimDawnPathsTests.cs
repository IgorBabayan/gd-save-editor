using GD.SaveEditor.Services.Settings;

namespace GD.SaveEditor.Tests.Settings;

public sealed class GrimDawnPathsTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("gd-home-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void GetLinuxSteamFolders_FindsNativeAndFlatpakSteam()
    {
        var link = CreateFolder(".steam", "steam");
        var native = CreateFolder(".local", "share", "Steam");
        var flatpak = CreateFolder(".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");

        Assert.Equal([link, native, flatpak], GrimDawnPaths.GetLinuxSteamFolders(_home));
    }

    [Fact]
    public void GetLinuxSteamFolders_IgnoresTheMacOSSteamFolder()
    {
        CreateFolder("Library", "Application Support", "Steam");

        Assert.Empty(GrimDawnPaths.GetLinuxSteamFolders(_home));
    }

    [Fact]
    public void GetLinuxSteamFolders_IsEmpty_WithoutAHomeFolder()
    {
        Assert.Empty(GrimDawnPaths.GetLinuxSteamFolders(string.Empty));
    }

    private string CreateFolder(params string[] parts) =>
        Directory.CreateDirectory(Path.Combine([_home, .. parts])).FullName;
}
