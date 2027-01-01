# Working with DLCs

A module is a galaxy map PCC in a DLC. You can open several mods together, with one galaxy map PCC per DLC. [Creating your first PCC?](GETTING-STARTED.md)

## Where will my edit go?

Look for **Editing** next to the module name. That’s where new objects and TLK edits go. To switch, click a module and choose **Set as Active**. Selecting a writable module’s tab in the Inspector also makes it active.

- **An existing DLC row** belongs to the mod that supplied it. Editing that row updates its owner, even if another module is active.
- **A BASEGAME row** gets copied into a DLC with the same row ID. The Inspector and Planet Designer ask which mod to use. The 2DA editor uses the active mod if you’ve picked one.

## Which version wins?

Say one mod changes Earth’s description and another changes its atmosphere. Both supply Planet row 6. **The higher mount priority wins the whole row.** To keep both changes, put them together in the higher mod’s version.

The number in brackets, such as `[2080]`, comes from `ModMount` in `AutoLoad.ini`. Switching the active module leaves that order alone. Look for `≋` in the hierarchy and use the Inspector tabs to compare versions.

## Reserve row IDs

Click your module to set the ranges it can use for **new** rows. For example, a planet with a new landing site needs a Planet ID and a Map ID. A linked PlotPlanet uses the planet’s ID. Overriding an existing row needs no reservation.

Enter the first and last ID you want to use. Leave unused ranges blank. The editor checks for conflicts with open modules, so check your ranges against any other mods you want to support.

![Cosmos reserves Planet IDs 8000 to 8049 and Map IDs 601 to 610](images/new-module.png)

You can also choose a **Map colour** and **TLK locale** here. The editor keeps these settings and your ranges in `%LocalAppData%\LE1GalaxyMapEditor\modules`.

## Edit TLK strings

Your DLC needs a GlobalTlk PCC in `CookedPCConsole` and a `GlobalTalkTable` entry in `AutoLoad.ini`. The editor finds the PCC automatically. Registering it as a resource makes it read-only.

1. Check which module says **Editing**. Click **TLK** beside a name, description or button label, then **Edit in active DLC…**. You can also open **Edit TLK** from the toolbar.
2. Check **Locale** and **PCC and export**. Find the string by ID or text.
3. Edit the text. Paired male and female exports update together by default. Untick **Also update…** if the lines should differ.
4. Click **Stage text** to see the change in the editor. **Commit** in the main window saves it to disk.

![Editing a string and its paired export in the active DLC](images/tlk-editor.png)

**Current string** shows what the editor finds for that StrRef after applying DLC mount order and staged changes. Check the filename and export above it. If you want to start from that version, click **Copy to draft**.

### Add a string

Click **+ New string**. The editor adds one to the highest StrRef across the matching language PCCs, including any strings you’ve staged. Type the text and click **Stage text**. Each matching editable PCC gets the same ID and starting text. You can now switch locale and edit each translation separately.

To give just one planet a new description, put the new ID in **Description (TLK)**. Editing a shared StrRef changes the text everywhere it’s used.

## Saving and removing modules

**Commit** saves all staged changes across all modules, including which modules to reopen next time. Filtering the review only changes what you see. **Discard** reloads the last saved workspace.

**Unlink Module** drops the module’s pending edits and clears Undo history. **Forget Module** also removes its editor settings. Both leave the DLC files on disk.

[If a save fails](TROUBLESHOOTING.md#commit-failed)
