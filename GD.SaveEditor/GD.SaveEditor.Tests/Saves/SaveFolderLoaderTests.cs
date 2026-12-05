using GD.SaveEditor.Services.Saves;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.Saves;

public sealed class SaveFolderLoaderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static SaveFolderLoader CreateLoader() => new(new SaveFolderScanner(), new CharacterSaveParser(new NoGameTexts()));

    [Fact]
    public async Task LoadAsync_ReadsEveryCharacterInTheFolderOrder()
    {
        // Several copies, so the files are read side by side.
        var names = new[] { "_A", "_B", "_C", "_D", "_E", "_F" };
        for (var i = 0; i < names.Length; i++)
            _folder.CreateFile(Path.Combine("main", names[i], "player.gdc"), Fixtures.Read(i % 2 == 0 ? Fixtures.MitraSuric : Fixtures.DarthRevan));

        var content = await CreateLoader().LoadAsync(_folder.Combine("main"));

        Assert.Empty(content.Errors);
        Assert.Equal(names, content.Characters.Select(c => Path.GetFileName(Path.GetDirectoryName(c.FilePath))));

        var single = await CreateLoader().LoadCharacterAsync(Fixtures.MitraSuric);
        foreach (var character in content.Characters.Where((_, i) => i % 2 == 0))
        {
            Assert.Equal(single.CharacterName, character.CharacterName);
            Assert.Equal(single.Level, character.Level);
            Assert.Equal(single.RawData, character.RawData);
        }
    }

    [Fact]
    public async Task LoadAsync_ReportsUnreadableFilesInOrderAndKeepsTheOthers()
    {
        _folder.CreateFile(Path.Combine("main", "_A", "player.gdc"), [1, 2, 3]);
        _folder.CreateFile(Path.Combine("main", "_B", "player.gdc"), Fixtures.Read(Fixtures.DarthRevan));
        _folder.CreateFile(Path.Combine("main", "_C", "player.gdc"), [9]);

        var content = await CreateLoader().LoadAsync(_folder.Combine("main"));

        Assert.Equal("_B", Path.GetFileName(Path.GetDirectoryName(Assert.Single(content.Characters).FilePath)));
        Assert.Equal(["_A", "_C"], content.Errors.Select(e => Path.GetFileName(Path.GetDirectoryName(e.FilePath))));
    }

    [Fact]
    public async Task LoadAsync_StopsWhenCancelled()
    {
        _folder.CreateFile(Path.Combine("main", "_A", "player.gdc"), Fixtures.Read(Fixtures.MitraSuric));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateLoader().LoadAsync(_folder.Combine("main"), cts.Token));
    }

    [Fact]
    public async Task LoadAsync_ReturnsNothingForAnEmptyFolder()
    {
        Directory.CreateDirectory(_folder.Combine("main"));

        var content = await CreateLoader().LoadAsync(_folder.Combine("main"));

        Assert.Empty(content.Characters);
        Assert.Empty(content.Errors);
    }
}
