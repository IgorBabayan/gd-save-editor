using System.Buffers.Binary;
using System.Net;
using System.Text;
using GD.SaveEditor.Services.GameData;
using GD.SaveEditor.Services.GameData.Archives;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.GameData;

public sealed class GameFileProviderTests : IDisposable
{
    private static readonly GameFile Texts = GameFile.All.First(f => f.RelativePath == "gdx1/resources/Text_EN.arc");
    private static readonly GameFile Levels = GameFile.All.First(f => f.RelativePath == "gdx3/resources/Levels.arc");

    private readonly TempFolder _folder = new();
    private readonly FakeSite _site = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task GetAsync_UsesTheGameFolderWithoutAnyRequest()
    {
        var installed = _folder.CreateFile("game/gdx1/resources/Text_EN.arc", ArcHeader());

        var (file, failure) = await CreateProvider().GetAsync(Texts, null, CancellationToken.None);

        Assert.Null(failure);
        Assert.Equal(GameFileOrigin.GameFolder, file!.Origin);
        Assert.Equal(Path.GetFullPath(installed), Path.GetFullPath(file.LocalPath));
        Assert.Null(file.FailureReason);
        Assert.Equal(0, _site.Requests);
    }

    [Fact]
    public async Task GetAsync_DownloadsAFileTheGameFolderDoesNotHave()
    {
        _site.Respond = () => new ByteArrayContent(ArcHeader());

        var (file, _) = await CreateProvider().GetAsync(Texts, null, CancellationToken.None);

        Assert.Equal(GameFileOrigin.Downloaded, file!.Origin);
        Assert.Equal(ArcHeader(), File.ReadAllBytes(file.LocalPath));
        Assert.Equal(1, _site.Requests);
    }

    [Fact]
    public async Task GetAsync_UsesAnEarlierDownloadWhenTheSiteReturnsAWebPage()
    {
        _folder.CreateFile("downloads/gdx1/resources/Text_EN.arc", ArcHeader());

        var (file, _) = await CreateProvider().GetAsync(Texts, null, CancellationToken.None);

        Assert.Equal(GameFileOrigin.EarlierDownload, file!.Origin);
        Assert.Contains("web page", file.FailureReason);
    }

    [Fact]
    public async Task GetAsync_SaysWhyAFileIsNotAvailable()
    {
        var (file, failure) = await CreateProvider().GetAsync(Texts, null, CancellationToken.None);

        Assert.Null(file);
        Assert.Contains("web page", failure);
        Assert.Contains("game folder", failure);
    }

    [Fact]
    public async Task GetAsync_NeverDownloadsTheLevels()
    {
        var (file, failure) = await CreateProvider().GetAsync(Levels, null, CancellationToken.None);

        Assert.Null(file);
        Assert.Contains("only read from the game folder", failure);
        Assert.Equal(0, _site.Requests);
    }

    private GameFileProvider CreateProvider() => new(
        new FakeSettings(_folder.Path),
        new Lazy<HttpClient>(() => new HttpClient(_site)),
        _folder.Combine("downloads"),
        () => _folder.Combine("game"));

    private static byte[] ArcHeader()
    {
        var bytes = new byte[28];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, ArcReader.Magic);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), ArcReader.SupportedVersion);
        return bytes;
    }

    /// <summary>Answers like GrimTools, with its web page, unless <see cref="Respond"/> is replaced.</summary>
    private sealed class FakeSite : HttpMessageHandler
    {
        public int Requests { get; private set; }

        public Func<HttpContent> Respond { get; set; } = () => new StringContent("<html></html>", Encoding.UTF8, "text/html");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = Respond() });
        }
    }
}
