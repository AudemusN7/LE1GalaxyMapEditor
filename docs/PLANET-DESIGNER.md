# Planet Designer

Double-click a planet on the map or press **Ctrl+3**. If you haven’t selected a 3D planet, the Designer opens Earth.

![Planet Designer with the planet list, preview and material controls](images/planet-designer.png)

## Start with a planet you like

Right-click a planet in the list and choose **Copy appearance**. Open your target planet and click **Paste**. If you’ve already made changes you’d like to copy, use **Copy** on the toolbar to include them.

To keep a look for later, click **Save as…** under **Templates**. Hover over a template to preview it and double-click to use it. Pasting and loading templates both keep the target’s shader name.

You’ll find your saved templates in `%LocalAppData%\LE1GalaxyMapEditor\PlanetTemplates`.

## Try a different atmosphere

Find **Atmosphere / Horizon** and click the shuffle icon beside it. That rolls a new atmosphere and leaves the surface alone. Use **Ctrl+Z** to step back one roll.

For a wider change, lock the groups you like and click **Randomise**. Turn down **Strength** for subtler changes. Tick **Keep textures** to keep your current masks and texture paths. Locks stay on when you switch planets, so check them if a group seems stuck.

**Ctrl+F** finds a setting by name or 2DA column. Try `Ocean_ColorB`. **Changed only** shows your edits. The arrow beside a setting resets it, and **Revert all** resets the draft.

## Check the result

- **Compare** (**Ctrl+B**) pauses the animation. Drag the divider to see the original on the left and your draft on the right.
- **Globe** lets you rotate the whole planet. You’ll see the textures repeat at this distance. Double-click to return to the close-up the player sees.
- Open **Rendered** to inspect the land mask, clouds, normals, albedo or city lights (**Emission**) separately.

**Cloud speed** only affects the preview. To change how fast the clouds move in-game, edit **Pan multiplier** under **Atmosphere / Horizon**.

## Use a custom texture

Click your module in the main window, choose **Add PCCs** and select the package from your DLC. Pick the texture in the relevant material group. You can also enter its exact in-memory path in [2DA Tables](2DA-TABLE-EDITOR.md).

A missing texture gets a placeholder in the preview. The editor keeps your reference. Check the **fallback textures** list if the planet looks wrong.

## Save the planet

Give the planet a unique **Shader name**, such as `MyMod_Earth`. When you apply an appearance to a BASEGAME planet, the editor suggests a name for the override.

Click **Apply appearance** or press **Ctrl+S**. That stages the whole draft as one edit. Return to the main window and click **Commit** to write it to your DLC.
