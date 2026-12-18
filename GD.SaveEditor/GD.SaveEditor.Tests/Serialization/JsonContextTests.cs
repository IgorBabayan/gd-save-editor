using System.Text.Json;
using GD.SaveEditor.Services.Notifications;
using GD.SaveEditor.Services.Serialization;
using GD.SaveEditor.Services.Settings;
using GD.SaveEditor.Services.Theming;
using GD.SaveEditor.Services.Updates;

namespace GD.SaveEditor.Tests.Serialization;

/// <summary>
/// settings.json, notifications.json and the GitHub answers go through source generated JSON metadata (Native AOT has
/// no reflection based serializer). The files written by the earlier builds must still be read, unchanged.
/// </summary>
public sealed class JsonContextTests
{
    private static readonly string NewLine = Environment.NewLine;

    [Fact]
    public void Settings_AreWrittenIndented_WithTheThemeByName()
    {
        var settings = new AppSettings
        {
            Theme = AppTheme.NightOwl,
            SaveFolderPath = "/saves/main",
            AutoUpdate = false,
            RestartDelaySeconds = 7
        };

        var json = JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings);

        Assert.Equal(
            "{" + NewLine +
            "  \"Theme\": \"NightOwl\"," + NewLine +
            "  \"SaveFolderPath\": \"/saves/main\"," + NewLine +
            "  \"GameFolderPath\": null," + NewLine +
            "  \"AutoUpdate\": false," + NewLine +
            "  \"RestartDelaySeconds\": 7" + NewLine +
            "}",
            json);
        Assert.Equal(settings, JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings));
    }

    [Fact]
    public void Settings_MissingValues_KeepTheirDefaults()
    {
        var settings = JsonSerializer.Deserialize("""{ "SaveFolderPath": "C:\\Saves" }""", AppJsonContext.Default.AppSettings);

        Assert.Equal(new AppSettings { SaveFolderPath = @"C:\Saves" }, settings);
        Assert.Equal(AppTheme.DefaultNight, settings!.Theme);
        Assert.True(settings.AutoUpdate);
        Assert.Equal(5, settings.RestartDelaySeconds);
    }

    [Theory]
    [InlineData("\"DefaultLight\"", AppTheme.DefaultLight)]
    [InlineData("\"nightowl\"", AppTheme.NightOwl)] // names are not case sensitive, as before
    [InlineData("0", AppTheme.DefaultLight)] // and numbers are still accepted
    public void Settings_ThemeIsReadTheWayTheEarlierBuildsWroteIt(string value, AppTheme expected)
    {
        var settings = JsonSerializer.Deserialize($$"""{ "Theme": {{value}} }""", AppJsonContext.Default.AppSettings);

        Assert.Equal(expected, settings!.Theme);
    }

    [Fact]
    public void Settings_UnknownTheme_IsAJsonException()
    {
        // JsonSettingsService falls back to the default settings on a JsonException.
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize("""{ "Theme": "Solarized" }""", AppJsonContext.Default.AppSettings));
    }

    [Fact]
    public void Notifications_RoundTrip_WithEveryStoredValue()
    {
        var id = Guid.Parse("0b0e2a0e-5d2f-4b77-9a55-0c1d2e3f4a5b");
        var createdAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(2));
        IEnumerable<Notification> notifications =
        [
            new(id, "Saved", "MitraSuric", NotificationSeverity.Success, createdAt, isRead: true),
            new("No message", null, NotificationSeverity.Error)
        ];

        var json = JsonSerializer.Serialize(notifications, AppJsonContext.Default.IEnumerableNotification);
        var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Default.ListNotification)!;

        Assert.Equal(2, loaded.Count);
        Assert.Equal(id, loaded[0].Id);
        Assert.Equal("Saved", loaded[0].Title);
        Assert.Equal("MitraSuric", loaded[0].Message);
        Assert.Equal(NotificationSeverity.Success, loaded[0].Severity);
        Assert.Equal(createdAt, loaded[0].CreatedAt);
        Assert.True(loaded[0].IsRead);
        Assert.Null(loaded[1].Message);
        Assert.Equal(NotificationSeverity.Error, loaded[1].Severity);
        Assert.False(loaded[1].IsRead);
    }

    [Fact]
    public void Notifications_AreWrittenInTheFormatOfTheEarlierBuilds()
    {
        var notification = new Notification(
            Guid.Parse("0b0e2a0e-5d2f-4b77-9a55-0c1d2e3f4a5b"), "Saved", null, NotificationSeverity.Warning,
            new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(2)), isRead: false);

        var json = JsonSerializer.Serialize<IEnumerable<Notification>>([notification], AppJsonContext.Default.IEnumerableNotification);

        // The values derived from the stored ones (HasMessage, CreatedAtLocal) are not written.
        Assert.Equal(
            "[" + NewLine +
            "  {" + NewLine +
            "    \"Id\": \"0b0e2a0e-5d2f-4b77-9a55-0c1d2e3f4a5b\"," + NewLine +
            "    \"Title\": \"Saved\"," + NewLine +
            "    \"Message\": null," + NewLine +
            "    \"Severity\": \"Warning\"," + NewLine +
            "    \"CreatedAt\": \"2026-12-01T10:00:00+02:00\"," + NewLine +
            "    \"IsRead\": false" + NewLine +
            "  }" + NewLine +
            "]",
            json);
    }

    [Fact]
    public void Notification_StillReportsItsChanges()
    {
        var notification = new Notification("Saved", null, NotificationSeverity.Info);
        var changed = new List<string?>();
        notification.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        notification.IsRead = true;
        notification.IsRead = true; // no change, no event
        notification.CreatedAt = notification.CreatedAt.AddMinutes(1);

        Assert.Equal(
            [nameof(Notification.IsRead), nameof(Notification.CreatedAt), nameof(Notification.CreatedAtLocal)],
            changed);
    }

    [Fact]
    public void GitHubRelease_IsReadFromSnakeCaseNames()
    {
        const string json = """
            {
              "tag_name": "v1.0.88",
              "html_url": "https://github.com/IgorBabayan/gd-save-editor/releases/tag/v1.0.88",
              "draft": false,
              "prerelease": true,
              "unknown_field": 1,
              "assets": [
                {
                  "name": "GD.SaveEditor-Setup-1.0.88.exe",
                  "browser_download_url": "https://example.invalid/setup.exe",
                  "size": 12345678901,
                  "digest": "sha256:abcd"
                }
              ]
            }
            """;

        var release = JsonSerializer.Deserialize(json, GitHubJsonContext.Default.ReleaseDto)!;

        Assert.Equal("v1.0.88", release.TagName);
        Assert.Equal("https://github.com/IgorBabayan/gd-save-editor/releases/tag/v1.0.88", release.HtmlUrl);
        Assert.False(release.Draft);
        Assert.True(release.Prerelease);
        var asset = Assert.Single(release.Assets!);
        Assert.Equal(
            new GitHubUpdateService.AssetDto("GD.SaveEditor-Setup-1.0.88.exe", "https://example.invalid/setup.exe", 12345678901, "sha256:abcd"),
            asset);
    }

    /// <summary>A type missing from a context is found here instead of in the release build.</summary>
    [Theory]
    [InlineData(typeof(AppSettings))]
    [InlineData(typeof(List<Notification>))]
    [InlineData(typeof(IEnumerable<Notification>))]
    public void AppContext_KnowsEveryTypeTheEditorStores(Type type)
    {
        Assert.NotNull(AppJsonContext.Default.GetTypeInfo(type));
    }
}
