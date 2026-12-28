# Your first edit

Let’s change the picture above Earth’s description. You’ll only be editing one existing row, so you can leave the ID ranges blank.

## Open your DLC

If your mod already has a galaxy map PCC, click **Open module**, select it and [skip to the picker](#pick-an-image).

Starting from scratch? Create your LE1 DLC in ME3Tweaks Mod Manager first. In the editor, click **New module**, choose a filename inside `CookedPCConsole` and click **Create PCC**.

Here’s the folder layout for the example mod, Cosmos.

```text
DLC_MOD_Cosmos/
├── AutoLoad.ini
└── CookedPCConsole/
    └── Cosmos_GalaxyMap.pcc
```

## Pick an image

Press **Ctrl+K**, search for `Sol Earth` and press **Enter**. In the Inspector, look for **Preview image** under **System-view display**. You can also type `ImageIndex` in the filter to find it.

![Earth selected in Sol, with the Browse button beside image 116 in the Inspector](images/main-window.png)

Click **Browse** and double-click a different image. Choose your DLC if the editor asks where to put the change.

![Earth’s current image, number 116, highlighted in the picker](images/image-picker.png)

Click the thumbnail under **Open Planet Designer** to see the new artwork at full size. Earth’s 3D surface will still look the same.

## Save and test

Press **Ctrl+S** in the main window. Look for **Planet #6** under your DLC, then confirm the commit. Your PCC now contains a copy of Earth’s row with the new image index.

If you’re using 2DA Merge, include the Planet export in your `.m3da`. Install the DLC through Mod Manager, then visit Sol in-game and select Earth.

Want the original picture back? Pick **116** and commit again. Deleting your DLC’s Earth row would undo **all** your changes to Earth.

[Add a new planet](GALAXY-MAP-EDITOR.md#add-a-planet-or-moon) · [Choose row IDs for a mod](WORKSPACE-AND-MODULES.md#reserve-row-ids)
