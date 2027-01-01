# Measuring Planet Designer performance

Run from the repository root. To compare builds, use a fresh process for each run and alternate which build goes first. Keep the GPU, driver, display scaling and machine load consistent.

## Opening and using the window

```powershell
dotnet run --project tools/LE1GalaxyMapEditor.PlanetDesignerBenchmarks -c Release
```

This opens Planet Designer without loading your saved workspace. It times setup, layout, the first preview and subsequent frames. It also counts allocations and tracks how many preview requests reach the screen.

The checks cover preview scheduling, renderer disposal and idle behaviour when the window is hidden, minimised, inactive or closed. In Compare, the image should pause and edits should affect only the draft.

## Rendering Earth

```powershell
dotnet run --project tools/LE1GalaxyMapEditor.PlanetDesignerBenchmarks -c Release -- --render-only
```

This renders Earth at 960×540 without opening a window. It requires the installed LE1 shaders and vanilla GXM textures. Missing textures or a fallback on Earth fail the run. The report shows how many textures kept their original mip chains.

The first frame includes loading shaders, textures and 2DAs, creating the renderer and drawing Earth. It excludes Legendary Explorer Core startup. Three batches of 100 animated frames then measure `RenderInto` with a WPF bitmap. Allocations cover the calling thread.

## Globe controls and templates

```powershell
dotnet run --project tools/LE1GalaxyMapEditor.PlanetDesignerBenchmarks -c Release -- --designer-tools
```

This needs LE1 and briefly takes control of the mouse to check that dragging rotates the planet only in Globe view. It scrolls through temporary templates, including one with a missing texture, then checks the thumbnails, cache and both Undo histories. Your saved templates stay untouched.
