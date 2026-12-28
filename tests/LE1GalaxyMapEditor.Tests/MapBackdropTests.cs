using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Controls;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LegendaryExplorerCore.GameFilesystem;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class MapBackdropTests
{
    [TestMethod, TestCategory("Wpf")]
    public void SoftwareCompositorDropsBlackWithoutLosingDarkClouds()
    {
        byte[] input = [0, 0, 0, 255, 5, 1, 3, 255, 50, 100, 255, 0];
        var image = BitmapSource.Create(3, 1, 96, 96, PixelFormats.Bgra32, null, input, 12);
        var result = MapBackdrop.RemoveBlack(image);
        var output = new byte[12];
        result.CopyPixels(output, 12, 0);
        Assert.AreEqual(PixelFormats.Pbgra32, result.Format);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 0, 5, 1, 3, 5, 50, 100, 255, 255 }, output);
    }

    [TestMethod, TestCategory("Wpf")]
    public void ZoomedCaptionsStayLevelInsideTheVisibleArea()
    {
        var visible = new Rect(75, 90, 425, 425);
        MapLabelLayout.Anchor[] anchors =
        [
            new(new Point(70, 180), 8, new Size(92, 20)),
            new(new Point(498, 400), 8, new Size(112, 20)),
            new(new Point(380, 496), 8, new Size(105, 20))
        ];
        var labels = MapLabelLayout.Arrange(new Size(860, 860), anchors, viewport: visible);
        Assert.IsTrue(labels[0].IsEmpty, "Off-screen bodies cannot leave disconnected captions behind.");
        Assert.IsTrue(visible.Contains(labels[1]));
        Assert.IsTrue(visible.Contains(labels[2]));
        Assert.IsLessThan(anchors[1].Centre.X, labels[1].Right);
        for (int i = 1; i < labels.Length; i++)
            Assert.AreEqual(anchors[i].Centre.Y, labels[i].Top + labels[i].Height / 2, 0.001);
    }

    [TestMethod, TestCategory("Pcc")]
    public void LiveGalaxyAndStarMaterialsRespondToTimeAndFreezeOnPause()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        if (LE1Directory.CookedPCPath is not { } root ||
            !File.Exists(Path.Combine(root, "BIOA_NOR10_03_GM_LAY.pcc")))
            Assert.Inconclusive("This check requires the installed LE1 map level.");
        if (RenderCapability.Tier == 0)
            Assert.Inconclusive("A hardware rendering device is needed for cooked LE1 shaders.");

        var reader = MapMaterialReader.Load();
        var textures = new GalaxyMapTextureService();
        var galaxy = textures.GetGalaxyTexture();
        Assert.IsNotNull(galaxy);
        var sky = textures.GetSystemTexture();
        Assert.IsNotNull(sky, "The native stars01 texture must resolve by its complete path.");
        var layers = reader.Layers(galaxy, MapProjection.Galaxy, null);
        using var renderer = new MapSceneRenderer(320, layers);
        Assert.AreEqual(5, layers.Count(pass => pass.Projection == MapProjection.Galaxy));
        Assert.AreEqual(18, layers.Count(pass => pass.Projection == MapProjection.Satellite));
        Assert.AreEqual(1, layers.Count(pass => pass.Projection == MapProjection.GalaxyStars));
        Assert.IsTrue(renderer.HasGalaxyGrade, "The installed LE1 post-process shaders must be active.");
        var initial = Capture(renderer, 0);
        int core = (160 * 320 + 160) * 4;
        Assert.IsTrue(initial[core] > 225 && initial[core + 1] > 225 && initial[core + 2] > 225,
            "The Milky Way core lost its white HDR bloom.");
        var later = Capture(renderer, 6);
        Assert.IsFalse(initial.AsSpan().SequenceEqual(later), "Galaxy remained static.");
        CollectionAssert.AreEqual(later, Capture(renderer, 6), "The same time must reproduce a paused frame.");
        var skyLayers = reader.Layers(sky, MapProjection.Cluster, null);
        using var stars = new MapSceneRenderer(320, skyLayers);
        Assert.IsFalse(Capture(stars, 0).AsSpan().SequenceEqual(Capture(stars, 6)), "Stars remained static.");
        Assert.IsTrue(stars.HasGalaxyGrade);
        Assert.IsTrue(skyLayers.Any(pass => pass.Projection == MapProjection.ClusterStars));
        Assert.IsFalse(stars.HasSun);
        var nebula = reader.Layers(sky, MapProjection.System, null);
        Assert.IsFalse(nebula.Any(layer => layer.Projection is MapProjection.Sun or MapProjection.SunFlare));
        var solarLayers = reader.Layers(sky, MapProjection.SolarSystem, null);
        using var solar = new MapSceneRenderer(320, solarLayers);
        Assert.IsTrue(solar.HasSun);
        Assert.IsTrue(solar.HasGalaxyGrade);
        Assert.IsFalse(solarLayers.Any(pass => pass.Projection == MapProjection.ClusterStars));
        var systemFrame = Capture(solar, 0);
        var tintedLayers = reader.Layers(sky, MapProjection.SolarSystem, null, new SystemLight(-1, 0x0000FFFF));
        using var tinted = new MapSceneRenderer(320, tintedLayers);
        var cool = Capture(tinted, 0);
        Assert.IsFalse(cool.AsSpan().SequenceEqual(systemFrame), "A changed flare tint must reach the renderer.");
        int centre = (160 * 320 + 160) * 4;
        Assert.IsTrue(systemFrame[centre + 2] > 240 && systemFrame[centre + 1] > 200, "Missing bright solar core.");
        int streak = centre + 55 * 4;
        Assert.IsGreaterThan(15, systemFrame[streak + 2] - systemFrame[streak], "Missing warm horizontal halo.");
    }

    private static byte[] Capture(MapSceneRenderer renderer, float seconds)
    {
        int pitch = renderer.Size * 4;
        var pixels = new byte[renderer.Size * pitch];
        renderer.Draw(seconds, (data, stride) =>
        {
            for (var row = 0; row < renderer.Size; row++)
                Marshal.Copy(data + stride * row, pixels, pitch * row, pitch);
        });
        // WPF Bgr32 ignores the fourth byte. Check actual colour changes.
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 0;
        return pixels;
    }
}
