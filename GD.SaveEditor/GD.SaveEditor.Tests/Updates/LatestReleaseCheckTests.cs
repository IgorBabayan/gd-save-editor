using System.IO;
using System.Net;
using System.Net.Http;
using GD.SaveEditor.Services.Updates;

namespace GD.SaveEditor.Tests.Updates;

/// <summary>Finding a newer release without spending GitHub's 60 anonymous API requests an hour.</summary>
public sealed class LatestReleaseCheckTests
{
    private const string LatestUrl = "https://github.com/IgorBabayan/gd-save-editor/releases/latest";
    private const string ApiTagsUrl = "https://api.github.com/repos/IgorBabayan/gd-save-editor/releases/tags/";

    [Fact]
    public async Task SameVersion_UsesOnlyTheRedirect_AndNoApiRequest()
    {
        // Installed 1.0.87, latest release 1.0.87: the API is never asked
        var network = new FakeNetwork { Latest = Redirect("v1.0.87") };
        using var service = Create(network, new Version(1, 0, 87, 0));

        Assert.Null(await service.CheckForUpdateAsync());
        Assert.Equal([$"HEAD {LatestUrl}"], network.Requests);
    }

    [Fact]
    public async Task OlderLatest_ReturnsNull_WithoutApiRequest()
    {
        var network = new FakeNetwork { Latest = Redirect("v1.0.80") };
        using var service = Create(network, new Version(1, 0, 87));

        Assert.Null(await service.CheckForUpdateAsync());
        Assert.Single(network.Requests);
    }

    [Fact]
    public async Task NewerTag_ReadsThatReleaseFromTheApi()
    {
        var network = new FakeNetwork { Latest = Redirect("v1.0.88") };
        using var service = Create(network, new Version(1, 0, 87));

        await service.CheckForUpdateAsync();

        Assert.Equal([$"HEAD {LatestUrl}", $"GET {ApiTagsUrl}v1.0.88"], network.Requests);
    }

    [Fact]
    public async Task Probe_AsksForTheHtmlPage()
    {
        // For JSON github.com answers /releases/latest itself instead of redirecting to the tag
        var network = new FakeNetwork { Latest = Redirect("v1.0.87") };
        using var service = Create(network, new Version(1, 0, 87));

        await service.CheckForUpdateAsync();

        Assert.Equal("text/html", network.FirstAccept);
    }

    [Fact]
    public async Task FollowedRedirect_TagIsReadFromTheFinalUrl()
    {
        var network = new FakeNetwork { Latest = Redirect("v1.0.88"), FollowRedirects = true };
        using var service = Create(network, new Version(1, 0, 87));

        await service.CheckForUpdateAsync();

        Assert.Equal($"GET {ApiTagsUrl}v1.0.88", network.Requests[^1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task RateLimitedApi_ThrowsAReadableMessage(HttpStatusCode status)
    {
        var network = new FakeNetwork { Latest = Redirect("v1.0.88"), Api = () => new HttpResponseMessage(status) };
        using var service = Create(network, new Version(1, 0, 87));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => service.CheckForUpdateAsync());

        Assert.Equal(GitHubUpdateService.RateLimitedMessage, ex.Message);
        Assert.Equal(status, ex.StatusCode);
    }

    [Fact]
    public async Task RateLimitedProbe_ThrowsAReadableMessage()
    {
        var network = new FakeNetwork { Latest = () => new HttpResponseMessage(HttpStatusCode.TooManyRequests) };
        using var service = Create(network, new Version(1, 0, 87));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => service.CheckForUpdateAsync());

        Assert.Equal(GitHubUpdateService.RateLimitedMessage, ex.Message);
    }

    [Fact]
    public async Task NothingPublished_ReturnsNull()
    {
        // Without releases /releases/latest redirects to the plain /releases page
        var network = new FakeNetwork
        {
            Latest = () => new HttpResponseMessage(HttpStatusCode.Found)
                { Headers = { Location = new Uri("https://github.com/IgorBabayan/gd-save-editor/releases") } }
        };
        using var service = Create(network, new Version(1, 0, 87));

        Assert.Null(await service.CheckForUpdateAsync());
        Assert.Single(network.Requests);
    }

    [Fact]
    public async Task UnknownRepository_ReturnsNull()
    {
        var network = new FakeNetwork { Latest = () => new HttpResponseMessage(HttpStatusCode.NotFound) };
        using var service = Create(network, new Version(1, 0, 87));

        Assert.Null(await service.CheckForUpdateAsync());
    }

    [Theory]
    [InlineData("https://github.com/IgorBabayan/gd-save-editor/releases/tag/v1.0.87", "v1.0.87")]
    [InlineData("https://github.com/IgorBabayan/gd-save-editor/releases/tag/v1.0.87/", "v1.0.87")]
    [InlineData("/IgorBabayan/gd-save-editor/releases/tag/1.2.3", "1.2.3")]
    [InlineData("https://github.com/IgorBabayan/gd-save-editor/releases", null)]
    [InlineData("https://github.com/IgorBabayan/gd-save-editor/releases/tag/", null)]
    public void ParseReleaseTag_ReadsTheTagFromTheRedirect(string location, string? expected) =>
        Assert.Equal(expected, GitHubUpdateService.ParseReleaseTag(new Uri(location, UriKind.RelativeOrAbsolute)));

    [Fact]
    public void ParseReleaseTag_NoLocation_ReturnsNull() => Assert.Null(GitHubUpdateService.ParseReleaseTag(null));

    private static GitHubUpdateService Create(FakeNetwork network, Version current) =>
        new(network, current);

    private static Func<HttpResponseMessage> Redirect(string tag) => () => new HttpResponseMessage(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri($"https://github.com/IgorBabayan/gd-save-editor/releases/tag/{tag}") }
    };

    private sealed class FakeNetwork : HttpMessageHandler
    {
        public Func<HttpResponseMessage>? Latest { get; init; }

        public Func<HttpResponseMessage>? Api { get; init; }

        public bool FollowRedirects { get; init; }

        public List<string> Requests { get; } = [];

        public string? FirstAccept { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.AbsoluteUri;
            Requests.Add($"{request.Method} {uri}");

            if (uri == LatestUrl && request.Method == HttpMethod.Head)
            {
                FirstAccept ??= request.Headers.Accept.ToString();
                var response = Latest?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.InternalServerError);
                if (FollowRedirects && response.Headers.Location is { } location)
                {
                    // What HttpClient does on its own: the final response carries the redirected request
                    request.RequestUri = location;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request });
                }

                return Task.FromResult(response);
            }

            if (uri.StartsWith(ApiTagsUrl, StringComparison.Ordinal))
                return Task.FromResult(Api?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"tag_name":"v1.0.88","draft":false,"prerelease":false,"assets":[]}""")
                });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
