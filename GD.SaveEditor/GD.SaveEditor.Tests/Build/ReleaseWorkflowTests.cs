using System.Text.RegularExpressions;
using GD.SaveEditor.Services.Updates;

namespace GD.SaveEditor.Tests.Build;

/// <summary>
/// The release workflow must run every test before it builds anything: each job other than <c>test</c> has to depend on
/// it, directly or through another job, so a failing test stops the build (manual runs included).
/// </summary>
public sealed partial class ReleaseWorkflowTests
{
    private static readonly Lazy<string> Workflow = new(() => File.ReadAllText(FindWorkflow()));

    [Fact]
    public void Workflow_CanBeStartedManually()
    {
        Assert.Matches(@"(?m)^\s+workflow_dispatch:", Workflow.Value);
    }

    [Fact]
    public void TestJob_RunsTheTestProject()
    {
        var jobs = ParseJobs(Workflow.Value);

        Assert.True(jobs.TryGetValue("test", out var test), "The workflow has no 'test' job.");
        Assert.Contains("dotnet test", test.Body);
        Assert.Contains("TEST_PROJECT", test.Body);
        Assert.Matches(@"(?m)^\s+TEST_PROJECT:\s*GD\.SaveEditor/GD\.SaveEditor\.Tests/GD\.SaveEditor\.Tests\.csproj\s*$", Workflow.Value);
        Assert.Empty(test.Needs);
    }

    [Fact]
    public void EveryOtherJob_WaitsForTheTests()
    {
        var jobs = ParseJobs(Workflow.Value);

        Assert.Contains("version", jobs.Keys);
        Assert.Contains("release", jobs.Keys);
        foreach (var name in jobs.Keys.Where(n => n != "test"))
            Assert.True(DependsOn(jobs, name, "test", []), $"Job '{name}' can start before the tests passed.");
    }

