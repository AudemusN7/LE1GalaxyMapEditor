using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;

namespace LE1GalaxyMapEditor.PlanetDesignerBenchmarks;

/// <summary>Fresh-process renderer measurement with real package textures and WPF readback.</summary>
internal static class PlanetRendererBenchmarks
{
    internal static void Run()
    {
        const int width = 960, height = 540, frames = 100;
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        var references = PlanetAppearanceSchema.Properties.SelectMany(p => p.TextureOptions ?? [])
            .Append("BIOA_GXM10_T.GXM_CoronaGradient").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var start = Stopwatch.GetTimestamp();
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var service = new GalaxyMapTextureService();
        var textures = service.GetMaterialTextures([], references)
            .ToDictionary(pair => pair.Key, pair => pair.Value.ToPreviewSource(), StringComparer.OrdinalIgnoreCase);
        var textureTime = Stopwatch.GetElapsedTime(start);
        if (textures.Count != references.Length)
            throw new InvalidOperationException(
                $"Expected all {references.Length} GXM textures from installed LE1, got {textures.Count}. " +
                string.Join(Environment.NewLine, service.PackageTextureDiagnostics));

        var earth = new CsvGalaxyMapLoader().LoadBuiltIn().Planets.Single(planet =>
            planet.ExtraFields.GetValueOrDefault("Shader") == "GXM_Earth");
        var material = PlanetAppearanceCodec.ToRenderMaterial(PlanetAppearanceCodec.Decode(earth));
        var options = new PlanetPreviewOptions();
        using var renderer = new PlanetPreviewRenderer(width, height,
            materialTextureResolver: key => textures.GetValueOrDefault(key));
        var first = renderer.Render(material, options);
        var elapsed = Stopwatch.GetElapsedTime(start);
        var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        if (!renderer.UsesGameShaders)
            throw new InvalidOperationException("This benchmark requires the original LE1 shader passes.");
        Console.WriteLine($"Original LE1 shaders active · {textures.Values.Count(image => image.NativeMips != null)} native mip chains");
        if (first.MissingTextures.Count > 0)
            throw new InvalidOperationException("Earth unexpectedly used fallback textures.");

        Console.WriteLine($"LE1 Earth {width}×{height} · {renderer.MultisampleCount}× sampling");
        Console.WriteLine($"Source resolution and decode ({references.Length} textures) {textureTime.TotalMilliseconds:N1} ms");
        Console.WriteLine($"All textures, BASEGAME CSV, renderer and first frame {elapsed.TotalMilliseconds:N1} ms · {bytes / 1048576d:N1} MiB allocated");
        Console.WriteLine($"GPU images {renderer.TextureUploadCount} · {renderer.GpuTextureBytes / 1048576d:N1} MiB with mips");

        var bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        var rect = new Int32Rect(0, 0, width, height);
        Action<IntPtr, int, int, int> present = (pointer, stride, _, h) =>
            bitmap.WritePixels(rect, pointer, checked(h * stride), stride);
        renderer.RenderInto(material, options, present);
        for (var batch = 1; batch <= 3; batch++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var rendered = Stopwatch.GetTimestamp();
            for (var i = 0; i < frames; i++)
                renderer.RenderInto(material, options, present, i / 10f);
            var average = Stopwatch.GetElapsedTime(rendered).TotalMilliseconds / frames;
            var perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)frames;
            Console.WriteLine($"Mapped readback to WPF, batch {batch} of {frames} · {average:N3} ms/frame · {perFrame:N0} B/frame");
        }
    }
}
