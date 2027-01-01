# Editing the 2DAs

Select an object on the map and press **Ctrl+J** to jump to its row. Press it again to go back. **Ctrl+2** opens the tables directly.

![Earth’s scale changed from 4.1 to 4.6, with both values shown below the grid](images/2da-editor.png)

## Find a value

- **Ctrl+F** searches the current table, including TLK text and module tags. Use `#6` for row 6.
- Type `Ocean` in **Jump to column** and press **Enter** repeatedly to cycle through matching columns. **Shift+wheel** scrolls sideways.
- **Overrides** shows rows supplied by more than one module. **Staged** shows changed cells in the version you’re looking at. Open **Commit** for the full list, including deletions and changes hidden by a higher priority mod.

## Edit a cell

Double-click or press **F2**. **Enter** accepts the value, **Tab** moves on and **Esc** cancels. Hover over a red cell to see what’s wrong.

A coloured outline identifies the mod supplying the row. A filled cell marks a pending change. Select a cell to compare it with the version underneath in the footer.

Editing a StrRef changes **which string** the object uses. To change **what the string says**, select the cell and click [Edit TLK](WORKSPACE-AND-MODULES.md#edit-tlk-strings).

Use the [map](GALAXY-MAP-EDITOR.md) to add, move or delete objects. If **Row ID** or **ActiveWorld** is locked, check [validation](TROUBLESHOOTING.md#why-is-a-field-locked) before attempting a repair.

[2DA column reference](2DA-DOCUMENTATION.md) · [Where will my edit go?](WORKSPACE-AND-MODULES.md#where-will-my-edit-go)