    [Fact]
    public void TestProjectFile_ExistsAtThePathTheWorkflowUses()
    {
        var root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(FindWorkflow())))!;

        Assert.True(File.Exists(Path.Combine(root, "GD.SaveEditor", "GD.SaveEditor.Tests", "GD.SaveEditor.Tests.csproj")));
    }

    [Fact]
    public void ReleaseJob_SignsEveryFileBeforePublishing()
    {
        var release = ParseJobs(Workflow.Value)["release"].Body;
        var sign = release.IndexOf("- name: Sign release files", StringComparison.Ordinal);
        var publish = release.IndexOf("softprops/action-gh-release", StringComparison.Ordinal);

        Assert.True(sign >= 0, "The release job does not sign the files.");
        Assert.True(sign < publish, "The files are published before they are signed.");
        Assert.Contains("${{ secrets.UPDATE_SIGNING_KEY }}", release);
        Assert.Contains("${{ secrets.UPDATE_PUBLIC_KEY || vars.UPDATE_PUBLIC_KEY }}", release);
        Assert.Contains("openssl dgst -sha256 -sign", release);
        Assert.Contains("openssl dgst -sha256 -verify", release);
        Assert.Contains("\"$file.sig\"", release);
        // The .sig files are uploaded together with the builds.
        Assert.Contains("files: dist/*", release);
    }

    [Fact]
    public void VersionJob_ChecksTheSigningKeysBeforeAnyBuild()
    {
        var jobs = ParseJobs(Workflow.Value);
        var version = jobs["version"].Body;
        var check = version.IndexOf("- name: Check update signing keys", StringComparison.Ordinal);

        Assert.True(check >= 0, "The version job does not check the signing keys.");
        Assert.True(check < version.IndexOf("- name: Compute version", StringComparison.Ordinal));
        Assert.Contains("${{ secrets.UPDATE_SIGNING_KEY }}", version);
        Assert.Contains("${{ secrets.UPDATE_PUBLIC_KEY || vars.UPDATE_PUBLIC_KEY }}", version);
        Assert.Contains("cmp -s", version);
        foreach (var build in new[] { "windows", "linux" })
            Assert.True(DependsOn(jobs, build, "version", []), $"Job '{build}' can start before the keys are checked.");
    }

    [Fact]
    public void Release_IsBuiltForWindowsAndLinuxOnly()
    {
        var jobs = ParseJobs(Workflow.Value);

        Assert.Equal(["version", "windows", "linux"], jobs["release"].Needs);
        Assert.Contains("RUNTIME: win-x64", jobs["windows"].Body);
        Assert.Contains("RUNTIME: linux-x64", jobs["linux"].Body);
        Assert.DoesNotMatch(@"(?i)macos|\bosx", Workflow.Value);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("release")]
    public void SigningKey_IsAcceptedAsPemOrBase64(string job)
    {
        var body = ParseJobs(Workflow.Value)[job].Body;

        Assert.Contains("base64 -d", body);
        Assert.Contains("openssl pkey -inform \"$signing_format\"", body);
    }

    [Theory]
    [InlineData("windows")]
    [InlineData("linux")]
    public void BuildJobs_EmbedTheUpdatePublicKeyBeforePublishing(string job)
    {
        var body = ParseJobs(Workflow.Value)[job].Body;
        var embed = body.IndexOf("- name: Embed update public key", StringComparison.Ordinal);
        var publish = body.IndexOf("dotnet publish", StringComparison.Ordinal);

        Assert.True(embed >= 0, $"Job '{job}' does not embed the update public key.");
        Assert.True(embed < publish, $"Job '{job}' embeds the update public key after publishing.");
        Assert.Contains("${{ secrets.UPDATE_PUBLIC_KEY || vars.UPDATE_PUBLIC_KEY }}", body);
        Assert.Contains("UPDATE_PUBLIC_KEY_FILE", body);
    }

    [Theory]
    [InlineData("windows")]
    [InlineData("linux")]
    public void BuildJobs_PublishNativeAot_AndCheckTheResult(string job)
    {
        var body = ParseJobs(Workflow.Value)[job].Body;
        var publish = body.IndexOf("dotnet publish", StringComparison.Ordinal);
        var check = body.IndexOf("- name: Check the native build", StringComparison.Ordinal);
        var upload = body.IndexOf("actions/upload-artifact", StringComparison.Ordinal);

        Assert.Contains("-p:PublishAot=true", body);
        Assert.DoesNotContain("PublishAot=false", body);
        // A JIT publish has GD.SaveEditor.dll next to the executable; the job must fail on it, not ship it.
        Assert.True(check > publish, $"Job '{job}' does not check the published files.");
        Assert.True(check < upload, $"Job '{job}' uploads the build before checking it.");
        Assert.Contains("this is not a Native AOT build", body);
        // Symbols of the native code stay out of the installer and the archive.
        Assert.Contains("*.pdb", body);
        Assert.Contains("*.dbg", body);
    }

    [Fact]
    public void LinuxJob_InstallsTheNativeToolchainBeforePublishing()
    {
        var body = ParseJobs(Workflow.Value)["linux"].Body;
        var toolchain = body.IndexOf("- name: Install the native toolchain", StringComparison.Ordinal);

        Assert.True(toolchain >= 0, "The linux job does not install the linker of the Native AOT compiler.");
        Assert.True(toolchain < body.IndexOf("dotnet publish", StringComparison.Ordinal));
        Assert.Matches(@"apt-get install [^\n]*\bclang\b[^\n]*\bzlib1g-dev\b", body);
    }

    [Fact]
    public void UpdatePublicKeyFile_IsTheOneTheProjectEmbeds()
    {
        var match = Regex.Match(Workflow.Value, @"(?m)^\s+UPDATE_PUBLIC_KEY_FILE:\s*(\S+)\s*$");
        Assert.True(match.Success, "The workflow has no UPDATE_PUBLIC_KEY_FILE.");
        Assert.Equal("GD.SaveEditor/GD.SaveEditor/UpdatePublicKey.pem", match.Groups[1].Value);

        var root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(FindWorkflow())))!;
        var project = File.ReadAllText(Path.Combine(root, "GD.SaveEditor", "GD.SaveEditor", "GD.SaveEditor.csproj"));
        Assert.Contains(
            $"<EmbeddedResource Include=\"UpdatePublicKey.pem\" LogicalName=\"{UpdateSignatureVerifier.EmbeddedKeyResourceName}\"",
            project);

        // Written by CI only; it must never be committed by accident.
        Assert.Contains(match.Groups[1].Value, File.ReadAllText(Path.Combine(root, ".gitignore")));
    }

    /// <summary>
    /// The first major version of each action that runs on Node.js 24. Older majors target the deprecated Node.js 20
    /// runtime, and every job that uses them gets a build warning.
    /// </summary>
    private static readonly Dictionary<string, int> Node24Majors = new(StringComparer.Ordinal)
    {
        ["actions/checkout"] = 5,
        ["actions/setup-dotnet"] = 5,
        ["actions/cache"] = 5,
        ["actions/upload-artifact"] = 6,
        ["actions/download-artifact"] = 7,
        ["softprops/action-gh-release"] = 3,
    };

    [Fact]
    public void EveryAction_RunsOnNode24()
    {
        var uses = ActionReference().Matches(Workflow.Value);

        Assert.NotEmpty(uses);
        foreach (Match use in uses)
        {
            var action = use.Groups["action"].Value;
            Assert.True(Node24Majors.TryGetValue(action, out var minimum),
                $"'{action}' is not in the Node.js 24 list: check its runtime and add it.");
            Assert.True(int.Parse(use.Groups["major"].Value) >= minimum,
                $"'{use.Value.Trim()}' targets Node.js 20; use v{minimum} or later.");
        }
    }

    private static bool DependsOn(IReadOnlyDictionary<string, Job> jobs, string job, string target, HashSet<string> seen)
    {
        if (!seen.Add(job) || !jobs.TryGetValue(job, out var info))
            return false;
        return info.Needs.Contains(target) || info.Needs.Any(n => DependsOn(jobs, n, target, seen));
    }

    /// <summary>The jobs under <c>jobs:</c> (indented by two spaces), with their body and <c>needs</c>.</summary>
    private static Dictionary<string, Job> ParseJobs(string yaml)
    {
        var jobsSection = yaml[(yaml.IndexOf("\njobs:", StringComparison.Ordinal) + 1)..];
        var matches = JobHeader().Matches(jobsSection);
        var jobs = new Dictionary<string, Job>();
        for (var i = 0; i < matches.Count; i++)
        {
            var start = matches[i].Index + matches[i].Length;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : jobsSection.Length;
            var body = jobsSection[start..end];
            jobs[matches[i].Groups[1].Value] = new Job(body, ParseNeeds(body));
        }

        return jobs;
    }

    private static IReadOnlyList<string> ParseNeeds(string body)
    {
        var match = Needs().Match(body);
        if (!match.Success)
            return [];
        return match.Groups[1].Value.Trim().Trim('[', ']')
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static string FindWorkflow()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, ".github", "workflows", "release-installer.yml");
            if (File.Exists(path))
                return path;
        }

        throw new FileNotFoundException("The release workflow (.github/workflows/release-installer.yml) was not found above the test folder.");
    }

    private sealed record Job(string Body, IReadOnlyList<string> Needs);

    [GeneratedRegex(@"(?m)^  ([A-Za-z_][\w-]*):\s*$")]
    private static partial Regex JobHeader();

    [GeneratedRegex(@"(?m)^    needs:\s*(.+)$")]
    private static partial Regex Needs();

    [GeneratedRegex(@"(?m)^\s+(?:-\s+)?uses:\s*(?<action>[\w.-]+/[\w.-]+)@v(?<major>\d+)\S*\s*$")]
    private static partial Regex ActionReference();
}
