using System.Text.RegularExpressions;

namespace GD.SaveEditor.Tests.Build;

/// <summary>
/// The releases are compiled ahead of time (Native AOT): no JIT and no reflection over members the compiler did not
/// see. The tests run on the JIT, where such code still works, so these checks keep it out of the project.
/// </summary>
public sealed partial class NativeAotTests
{
    private static readonly Lazy<string> Root = new(FindRepositoryRoot);

    private static string ProjectFolder => Path.Combine(Root.Value, "GD.SaveEditor", "GD.SaveEditor");

    private static readonly Lazy<string> Project =
        new(() => File.ReadAllText(Path.Combine(ProjectFolder, "GD.SaveEditor.csproj")));

    [Fact]
    public void Project_IsPublishedWithNativeAot()
    {
        Assert.Matches(@"<PublishAot>\s*true\s*</PublishAot>", Project.Value);
        // The speed of the editor matters more than the size of its executable.
        Assert.Matches(@"<OptimizationPreference>\s*Speed\s*</OptimizationPreference>", Project.Value);
    }

    [Fact]
    public void Project_HasNoReflectionBasedJson()
    {
        Assert.Matches(
            @"<JsonSerializerIsReflectionEnabledByDefault>\s*false\s*</JsonSerializerIsReflectionEnabledByDefault>",
            Project.Value);
    }

    [Theory]
    [InlineData("IL2026")] // RequiresUnreferencedCode: breaks when trimmed
    [InlineData("IL3050")] // RequiresDynamicCode: breaks without a JIT
    public void Project_FailsTheBuildOnCodeNativeAotCannotCompile(string warning)
    {
        var errors = Regex.Match(Project.Value, @"<WarningsAsErrors>([^<]*)</WarningsAsErrors>");

        Assert.True(errors.Success, "The project has no <WarningsAsErrors>.");
        Assert.Contains(warning, errors.Groups[1].Value.Split(';', StringSplitOptions.TrimEntries));
        Assert.DoesNotMatch($@"<NoWarn>[^<]*{warning}", Project.Value);
    }

    /// <summary>
    /// The XAML compiler accepts both, and both look the property up by name at run time: no build warning, and an
    /// empty control in the release.
    /// </summary>
    [Fact]
    public void Views_UseCompiledBindingsOnly()
    {
        var views = Directory.GetFiles(ProjectFolder, "*.axaml", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .ToList();

        Assert.NotEmpty(views);
        Assert.Matches(@"<AvaloniaUseCompiledBindingsByDefault>\s*true\s*</AvaloniaUseCompiledBindingsByDefault>", Project.Value);
        foreach (var view in views)
        {
            var xaml = File.ReadAllText(view);
            var name = Path.GetRelativePath(ProjectFolder, view);
            Assert.False(xaml.Contains("ReflectionBinding", StringComparison.Ordinal), $"{name} uses a ReflectionBinding.");
            Assert.False(CompiledBindingsOff().IsMatch(xaml), $"{name} turns compiled bindings off.");
        }
    }

    /// <summary><c>AvaloniaXamlLoader.Load(this)</c> is compiled; loading a file by its <c>avares://</c> URI is not.</summary>
    [Fact]
    public void Code_DoesNotLoadXamlByUri()
    {
        var sources = Directory.GetFiles(ProjectFolder, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .ToList();

        Assert.NotEmpty(sources);
        foreach (var source in sources)
        {
            Assert.False(XamlLoadedByUri().IsMatch(File.ReadAllText(source)),
                $"{Path.GetRelativePath(ProjectFolder, source)} loads XAML by URI at run time.");
        }
    }

    /// <summary>Updating an installation made before Native AOT must not leave the old .NET runtime files in it.</summary>
    [Fact]
    public void Installer_RemovesTheFilesOfTheJitBuilds()
    {
        var script = File.ReadAllText(Path.Combine(Root.Value, "installer", "GD.SaveEditor.iss"));
        var delete = script.IndexOf("[InstallDelete]", StringComparison.Ordinal);

        Assert.True(delete >= 0, "The installer has no [InstallDelete] section.");
        Assert.True(delete < script.IndexOf("[Files]", StringComparison.Ordinal));
        Assert.Contains(@"Type: files; Name: ""{app}\*.dll""", script);
        Assert.Contains(@"Type: files; Name: ""{app}\*.json""", script);
    }

    private static bool IsBuildOutput(string path)
    {
        var relative = Path.GetRelativePath(ProjectFolder, path);
        return relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
               || relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GD.SaveEditor", "GD.SaveEditor", "GD.SaveEditor.csproj")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("The repository root was not found above the test folder.");
    }

    [GeneratedRegex(@"x:CompileBindings\s*=\s*""False""", RegexOptions.IgnoreCase)]
    private static partial Regex CompiledBindingsOff();

    [GeneratedRegex(@"AvaloniaXamlLoader\s*\.\s*Load\s*\(\s*new\s+Uri")]
    private static partial Regex XamlLoadedByUri();
}
