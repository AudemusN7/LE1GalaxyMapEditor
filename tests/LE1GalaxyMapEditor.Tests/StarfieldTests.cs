using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LegendaryExplorerCore.GameFilesystem;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class StarfieldTests
{
    [TestMethod, TestCategory("Pcc")]
    public void LocalSkyKeepsDarkSpaceAndSharpStarsAcrossViewportSizes()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        if (LE1Directory.CookedPCPath is not { } root ||
            !File.Exists(Path.Combine(root, "BIOA_NOR10_03_GM_LAY.pcc")) || RenderCapability.Tier == 0)
            Assert.Inconclusive("This check requires the installed LE1 map level and a hardware renderer.");

        var reader = MapMaterialReader.Load();
        var parameters = new ClusterBackdrop(4.5f, 3, 2.7f, 0);
        var layers = reader.Layers(Solid(0, 0, 0), MapProjection.Cluster, parameters);
        using var scene = new MapSceneRenderer(1024, layers);
        var compact = Capture(scene, 420);
        var full = Capture(scene, 1024);
        scene.Reserve(1536);
        var large = Capture(scene, 1440);
        CollectionAssert.AreEqual(compact, Capture(scene, 420), "A resize left stale pixels in the paused scene.");
        foreach (var pixels in new[] { compact, full, large })
        {
            // Measure coverage above a faint green-channel threshold with a
            // black source plane, so the nebula art cannot disguise the result.
            int stars = 0;
            for (var i = 1; i < pixels.Length; i += 4)
                if (pixels[i] > 30) stars++;
            var fraction = (double)stars / (pixels.Length / 4);
            Assert.IsTrue(fraction is > 0.0005 and < 0.01, $"Unexpected sky coverage of {fraction:P2}.");
        }

        var system = reader.Layers(Solid(0, 0, 0), MapProjection.SolarSystem, null);
        Assert.IsFalse(system[0].Textures[0].GenerateMipMaps);
        Assert.IsFalse(system[1].Textures[0].GenerateMipMaps);
        Assert.IsFalse(layers[0].Textures[0].GenerateMipMaps);
        Assert.IsTrue(layers[1].Textures[0].GenerateMipMaps, "Custom cluster images still need filtered mip levels.");

        var art = reader.Layers(Solid(230, 45, 8), MapProjection.System, parameters with { Intensity = 0 });
        using var nebula = new MapSceneRenderer(420, art);
        Assert.IsFalse(nebula.HasSun);
        var painted = Capture(nebula, 420);
        Assert.IsGreaterThan(190, (int)painted[2], "Dimming stars also dimmed the custom nebula.");
        Assert.IsLessThan(70, (int)painted[1]);
    }

    private static BitmapSource Solid(byte red, byte green, byte blue) =>
        BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[] { blue, green, red, 255 }, 4);

    private static byte[] Capture(MapSceneRenderer renderer, int side)
    {
        var pixels = new byte[side * side * 4];
        renderer.Draw(0, side, (data, stride) =>
        {
            for (var row = 0; row < side; row++)
                Marshal.Copy(data + stride * row, pixels, side * 4 * row, side * 4);
        });
        return pixels;
    }
}
