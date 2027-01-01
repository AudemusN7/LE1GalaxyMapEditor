# LE1 Galaxy Map Editor

Edit the galaxy map in *Mass Effect Legendary Edition* (LE1). Move planets around, add new systems, change relay routes and write planet descriptions.

[Download the editor](https://github.com/AudemusN7/LE1GalaxyMapEditor/releases) · [Make your first edit](docs/GETTING-STARTED.md) · [Keyboard shortcuts](docs/SHORTCUTS-AND-GESTURES.md)

![The Milky Way with the Serpent Nebula selected and relay routes shown in red](docs/images/galaxy-selection.png)

## Getting started

You’ll need 64-bit Windows 10 or 11 and the [x64 .NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Extract `LE1GalaxyMapEditor.exe` and run it.

You can explore the vanilla map without setting up a mod. Press **Ctrl+K**, type `Sol Earth` and hit **Enter**. Double-click Earth to open **Planet Designer**. Try changing the ocean colour, then press **Ctrl+B** to compare it with the original.

![Earth before and after applying a Mars template in Planet Designer](docs/images/planet-compare.png)

The editor reads meshes, textures and shaders from your LE1 installation. You can save a planet as a personal template with just **BASEGAME** open.

To use it in-game, [open or create a galaxy map PCC in your DLC](docs/GETTING-STARTED.md). **Apply appearance** adds the planet to your pending changes. **Commit** in the main window writes them to the PCC. BASEGAME stays untouched.

## Guides

- [Add planets, set up landing sites and connect clusters](docs/GALAXY-MAP-EDITOR.md)
- [Design a planet or reuse an existing one](docs/PLANET-DESIGNER.md)
- [Edit names and descriptions](docs/WORKSPACE-AND-MODULES.md#edit-tlk-strings)
- [Work with multiple mods](docs/WORKSPACE-AND-MODULES.md)
- [Edit the 2DA tables](docs/2DA-TABLE-EDITOR.md) · [Look up a column](docs/2DA-DOCUMENTATION.md)
- [Troubleshooting](docs/TROUBLESHOOTING.md) · [Changelog](CHANGELOG.md)

## Thanks

Thanks to SirCxyrtyx for the shader parsing work, DropTheSquid for glTF mesh export and 55tumbl for the 2DA documentation and tutorials.
