using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GD.SaveEditor.Themes.Colors;

// One class per palette file (x:Class in the .axaml), so a palette is created with `new` and filled by its compiled
// XAML. AvaloniaXamlLoader.Load(Uri) finds the XAML by name at run time, which Native AOT (no reflection) cannot do.
// A new theme needs: the .axaml with x:Class, its class here, and its case in ThemeService.CreatePalette.

/// <summary>"Default light" palette (<c>DefaultLight.axaml</c>).</summary>
public sealed class DefaultLightPalette : ResourceDictionary
{
    public DefaultLightPalette() => AvaloniaXamlLoader.Load(this);
}

/// <summary>"Default night" palette (<c>DefaultNight.axaml</c>).</summary>
public sealed class DefaultNightPalette : ResourceDictionary
{
    public DefaultNightPalette() => AvaloniaXamlLoader.Load(this);
}

/// <summary>"Night owl" palette (<c>NightOwl.axaml</c>).</summary>
public sealed class NightOwlPalette : ResourceDictionary
{
    public NightOwlPalette() => AvaloniaXamlLoader.Load(this);
}
