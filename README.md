# Grim Dawn Save Editor

**A free, open-source, cross-platform graphical save editor for Grim Dawn offline characters. Built with C#, .NET and Avalonia UI for Windows, Linux and macOS.**

[![Platforms](https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-blue)](https://github.com/IgorBabayan/gd-save-editor/releases) [![License](https://img.shields.io/badge/license-MIT-green)](LICENSE) [![Avalonia](https://img.shields.io/badge/UI-Avalonia-purple)](https://avaloniaui.net/) [![Release](https://img.shields.io/github/v/release/IgorBabayan/gd-save-editor)](https://github.com/IgorBabayan/gd-save-editor/releases/latest)

[Official website](https://igorbabayan.github.io/gd-save-editor/) · [Download](https://github.com/IgorBabayan/gd-save-editor/releases/latest) · [Download via GameDock](https://github.com/IgorBabayan/game-dock) · [Report an issue](https://github.com/IgorBabayan/gd-save-editor/issues)

Modify character stats, skill and devotion points, inventory, equipment, items, personal and shared stashes, crafting materials, rift gates and faction reputation in a visual desktop interface.

![Grim Dawn character save editor](docs/screenshots/character.png)

> [!IMPORTANT]
> Close Grim Dawn before editing saves. Keep an independent backup of your character and shared storage files. Steam Cloud may overwrite changes or report synchronization conflicts.

## Features

### Character editing
- Browse Softcore and Hardcore characters and filter self-found characters.
- Inspect character level, class, experience, equipment, health and energy.
- Edit identity, unlocked difficulty, attributes, iron bits, Crucible tributes and available skill, attribute and devotion points.
- Review changes and undo unsaved edits.

### Inventory, equipment and item builder
- Manage equipment and inventory using visual item grids and drag-and-drop.
- Search items by category and rarity; preview icons and tooltips.
- Create or modify items, including supported affixes, components, augments, crafting bonuses, relic bonuses, roll seeds and stack sizes.

![Grim Dawn item builder](docs/screenshots/item-builder.png)

<details><summary>Item browsing screenshots</summary>

![Item categories](docs/screenshots/item-categories.png)
![Item search](docs/screenshots/item-selection.png)

</details>

### Stash and crafting materials
- Edit personal storage and separate Softcore and Hardcore shared stashes.
- Add, move, modify or remove items.
- Adjust shared crafting material and component quantities for supported game versions.
- Undo unsaved inventory and stash changes separately.

![Grim Dawn stash editor](docs/screenshots/stash.png)

### Waypoints and faction reputation
- Unlock individual rift gates or groups of waypoints across Normal, Elite and Ultimate.
- Edit allied faction reputation and enemy infamy, individually or using presets.
- Discover supported expansion waypoints using local game archives.

![Waypoint editor](docs/screenshots/waypoints.png)
![Faction editor](docs/screenshots/factions.png)

### Additional tools
- Timestamped backups when writing supported save files.
- Game database generation for items, icons, tooltips and waypoints.
- Notification history, theme and game/save directory settings.
- Save with `Ctrl+S` and reload with `F5`.

## Download and installation

### GitHub Releases
Visit the [latest release](https://github.com/IgorBabayan/gd-save-editor/releases/latest) and choose the package for your operating system, if available. Follow the release-specific installation instructions.

### GameDock
Use [GameDock](https://github.com/IgorBabayan/game-dock), the companion launcher, to discover and install the editor where supported. See the launcher's documentation for platform availability.

## Supported platforms

The Avalonia-based application targets Windows, Linux and macOS. Published packages and architectures may vary by release. Grim Dawn itself is a separate application; Linux and macOS players may use compatibility layers to run the game.

## Getting started
1. Exit Grim Dawn and back up your saves.
2. Launch the editor and configure the save folder and game installation folder if necessary.
3. Generate the game database before editing items or waypoints.
4. Select a character and make changes in the appropriate editor tab.
5. Save changes, start the game and verify the results.

## Save file locations

Typical Windows local save directory: `%USERPROFILE%\Documents\My Games\Grim Dawn\save`.

Steam Cloud saves may be under `Steam/userdata/<Steam user ID>/219990/remote/save`. On Linux with Proton, local Windows-style saves may be inside the game's `steamapps/compatdata/219990/pfx` prefix. Paths vary by Steam library and compatibility setup. On macOS, locate the save directory in your game environment and select it manually.

| File | Contents |
|---|---|
| `player.gdc` | Character, equipment, inventory and personal stash |
| `transfer.gst` / `transfer.gsh` | Softcore / Hardcore shared stash |
| `reagents.gst` / `reagents.gsh` | Softcore / Hardcore shared materials |

Shared storage edits affect other characters using that storage. Restore an original backup to reverse changes already written to disk.

## Game database and expansions

The database generator reads game records and resources for item names, icons and waypoints. Supported content includes the base game, Ashes of Malmouth, Forgotten Gods and Fangs of Asterkarn where the corresponding game data and save format are supported. Expansion waypoints require local `Levels.arc` archives. Regenerate the database following game updates if records are missing or outdated.

## Build from source

Install the [.NET SDK](https://dotnet.microsoft.com/download) matching the repository's target framework (previously .NET 10), then run:

```bash
git clone https://github.com/IgorBabayan/gd-save-editor.git
cd gd-save-editor
dotnet build GD.SaveEditor/GD.SaveEditor.sln
```

Consult project files and release workflows for platform-specific packaging requirements.

## FAQ

**Is Grim Dawn Save Editor free?** Yes, the source code is available under the MIT license.

**Can I edit items and character points?** Yes, the editor supports character attributes, available points, inventory and supported item properties.

**Does it run on Linux?** The Avalonia application targets Linux as well as Windows and macOS. Check Releases for available packages.

**Can I edit while the game is running?** No. Exit the game first to avoid it overwriting your changes.

## Feedback and related projects

Report bugs or suggest improvements on [GitHub Issues](https://github.com/IgorBabayan/gd-save-editor/issues). Include your platform, app version and game version, but do not post private save data unless needed and safe to share.

- [GameDock](https://github.com/IgorBabayan/game-dock) — game utility launcher.
- [Last Epoch Save Editor](https://github.com/IgorBabayan/le-save-editor) — related save editing utility.

## License and disclaimer

[MIT License](LICENSE). This independent fan-made utility is not affiliated with or endorsed by Crate Entertainment. Grim Dawn and its assets belong to their respective owners. Use only with your own offline saves and at your own risk.
