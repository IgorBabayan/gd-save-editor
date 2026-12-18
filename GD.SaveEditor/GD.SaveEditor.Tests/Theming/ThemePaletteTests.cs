using Avalonia.Controls;
using Avalonia.Media;
using GD.SaveEditor.Presentation.ViewModels.Characters;
using GD.SaveEditor.Services.Saves.Models;
using GD.SaveEditor.Services.Theming;

namespace GD.SaveEditor.Tests.Theming;

/// <summary>
/// The palettes are compiled classes created by <see cref="ThemeService.CreatePalette"/> (Native AOT cannot load XAML
/// by its URI at run time), so a new theme needs a class and a case there.
/// </summary>
public sealed class ThemePaletteTests
{
    public static TheoryData<AppTheme> Themes => new(Enum.GetValues<AppTheme>());

    [Theory]
    [MemberData(nameof(Themes))]
    public void EveryTheme_HasAPalette_NamedAfterIt(AppTheme theme)
    {
        var palette = ThemeService.CreatePalette(theme);

        Assert.Equal($"{theme}Palette", palette.GetType().Name);
        Assert.NotEmpty(palette);
        Assert.All(palette.Values, value => Assert.IsAssignableFrom<IBrush>(value));
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void EveryPalette_DefinesTheSameKeys(AppTheme theme)
    {
        var expected = Keys(ThemeService.CreatePalette(AppTheme.DefaultNight));

        Assert.Equal(expected, Keys(ThemeService.CreatePalette(theme)));
    }

    [Fact]
    public void UnknownTheme_HasNoPalette()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ThemeService.CreatePalette((AppTheme)99));
    }

    [Fact]
    public void GetPalette_LoadsEachPaletteOnce()
    {
        var service = new ThemeService();

        var night = service.GetPalette(AppTheme.DefaultNight);

        Assert.Same(night, service.GetPalette(AppTheme.DefaultNight));
        Assert.NotSame(night, service.GetPalette(AppTheme.NightOwl));
    }

    /// <summary>The pill selectors (sex, difficulty) bind to this instead of reading <c>Label</c> by reflection.</summary>
    [Fact]
    public void ChoiceOption_ExposesItsLabelWithoutItsValueType()
    {
        IChoiceOption sex = new ChoiceOption<bool>("Female", false);
        IChoiceOption difficulty = new ChoiceOption<GameDifficulty>("Ultimate", GameDifficulty.Ultimate);

        Assert.Equal("Female", sex.Label);
        Assert.Equal("Ultimate", difficulty.Label);
    }

    private static List<string> Keys(IResourceDictionary palette) =>
        palette.Keys.Select(key => key.ToString()!).Order(StringComparer.Ordinal).ToList();
}
