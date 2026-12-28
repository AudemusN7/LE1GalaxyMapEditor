using System.IO;
using System.Runtime.InteropServices;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class PlanetRendererTests
{
    private static readonly PlanetPreviewTextureSource Flat =
        new("flat", [255, 128, 128, 255], 1, 1);

    [TestMethod, TestCategory("Integration")]
    public void MapThumbnailIsTightlyFramedWithPremultipliedCoverage()
    {
        const int size = 160;
        var material = new PlanetRenderMaterial();
        using var renderer = new PlanetPreviewRenderer(size, size, materialTextureResolver: _ => Flat);
        var pixels = renderer.RenderThumbnail(material).BgraPixels;
        byte Alpha(int x, int y) => pixels[(y * size + x) * 4 + 3];

        foreach (var x in new[] { 0, size - 1 })
            foreach (var y in new[] { 0, size - 1 })
                Assert.AreEqual((byte)0, Alpha(x, y));
        Assert.AreEqual((byte)255, Alpha(size / 2, size / 2));
        foreach (var edge in new[] { 1, size - 2 })
        {
            Assert.IsGreaterThan((byte)0, Alpha(edge, size / 2));
            Assert.IsGreaterThan((byte)0, Alpha(size / 2, edge));
        }
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var coverage = pixels[i + 3];
            if (pixels[i] > coverage || pixels[i + 1] > coverage || pixels[i + 2] > coverage)
                Assert.Fail($"Pixel {i / 4} bleeds colour beyond its coverage.");
        }
    }

    [TestMethod, TestCategory("Integration")]
    public void RoundMarkerShowsOneLocalPatchInsteadOfRepeatedGlobeTiles()
    {
        // A single white strip per UV tile. Emission isolates the sample from
        // lighting and makes a regression to full-globe UVs easy to detect.
        var pixels = new byte[64 * 4];
        Array.Fill(pixels, byte.MaxValue, 13 * 4, 26 * 4);
        var stripe = new PlanetPreviewTextureSource("strip", pixels, 64, 1);
        var material = new PlanetRenderMaterial
        {
            CityEmissive = "DLC_MOD.Stripe",
            CityEmissiveColor = new(1, 1, 1, 1),
            CityEmissiveTile = 0.2f, // 10 repeats across the full material
            EmissiveTwinkleMultiplier = 0,
            ContinentMaskMixer = default, ContinentMaskMixer02 = default,
            LandmassMixer = new(1, 0, 0, 0), BeachColor = default,
            AtmosphereMixer = default, Brightness1 = 0, Brightness2 = 0
        };
        using var renderer = new PlanetPreviewRenderer(160, 160,
            materialTextureResolver: name => name == material.CityEmissive ? stripe : Flat);
        var marker = renderer.RenderThumbnail(material);
        Assert.IsEmpty(marker.MissingTextures);
        bool Bright(int x) => marker.BgraPixels[(80 * 160 + x) * 4] > 128;
        var transitions = Enumerable.Range(12, 136).Count(x => Bright(x) != Bright(x - 1));
        Assert.IsTrue(Bright(80));
        Assert.AreEqual(2, transitions, "A single strip has one leading and one trailing edge.");
    }

    [TestMethod, TestCategory("Integration")]
    public void MappedFrameMatchesPackedPixelsAndReleasesOnPresentationFailure()
    {
        const int width = 317, height = 179;
        var options = new PlanetPreviewOptions(Stars: false);
        var material = new PlanetRenderMaterial();
        using var renderer = new PlanetPreviewRenderer(width, height, materialTextureResolver: _ => Flat);
        var packed = renderer.Render(material, options);
        var uploads = renderer.TextureUploadCount;
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            renderer.RenderInto(material, options, (_, _, _, _) => throw new InvalidOperationException("Presenter closed")));

        var pixels = new byte[packed.BgraPixels.Length];
        var info = renderer.RenderInto(material, options, (ptr, pitch, w, h) =>
        {
            Assert.AreEqual(width, w);
            Assert.AreEqual(height, h);
            Assert.IsGreaterThanOrEqualTo(w * 4, pitch);
            for (var row = 0; row < h; row++)
                Marshal.Copy(ptr + row * pitch, pixels, row * w * 4, w * 4);
        });
        Assert.IsEmpty(info.MissingTextures);
        AssertSameImage(packed.BgraPixels, pixels);
        renderer.Resize(203, 117);
        var resized = renderer.Render(material, options);
        Assert.HasCount(203 * 117 * 4, resized.BgraPixels);
        Assert.AreEqual(uploads, renderer.TextureUploadCount, "Resizing must retain the material.");
    }

    [TestMethod, TestCategory("Integration")]
    public void InspectionIgnoresBeautyEffectsAndCameraResetRestoresGameFraming()
    {
        var material = new PlanetRenderMaterial { BumpAmount = 1 };
        var options = new PlanetPreviewOptions(Stars: false);
        using var renderer = new PlanetPreviewRenderer(320, 180, materialTextureResolver: _ => Flat);
        var game = renderer.Render(material, options).BgraPixels;
        var globe = options with { Globe = true, Yaw = 28, Pitch = -6 };
        var orb = renderer.Render(material, globe).BgraPixels;
        AssertDifferentImage(game, orb);
        AssertDifferentImage(orb, renderer.Render(material, globe with { Zoom = 2 }).BgraPixels);
        foreach (var channel in Enum.GetValues<PlanetPreviewChannel>().Except([PlanetPreviewChannel.Beauty]))
        {
            var inspect = globe with { Channel = channel, Stars = true };
            var before = renderer.Render(material, inspect).BgraPixels;
            var after = renderer.Render(material, inspect with
            {
                Lit = false, PointLights = false, PostProcessed = false, Corona = false, Stars = false
            }).BgraPixels;
            AssertSameImage(before, after);
            AssertDifferentImage(before, orb);
        }
        AssertSameImage(game, renderer.Render(material, options).BgraPixels);
    }

    [TestMethod, TestCategory("Integration")]
    public void ATextureAppearingAfterFallbackIsUsedWithoutReopeningTheRenderer()
    {
        const string custom = "DLC_MyMod.Clouds";
        var material = new PlanetRenderMaterial { AtmosphereMaster = custom };
        var options = new PlanetPreviewOptions { Channel = PlanetPreviewChannel.Clouds };
        PlanetPreviewTextureSource? replacement = null;
        using var renderer = new PlanetPreviewRenderer(320, 180,
            materialTextureResolver: name => name == custom ? replacement : Flat);

        var fallback = renderer.Render(material, options);
        Assert.AreEqual(custom, fallback.MissingTextures.Single());
        replacement = new PlanetPreviewTextureSource("revision-1", [0, 0, 0, 255], 1, 1);
        var loaded = renderer.Render(material, options);
        Assert.IsEmpty(loaded.MissingTextures);
        AssertDifferentImage(loaded.BgraPixels, fallback.BgraPixels);
        replacement = new PlanetPreviewTextureSource("revision-2", [0, 0, 255, 255], 1, 1);
        AssertDifferentImage(renderer.Render(material, options).BgraPixels, loaded.BgraPixels);
        Assert.AreEqual(custom, material.AtmosphereMaster);
    }

    [TestMethod, TestCategory("Integration")]
    public void MinificationReadsTheAuthoredMipsInsteadOfGeneratingThem()
    {
        byte[] red = [0, 0xf8, 0, 0, 0, 0, 0, 0];
        byte[] green = [0xe0, 0x07, 0, 0, 0, 0, 0, 0];
        Assert.ThrowsExactly<InvalidDataException>(() =>
            new PlanetMipChain(4, 4, PlanetBlockFormat.Bc1, [red, green]));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            new PlanetMipChain(4, 4, PlanetBlockFormat.Bc3, [red, green, green]));

        // A generated mip chain would be solid red all the way down. The green
        // channel can only come from one of these two authored lower levels.
        var chain = new PlanetMipChain(4, 4, PlanetBlockFormat.Bc1, [red, green, green]);
        Assert.AreEqual(24L, chain.ByteCount);
        var source = new PlanetPreviewTextureSource("red-top", [], NativeMips: chain);
        var material = new PlanetRenderMaterial
        {
            AtmosphereMaster = "DLC_MOD.Custom",
            AtmosphereTileU = 1000,
            AtmosphereTileV = 1000,
            AtmosphereMixer = new(0, 1, 0, 0)
        };
        using var renderer = new PlanetPreviewRenderer(160, 90,
            materialTextureResolver: name => name == material.AtmosphereMaster ? source : Flat);
        var options = new PlanetPreviewOptions { Channel = PlanetPreviewChannel.Clouds, Globe = true };
        const int centre = (45 * 160 + 80) * 4;
        var mipped = renderer.Render(material, options);
        Assert.IsEmpty(mipped.MissingTextures);
        Assert.AreEqual((byte)255, mipped.BgraPixels[centre]);
        Assert.AreEqual(32L, renderer.GpuTextureBytes); // BC1 chain + one flat texture in two colour spaces.
        source = new PlanetPreviewTextureSource("red-direct", [0, 0, 255, 255], 1, 1);
        var direct = renderer.Render(material, options);
        Assert.IsEmpty(direct.MissingTextures);
        Assert.AreEqual((byte)0, direct.BgraPixels[centre]);
    }

    [TestMethod, TestCategory("Pcc")]
    public void IncompleteModMipChainUsesTheSameBgraDecoderAsTheTextureBrowser()
    {
        using var package = MEPackageHandler.UnsafePartialLoad(InstalledStage(),
            e => e.InstancedFullPath == "BIOA_GXM10_T.GXM_Atmosphere01");
        var texture = new Texture2D(package.Exports.Single(e => e.InstancedFullPath == "BIOA_GXM10_T.GXM_Atmosphere01"));
        var display = texture.GetMipWithDimension(1024, 1024)!;
        Assert.IsNotNull(PlanetTextureMipReader.Decode(texture, display, preferMips: true).Mips);
        // Truncate only the detached object. The installed PCC stays read-only.
        texture.Mips.RemoveAt(texture.Mips.Count - 1);
        var fallback = PlanetTextureMipReader.Decode(texture, display, preferMips: true);
        var expected = PlanetTextureMipReader.Decode(texture, display, preferMips: false);
        Assert.IsNull(fallback.Mips);
        Assert.AreEqual(1024, fallback.Width);
        Assert.AreEqual(1024, fallback.Height);
        Assert.HasCount(1024 * 1024 * 4, fallback.Bgra);
        Assert.IsTrue(fallback.Bgra.AsSpan().SequenceEqual(expected.Bgra));
    }

    [TestMethod, TestCategory("Pcc")]
    public void InstalledSceneRendersEarthTemplatesWithLe1ShadersAndTheFixedCamera()
    {
        InstalledStage();
        var scene = PlanetGameSceneLoader.Load();
        Assert.IsNotNull(scene, "LE1 is installed. A portable fallback would conceal a shader or scene-loading regression.");
        Assert.HasCount(9098, scene.Planet.Vertices);
        Assert.HasCount(48384, scene.Planet.Indices);
        Assert.HasCount(768, scene.Corona.Indices);
        Assert.AreEqual(PlanetBlockFormat.Bc1, scene.Stars.NativeMips?.Format);
        Assert.AreEqual(PlanetBlockFormat.Bc1, scene.StarMask.NativeMips?.Format);
        Assert.AreEqual(PlanetBlockFormat.Bc3, scene.Nebula.NativeMips?.Format);

        var references = PlanetAppearanceSchema.Properties.SelectMany(property => property.TextureOptions ?? [])
            .Append("BIOA_GXM10_T.GXM_CoronaGradient").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var service = new GalaxyMapTextureService();
        var images = service.GetMaterialTextures([], references);
        Assert.HasCount(references.Length, images);
        foreach (var (name, data) in images)
        {
            Assert.IsNotNull(data.NativeMips, name);
            var corona = name.EndsWith("_CoronaGradient", StringComparison.OrdinalIgnoreCase);
            Assert.AreEqual(corona ? 1024 : 2048, data.NativeMips.Width, name);
            Assert.HasCount(corona ? 11 : 12, data.NativeMips.Levels, name);
            Assert.AreEqual(name.Contains("Normal") ? PlanetBlockFormat.Bc5 : PlanetBlockFormat.Bc3,
                data.NativeMips.Format, name);
            Assert.IsTrue(data.ByteCount > 0 && data.Contents.Length == 0, name);
        }

        var earth = new CsvGalaxyMapLoader().LoadBuiltIn().Planets.Single(planet =>
            planet.ExtraFields.GetValueOrDefault("Shader") == "GXM_Earth");
        var material = PlanetAppearanceCodec.ToRenderMaterial(PlanetAppearanceCodec.Decode(earth));
        var sources = images.ToDictionary(pair => pair.Key, pair => pair.Value.ToPreviewSource(), StringComparer.OrdinalIgnoreCase);
        using var renderer = new PlanetPreviewRenderer(192, 108, materialTextureResolver: sources.GetValueOrDefault);
        var preview = renderer.RenderTemplate(material);
        Assert.IsTrue(renderer.UsesGameShaders, "Expected the installed D3D11 passes on this device.");
        Assert.IsEmpty(preview.MissingTextures);
        var original = preview.BgraPixels;
        var uploads = renderer.TextureUploadCount;
        AssertSameImage(original, renderer.Render(material, new() { Yaw = 87, Pitch = -55 }).BgraPixels);
        AssertDifferentImage(original, renderer.Render(material, new(PostProcessed: false)).BgraPixels);
        AssertDifferentImage(original, renderer.Render(material, new(Stars: false)).BgraPixels);
        AssertDifferentImage(original, renderer.Render(material, new(Corona: false)).BgraPixels);
        AssertDifferentImage(original, renderer.Render(material, new(PointLights: false)).BgraPixels);
        AssertDifferentImage(original, renderer.Render(material, new(), timeSeconds: 25).BgraPixels);
        Assert.AreEqual(uploads, renderer.TextureUploadCount);
        // The original camera crops through the sphere at the bottom left,
        // with the upper right looking out into space even at template size.
        double Mean(int x, int y)
        {
            long total = 0;
            for (var row = y; row < y + 16; row++)
                for (var col = x; col < x + 16; col++)
                {
                    var offset = (row * 192 + col) * 4;
                    total += original[offset] + original[offset + 1] + original[offset + 2];
                    Assert.AreEqual((byte)255, original[offset + 3]);
                }
            return total / (16 * 16 * 3d);
        }
        Assert.IsGreaterThan(65d, Mean(8, 82) - Mean(168, 4));
    }

    private static string InstalledStage()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Current);
        var stage = Path.Combine(LE1Directory.CookedPCPath ?? "", "BIOA_NOR10_03_GM_LAY.pcc");
        if (!File.Exists(stage))
            Assert.Inconclusive("Requires installed LE1 galaxy-map assets.");
        return stage;
    }

    [TestMethod, TestCategory("Pcc")]
    public void NativeBgraAndPngProduceTheSameEarthOnTheSameDevice()
    {
        InstalledStage();

        var earth = new CsvGalaxyMapLoader().LoadBuiltIn().Planets.Single(planet =>
            planet.ExtraFields.GetValueOrDefault("Shader") == "GXM_Earth");
        var material = PlanetAppearanceCodec.ToRenderMaterial(PlanetAppearanceCodec.Decode(earth));
        var references = new[]
        {
            material.NormalMap, material.CityEmissive, material.ContinentMask01,
            material.ContinentMask02, material.ContinentTexture, material.OceanTexture,
            material.AtmosphereMaster, "BIOA_GXM10_T.GXM_CoronaGradient"
        };
        var service = new GalaxyMapTextureService();
        var sources = DataPipelineTests.ReferencePngTextures(references);
        using var renderer = new PlanetPreviewRenderer(320, 180, materialTextureResolver: key =>
            sources.TryGetValue(key, out var image)
                ? new PlanetPreviewTextureSource(image.CacheKey, image.Contents, image.BgraWidth, image.BgraHeight)
                : null);
        var options = new PlanetPreviewOptions(Stars: false);
        var encoded = renderer.Render(material, options);
        var uploads = renderer.TextureUploadCount;
        Assert.IsEmpty(encoded.MissingTextures);
        sources = service.GetPreviewTextureData([], references);
        Assert.IsTrue(sources.Values.All(source => source.BgraWidth > 0 && source.BgraHeight > 0));
        var direct = renderer.Render(material, options);
        Assert.IsEmpty(direct.MissingTextures);
        Assert.IsGreaterThan(uploads, renderer.TextureUploadCount, "Both source paths must actually be uploaded.");
        AssertSameImage(encoded.BgraPixels, direct.BgraPixels);
    }

    // Even repeated identical MSAA draws can round a handful of channels one
    // byte differently on resolve. Reject broad drift and larger differences.
    private static void AssertSameImage(byte[] left, byte[] right)
    {
        Assert.HasCount(left.Length, right);
        var differences = 0;
        for (var i = 0; i < left.Length; i++)
        {
            if (left[i] == right[i]) continue;
            differences++;
            if (Math.Abs(left[i] - right[i]) > 1)
                Assert.Fail($"Channel {i} changed from {left[i]} to {right[i]}.");
        }
        Assert.IsLessThan(left.Length / 1000, differences);
    }

    private static void AssertDifferentImage(byte[] left, byte[] right)
    {
        Assert.HasCount(left.Length, right);
        var differences = 0;
        for (var i = 0; i < left.Length; i++)
            if (Math.Abs(left[i] - right[i]) > 1) differences++;
        Assert.IsGreaterThan(left.Length / 100, differences);
    }
}
