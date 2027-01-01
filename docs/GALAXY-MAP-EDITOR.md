# Editing the map

Double-click a cluster to see its systems, then double-click a system to see its planets. Click a name above the map to go back up. If you know where you’re going, **Ctrl+K** is quicker.

**Shift+drag** moves an object. When you drop a BASEGAME marker, choose the DLC that should store its new position. Press **Esc** during the drag or cancel the module picker to leave it where it was.

For precise placement, tick **Grid** and enter **Map X** and **Map Y** in the Inspector. Both run from 0 to 1.

## Add a planet or moon

Open the system you want to edit. Check that your DLC says **Editing** and has a [Planet ID range](WORKSPACE-AND-MODULES.md#reserve-row-ids).

1. Click **Add Planet/Object** and pick **Generic planet**. A moon is just a small planet. For comparison, Earth’s scale is `4.1` and Luna’s is `1.5`.
2. Enter an **Internal name** for the editor and a **Name (TLK ID)** for the game. Click **Create**.
3. [Planet Designer](PLANET-DESIGNER.md) opens. Give the planet a unique shader name, choose a look and click **Apply appearance**.
4. Back on the map, **Shift+drag** the planet into place. For a moon like Luna, put it beside its planet and set **Orbit display** to **None**.

You can also choose **Ringed planet**, **Asteroid belt**, **Hidden anomaly** or **Anomaly / ship**. For a hidden asteroid, use **Hidden anomaly**. The belt template draws the belt itself.

## Give it a description and image

Set **Description (TLK)** to the StrRef for your text. You can [add a new string to your DLC](WORKSPACE-AND-MODULES.md#edit-tlk-strings) here too.

Search the Inspector for `ImageIndex` and click **Browse**. Filter by number or DLC, then double-click a thumbnail. **No image** sets `-1`. The PCC stores the index, so anyone using artwork from another mod will need that mod installed.

![The picker showing vanilla images alongside artwork from Vegas and SpectreLE1](images/image-picker-dlc.png)

## Make it landable

Click **Configure landable destination…** in the Inspector. You can also tick **Configure a landable destination** when creating the object. A new destination needs a free Map ID.

| Field | Luna | What to put in yours |
|---|---|---|
| Persistent level | `BIOA_UNC51` | Your level’s package name |
| Start point | `start_UNC51_00` | The BioStartPoint in that level |
| Remote event | `Land` | Use `Land` for a normal landing |
| Use button TLK | `136217` | The StrRef for the button text |

The editor creates the Map row and links it to the planet. You’ll need to build the level and its spawn point separately. Tick **Also create a mirrored PlotPlanet row** if you need a tracking tag. Luna has a landing site without one.

Finally, open **Visibility and usability**. **Visibility** shows the marker, **Selection** lets you open it and **Use button** controls whether you can land. Enable the button or set its plot condition under **Edit individual conditions**.

## Add a cluster or system

Use **Add Cluster** on the Milky Way or **Add System** inside a cluster. Pick an unused cluster label from `Cluster22` to `Cluster99`. Coordinate this with other mod authors since each cluster label can appear only once.

![The Exodus Cluster with Utopia and Asgard on the map and Add System above the hierarchy](images/cluster-map.png)

For a custom nebula, open your module settings and click **Add PCCs**. Register the package containing your `Texture2D`, then enter its in-memory path in **Background texture**. Tick **Show Cluster nebula** on a system to get Widow’s view without a sun.

## Connect clusters

Select a cluster, choose **Add relay connection…** and click the destination. **Esc** cancels.

To put a new cluster between two existing ones, redirect the old connection and add one new link. For example, Spectre Expansion Mod changes the route from **Local Cluster → Exodus Cluster** to **Local Cluster → Arcturus Stream → Exodus Cluster**.

You can break a connection owned solely by your active DLC. Inherited routes can be redirected.

## Clone, move or delete

Right-click an object in the hierarchy. **Clone** can include a cluster’s systems or a system’s planets. Give each cloned 3D planet its own shader name before committing.

Use **Move to System…** or **Move to Cluster…** to change the parent. The editor keeps the row ID and coordinates and updates the numbered labels and `ActiveWorld` codes as needed.

Deleting an override reveals the version underneath. Deleting a new cluster or system can also remove its children in your DLC. To detach one planet from a shared landing site, choose **No linked Map**.
