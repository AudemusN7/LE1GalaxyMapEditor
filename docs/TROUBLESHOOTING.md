# Troubleshooting

## Why is a field locked?

Open a [galaxy map PCC in your DLC](GETTING-STARTED.md) to edit BASEGAME through an override. To add rows, choose **Set as Active** and [reserve IDs](WORKSPACE-AND-MODULES.md#reserve-row-ids) for that table.

The editor assigns **Row ID** and **ActiveWorld** automatically. If an existing value needs repair, press **F8** and click the error. The affected cell unlocks in the Inspector and the 2DA table if you can edit that row. After a manual ID change, check anything that points to the old number. Those links won’t update themselves.

## Can I save with errors?

Usually. A PCC can save successfully even if LE1 can’t use the data. Press **F8**, tick **Hide info** and click an entry to jump to the problem. Errors cover all open modules. You’ll see warnings and info for the active module.

![With Hide info ticked, the panel shows two warnings about unsupported PlanetLevelType values](images/validation-diagnostics.png)

## Commit failed

**Check what’s still pending before trying again.** The editor saves each PCC separately. If the galaxy map saved but the TLK failed, you only need to retry the remaining changes.

- **File in use** — Close anything else editing the PCC. Check that you can write to the folder, then click **Commit** again.
- **File changed on disk** — Make a note of your pending edits first. **Refresh** reloads all modules and discards unsaved work. Reapply those edits to the newer file.
- **Shader name** — Give the edited planet a unique name. Check other versions of the same planet too.
- **Verification failed** — The editor checks a temporary copy before replacing the original. If it can’t reproduce the table or preserve unrelated exports, keep the original and report the error.

Keep backups. Even a partly successful commit clears Undo history.

## My changes don’t show up in-game

Check that the DLC is enabled, the right exports are in your 2DA Merge and you’ve reinstalled the mod since saving. Compare the Inspector tabs to see whether [another mod wins](WORKSPACE-AND-MODULES.md#which-version-wins).

For missing text, check the game language, StrRef and `GlobalTalkTable` entry in `AutoLoad.ini`. The [TLK editor](WORKSPACE-AND-MODULES.md#edit-tlk-strings) skips exports with duplicate IDs, unsupported flags or unreadable strings.

## A preview is missing

**Description image** — The picker checks open modules and installed DLCs. Check that `AutoLoad.ini` or your `.m3da` lists the package containing `Images_GalaxyMapImages`. The row’s `imageResource` should point to a Scaleform movie with a single local `Texture2D`. More complex movies may still work in-game.

**Planet Designer opens Earth instead** — Check that the selected planet has `PlanetLevelType = 1`. The Designer skips belts and objects with “Asteroid” in their internal name.

**Planet surface** — Check the **fallback textures** list and register any missing resource PCCs under **Add PCCs**. If you see **Portable preview**, check that the editor can find your LE1 installation. Even with **LE1 shaders**, lighting and bloom can differ in-game.

## My module won’t open

The galaxy map PCC belongs directly in `CookedPCConsole`. Check that `[ME1DLCMOUNT]` in the DLC’s `AutoLoad.ini` has a `ModName` and a numeric `ModMount`. To start with an empty PCC, use **New module**.

Use **Open module** to select the PCC at its new location. If the old path keeps coming back, close the editor and rename `%LocalAppData%\LE1GalaxyMapEditor\workspace.json` to `workspace.backup.json`. Reopen your modules. Your profiles and PCCs are safe.

## The editor won’t start

Extract the EXE and install the [x64 .NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). If it still fails, [open an issue](https://github.com/AudemusN7/LE1GalaxyMapEditor/issues) with the editor version and the latest log from `%LocalAppData%\LE1GalaxyMapEditor\Logs`.
