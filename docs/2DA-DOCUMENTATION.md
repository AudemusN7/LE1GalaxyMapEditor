# Galaxy map 2DA reference

[Row IDs and labels](#row-ids-and-labels) · [Plot conditions](#plot-conditions) · [Cluster](#galaxymap_cluster) · [System](#galaxymap_system) · [Planet](#galaxymap_planet) · [Map](#galaxymap_map) · [PlotPlanet](#galaxymap_plotplanet) · [Relay](#galaxymap_relay) · [Planet materials](#planet-materials)

## Row IDs and labels

Earth is **Planet row 6**, its label is **Planet03** and its **ActiveWorld is 30103**. Which number you need depends on what you’re linking.

| Object | Table | Row ID | Label | Parent |
|---|---|---|---|---|
| Local Cluster | Cluster | 3 | `Cluster03` | — |
| Sol | System | 4 | `System01` | `Cluster = 3` |
| Earth | Planet | 6 | `Planet03` | `System = 4` |

The unnamed first column is the **row ID**. Use it for parent links, Map links and [DLC overrides](WORKSPACE-AND-MODULES.md#which-version-wins). IDs can have gaps.

Use the numbers at the end of each **Label** to calculate **ActiveWorld**. For Earth those are 03, 01 and 03.

```text
ActiveWorld = cluster × 10000 + system × 100 + planet
Earth       =       3 × 10000 +      1 × 100 + 3      = 30103
```

- `Cluster01`–`Cluster99` are unique across the galaxy. The editor offers `Cluster22` onwards for new clusters.
- `System01`–`System09` are unique within a cluster.
- `Planet01`–`Planet99` are unique within a system. Ships, anomalies and belts count too.

On all three tables, `X` and `Y` run from 0 to 1 on the parent map. `Name` is the StrRef for the name the player sees. `NameText` is the internal name.

## Plot conditions

Each rule uses three columns. For example, `VisibleConditional`, `VisibleFunction` and `VisibleParameter` decide whether an object appears.

| Prefix | What it controls | Tables |
|---|---|---|
| `Visible` | Show the object | Cluster, System, Planet, PlotPlanet |
| `Usable` | Let the player select it | Same four tables |
| `UsablePlanet` | Enable the action button, e.g. Land | Planet only |

Use **1 / 974 / 1** for always and **1 / 975 / 1** for never. For a plot check, `Function` holds the plot or function ID. `Conditional` and `Parameter` can each be 0 or 1 independently.

Luna uses **1 / 974 / 1** for visibility and selection, but **0 / 4681 / 0** for the Land button. Asteroid belts use function 975 for all three rules so the player can see the belt without selecting its centre.

## GalaxyMap_Cluster

| Column | Use |
|---|---|
| `background` | Texture path for the cluster view. The Serpent Nebula uses `BIOA_GalaxyMap_T.Cluster03`. |
| `SphereSize`, `SphereIntensity` | Marker size and intensity. Typical values are 4–4.5 and 3 respectively. |
| `NebularDensity`, `CloudTile` | Nebula density and cloud tiling. Vanilla usually sets both to 1. |
| `Colour`, `Colour2` | Packed colours. Their precise effect in LE1 is unclear. |

## GalaxyMap_System

| Column | Use |
|---|---|
| `Cluster` | Parent Cluster row ID |
| `Scale` | Size of the navigable area. Vanilla ranges from 0.1 to 2. |
| `ShowNebula` | 0 for a sun, 1 for the parent cluster’s nebula instead. Only Widow uses 1 in vanilla. |
| `Colour`, `FlareTint`, `Colour2` | The editor uses the first two for the sun and flare. `Colour2` usually matches `FlareTint`. |
| `ExitMap` | Always 0 in vanilla systems |

## GalaxyMap_Planet

Every object in a system has a Planet row. `System` is the parent System row ID. `Scale` sets the marker size. Earth uses 4.1 and Luna uses 1.5.

### What the player sees

`SystemLevelType` picks the marker on the map. `PlanetLevelType` picks the view that opens when you select it. `OrbitRing` draws nothing (0), an orbit (1) or an asteroid belt (2).

| Object | SystemLevelType | PlanetLevelType | OrbitRing |
|---|---|---|---|
| Earth | 0 | 1 | 1 |
| Luna | 0 | 1 | 0 |
| Ringed planet with a 3D preview | 2 | 1 | 1 |
| Asteroid belt | 0 | 0 | 2 |
| Ship or anomaly | 1 | 2 | 0 |
| Citadel | 1 | 4 | 0 |

- `RingColor` sets the colour of a ringed planet’s rings. Use packed ARGB and leave it at `-1` for objects without rings. Vanilla leaves `PlanetRotation` at 0.
- The editor lists Mass Relay (3), Fuel depot (4) and Sun (5) under `SystemLevelType`. They have no distinct vanilla markers in LE1.
- Avoid `PlanetLevelType` 3 (planet and anomaly), 5 (prefab) and 7 (2D image). They display incorrectly in LE1. Value 6 (planet and ring) is unused in vanilla. [Planet Designer](PLANET-DESIGNER.md) uses type 1.

### Description and action

| Column | Use |
|---|---|
| `Description`, `ButtonLabel` | StrRefs for the description and action button |
| `ImageIndex` | Row ID in `Images_GalaxyMapImages`. Its `imageResource` points to the Scaleform movie above the description. Blank or `-1` hides the image. |
| `Event` | Remote event fired by the button. Look in `BIOA_NOR10_03_DSG.pcc` for examples. Use `Land` for a level transition. |
| `Map` | Destination Map row ID, or `-1` for none |
| `ExitMap` | Non-zero only for the Citadel, Noveria and Feros. Its exact effect is unclear. |

Leave `EventCondition`, `EventFunction`, `EventParameter`, `EventTransition`, `EventTransitionParameter` and `EventMessage` alone for a normal landing. Use [UsablePlanet](#plot-conditions) to control when the player can land.

## GalaxyMap_Map

Follow `Planet.Map` to this table. Here, `Map` is the persistent level’s package name and `StartPoint` is the BioStartPoint in that level. Editing a shared destination affects every planet pointing to it.

| Destination | Planet row | Map row | Map | StartPoint |
|---|---|---|---|---|
| Citadel | 1 | 1 | `BIOA_STA00` | `start_NOR10_03` |
| Luna | 13 | 51 | `BIOA_UNC51` | `start_UNC51_00` |

## GalaxyMap_PlotPlanet

Add a row here for a tracking tag. Use the same row ID as the planet and copy its `ActiveWorld` into `Code`. Set `Name`, `NameText` and the tag’s own visibility and selection rules.

The Citadel has PlotPlanet row 1 with `Code = 10101`. Luna has no PlotPlanet row and you can still land there.

## GalaxyMap_Relay

`StartCluster` and `EndCluster` each use the **cluster label number × 10000**. Relay row 1 connects Exodus (`Cluster07`, row 6) to the Local Cluster (`Cluster03`, row 3). Its endpoints are **70000** and **30000**.

One row works in both directions. Reversing the pair creates a duplicate. Both ends must point to different clusters.

Vanilla row 6 points to `40000`. There’s no `Cluster04` in the shipped table, so this route doesn’t appear.

## Planet materials

`Shader` names the planet’s material instance. Give each new appearance a unique name. Texture fields use in-memory paths such as `BIOA_GXM10_T.GXM_ContinentMask01`.

A colour like `Ocean_Color` occupies four columns ending in `R`, `G`, `B` and `A`. HDR values can exceed 1. Most mixers weight the texture’s red, green and blue channels. Leave their alpha values intact.

| Part | Texture and controls |
|---|---|
| Land shape | `ContinentMask01` and `ContinentMask02` use `Continent_Mask_Mixer` and `Continent_Mask_Mixer02` respectively. |
| Land detail | `Continent_Texture`, `Continent_Texture_Mixer`, `Continent_Color`, `Continent_Color_Alt` |
| Coast | `Landmass_Mixer` sets the beach transition (R), land threshold (G) and silt transition (B). Tint with `Beach_Color` and `Silt_Color`. |
| Relief | `Normal_Map` supplies the detail, `Normal_Map_Tile` sets the repeat and `Bump_Amount` sets the strength. |
| Ocean | `Ocean_Texture`, `Ocean_Texture_Mixer`, `Ocean_Color`, `Ocean_Color_Alt` |
| City lights | `City_Emissive`, `City_Emissive_Mixer`, `City_Emissive_Color` and `City_Emissive_Tile`. `Emissive_Twinkle_Multiplier` varies brightness without animating it. |
| Clouds | `AtmosphereMaster`, `Atmosphere_Mixer`, `Atmosphere_Color` and `Atmosphere_Min` set the texture, mix, tint and minimum coverage. |
| Cloud movement | `Atmosphere_Tile_U` and `Atmosphere_Tile_V` set the repeat. `Atmosphere_Pan_Multiplier` sets the speed. |
| Horizon glow | `Horizon_Atmosphere_Color`, `Horizon_Atmosphere_Intensity` and `Horizon_Atmosphere_Falloff` |
| Outer glow | `Corona_Color`, `Fringe_Bloom` and `Opacity` |
| Lighting | `SunColor1` and `SunColor2` use packed 32-bit ARGB. `Brightness1` and `Brightness2` set their strength. `SunColor0` and `Brightness0` appear unused. |
