# Measuring editor performance

Run from the repository root.

```powershell
dotnet run --project tools/LE1GalaxyMapEditor.InteractionBenchmarks -c Release
```

The benchmark times single-field edits and measures allocations. If typing feels slow, check how often the editor rebuilds the map, updates the hierarchy and Inspector, or reruns validation. The report also tracks session revisions, structural edits and whether the merged Planet table reuses its view models.

## Texture loading

With LE1 installed, add `--textures`.

```powershell
dotnet run --project tools/LE1GalaxyMapEditor.InteractionBenchmarks -c Release -- --textures
```

This times a map background with a cold and warm cache, then loads all vanilla planet textures. It compares BGRA decoding with reading the original mip chains. Allocations cover the whole process. Timings exclude GPU uploads.

Compare runs on the same machine. The [tests](../../tests/LE1GalaxyMapEditor.Tests) check behaviour and call counts separately.
