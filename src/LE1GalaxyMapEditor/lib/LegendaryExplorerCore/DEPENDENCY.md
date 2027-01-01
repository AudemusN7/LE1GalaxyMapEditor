# LegendaryExplorerCore dependency

- Source: `https://github.com/ME3Tweaks/LegendaryExplorer`
- Commit: `804db0b9a37d6184e8a06e4fecb30270d2fb48c8`
- Assembly version: `6.5.0.0`
- Target: `.NET 10`, `win-x64`, `WinRelease`
- Symbols: portable PDB for Debug builds only

## SHA-256

```text
D0417B39CE27BBA575EEC6FB529DFB0614F14750636F0242C0AA7B00CBA7B745  CompressionWrappers.dll
5BEFC63667C5B14E1605E8DBB6183ED9C784FCBC9F15B0F2F1B64E97ED6089B0  LegendaryExplorerCore.dll
67A202181CFD9EA01DE317D932BF0601DEE58BA141D184B8BD341E7DF4F3B0F6  LegendaryExplorerCore.pdb
```

## Release dependencies

The editor and rendering projects declare the package versions. Check these paths when changing the LEC pin. A clean publish combines the editor, renderer, the managed dependencies below and the native compression library in one executable.

| Component | Use |
| --- | --- |
| LegendaryExplorerCore | LE1 packages, Bio2DA, TLK, metadata, mesh and texture access |
| CompressionWrappers | Native compression and texture decoding. .NET extracts it to its bundle cache on launch. LE1 supplies its own Oodle library. |
| Microsoft.IO.RecyclableMemoryStream | LEC package buffers |
| Newtonsoft.Json | LEC object databases and package metadata |
| Serilog | LEC initialisation and logging |
| CommunityToolkit.Diagnostics and HighPerformance | LEC collections, buffers and BCnEncoder |
| BCnEncoder.Net | BC7 texture decoding, including mod textures |
| SixLabors.ImageSharp | Required by LEC’s image code even when the editor reads raw pixels. Removing it breaks map and preview decoding. |
| SharpDX, D3DCompiler, Direct3D11, DXGI and Mathematics | Rendering, shader compilation, GPU resources and scene transforms |

This editor does not use LEC’s audio tools, glTF export, native file converter, CRC tools or BCnEncoder’s ImageSharp adapter. The Release suite passed without ISACTTools, the three SharpGLTF assemblies, TexConverter, System.IO.Hashing or BCnEncoder.NET.ImageSharp. Retest those exclusions if a new editing or import path uses any of these features.
