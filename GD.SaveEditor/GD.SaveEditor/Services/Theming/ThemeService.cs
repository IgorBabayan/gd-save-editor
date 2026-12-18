using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using GD.SaveEditor.Themes.Colors;

namespace GD.SaveEditor.Services.Theming;

public sealed class ThemeService : IThemeService
{
    private readonly Dictionary<AppTheme, IResourceDictionary> _cache = new();

    /// <summary>The palette currently merged into the application resources.</summary>
    private IResourceProvider? _applied;

    public AppTheme CurrentTheme { get; private set; } = AppTheme.DefaultNight;

    public void Apply(AppTheme theme)
    {
        if (!Enum.IsDefined(theme))
            theme = AppTheme.DefaultNight;

        if (Application.Current is not { } app)
            return;

        var dictionaries = app.Resources.MergedDictionaries;
        var palette = GetPalette(theme);

        // The palette is the first merged dictionary (App.axaml); it must come before the dictionaries using its brushes.
        var index = _applied is not null ? dictionaries.IndexOf(_applied) : 0;
        if (index < 0)
            index = 0;

        if (dictionaries.Count > index && !ReferenceEquals(dictionaries[index], palette))
            dictionaries[index] = palette;
        else if (dictionaries.Count == 0)
            dictionaries.Add(palette);

        _applied = palette;
        // Fluent parts (drop-downs, tooltips, the text caret) follow the palette's brightness.
        app.RequestedThemeVariant = theme == AppTheme.DefaultLight ? ThemeVariant.Light : ThemeVariant.Dark;
        CurrentTheme = theme;
    }

    public IResourceDictionary GetPalette(AppTheme theme)
    {
        if (!_cache.TryGetValue(theme, out var palette))
        {
            palette = CreatePalette(theme);
            _cache[theme] = palette;
        }

        return palette;
    }

    /// <summary>
    /// A new instance of the palette of <paramref name="theme"/>. The palettes are compiled classes
    /// (<c>Themes/Colors/Palettes.cs</c>): loading their XAML by URI at run time needs reflection, which Native AOT
    /// does not have.
    /// </summary>
    internal static ResourceDictionary CreatePalette(AppTheme theme) => theme switch
    {
        AppTheme.DefaultLight => new DefaultLightPalette(),
        AppTheme.DefaultNight => new DefaultNightPalette(),
        AppTheme.NightOwl => new NightOwlPalette(),
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, "The theme has no palette.")
    };
}
