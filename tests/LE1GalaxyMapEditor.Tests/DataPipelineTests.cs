using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class DataPipelineTests
{
    [TestMethod, TestCategory("Fast")]
    public void PhysicalRowsAndHistoryRemainIndependentAfterBranching()
    {
        var physical = new CsvGalaxyMapLoader().LoadBuiltInLayer().Planets.First();
        var original = physical.ExtraFields["Shader"];
        var history = GalaxyMapRowCloner.Clone(physical);
        var effective = GalaxyMapRowCloner.Clone(physical);
        physical.SetExtraField("SHADER", "Changed on source");
        physical.CsvSnapshot!.MarkDirty("SHADER");
        effective.AddExtraField("Custom", "new");
        effective.SetExtraField("shader", "Changed in preview");
        var another = GalaxyMapRowCloner.Clone(effective);
        effective.SetExtraField("Custom", "another value");
        history.AddExtraField("HistoryOnly", "old");

        Assert.AreEqual(original, history.ExtraFields["Shader"]);
        Assert.IsFalse(history.CsvSnapshot!.HasChanges);
        Assert.IsFalse(effective.CsvSnapshot!.HasChanges);
        Assert.AreEqual("Changed on source", physical.ExtraFields["Shader"]);
        Assert.AreEqual("Changed in preview", another.ExtraFields["Shader"]);
        Assert.AreEqual("new", another.ExtraFields["Custom"]);
        Assert.IsFalse(physical.ExtraFields.ContainsKey("Custom"));
        Assert.IsFalse(another.ExtraFields.ContainsKey("HistoryOnly"));
        Assert.AreEqual("Custom", another.ExtraFieldOrder[^1]);
        Assert.AreEqual(1, another.ExtraFieldOrder.Count(name => name.Equals("shader", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod, TestCategory("Fast")]
    public void PreviewCacheEvictsOnlyTheOldestAndRejectsOversizedEntries()
    {
        var cache = new PreviewTextureCache(8);
        var first = new PackageTextureData("first", new byte[4]);
        cache.Store(first);
        cache.Store(new("second", new byte[4]));
        Assert.AreSame(first, cache.Find("FIRST"));
        cache.Store(new("third", new byte[3]));
        cache.Store(new("oversize", new byte[9]));
        Assert.IsNull(cache.Find("second"));
        Assert.IsNull(cache.Find("oversize"));
        Assert.AreSame(first, cache.Find("first"));
        Assert.IsNotNull(cache.Find("third"));
    }

    [TestMethod, TestCategory("Pcc")]
    public void EditingAMapPreservesCustomColumnsAndLiteralNameNumbers()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Current);
        var folder = Directory.CreateTempSubdirectory("GalaxyMapTypedCells-");
        try
        {
            var template = Path.Combine(folder.FullName, "Template.pcc");
            var target = Path.Combine(folder.FullName, "TypedMap.pcc");
            var table = GalaxyMapTable.Map;
            var exportName = PccGalaxyMapLoader.SupportedExports[table];
            new GalaxyMapTemplatePackageService().Create(template, [table]);
            var module = new GalaxyMapModule("Test", "TYPED_MAP", ModuleColor.Cyan, folder.FullName, false, 1);
            using (var package = MEPackageHandler.OpenLE1Package(template, forceLoadFromDisk: true))
            {
                var export = package.Exports.Single(entry => entry.ObjectName.Name == exportName);
                var binary = new Bio2DABinary
                {
                    Export = export,
                    IsIndexed = true,
                    Cells = [],
                    ColumnNames = ["StartPoint", "Extension_2", "Map", "Blank", "Fraction", "Index",
                        new NameReference("Extra", 5)]
                };
                // The two FNames both display as Landing_2 but are distinct in UE3.
                binary.Cells.Add(0, new Bio2DACell(new NameReference("Landing_2"), package));
                binary.Cells.Add(1, new Bio2DACell(new NameReference("Landing", 3), package));
                binary.Cells.Add(2, new Bio2DACell(new NameReference("BIOA_Test"), package));
                binary.Cells.Add(4, new Bio2DACell(0.375f));
                binary.Cells.Add(5, new Bio2DACell(19));
                binary.Cells.Add(6, new Bio2DACell(37));
                export.WritePropertyAndBinary(
                    new ArrayProperty<IntProperty>(new[] { new IntProperty(23) }, "m_lstRowNumbers"), binary);
                package.Save(target);
            }

            var loader = new PccGalaxyMapLoader();
            var layer = loader.Load(target, module);
            var map = layer.Maps.Single();
            Assert.AreEqual("Landing_2", map.StartPoint);
            Assert.AreEqual("Landing_2", map.ExtraFields["Extension_2"]);
            Assert.AreEqual("BIOA_Test", map.MapName);
            Assert.AreEqual("37", map.ExtraFields["Extra_4"]);
            map.MapName = "BIOA_New";
            map.CsvSnapshot!.MarkDirty("Map");
            new PccGalaxyMapWriter().WriteTables(layer, [table]);

            using var reopened = MEPackageHandler.OpenLE1Package(target, forceLoadFromDisk: true);
            var savedExport = reopened.Exports.Single(entry => entry.ObjectName.Name == exportName);
            var saved = new Bio2DA(savedExport);
            Assert.AreEqual("BIOA_New", saved[0, 2].NameValue.Name);
            Assert.AreEqual("Landing_2", saved[0, 0].NameValue.Name);
            Assert.AreEqual(0, saved[0, 0].NameValue.Number);
            Assert.AreEqual("Landing", saved[0, 1].NameValue.Name);
            Assert.AreEqual(3, saved[0, 1].NameValue.Number);
            Assert.AreEqual(Bio2DACell.Bio2DADataType.TYPE_NULL, saved[0, 3].Type);
            Assert.AreEqual(0.375f, saved[0, 4].FloatValue);
            Assert.AreEqual(19, saved[0, 5].IntValue);
            var columns = savedExport.GetBinaryData<Bio2DABinary>().ColumnNames;
            Assert.AreEqual("Extension_2", columns[1].Name);
            Assert.AreEqual(0, columns[1].Number);
            Assert.AreEqual("Extra", columns[6].Name);
            Assert.AreEqual(5, columns[6].Number);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod, TestCategory("Pcc")]
    [DataRow("duplicate", "duplicate column")]
    [DataRow("missing", "missing canonical")]
    [DataRow("badIndex", "out-of-range cell")]
    [DataRow("badValue", "StartCluster")]
    [DataRow("duplicateRow", "duplicate row ID")]
    public void InvalidPhysicalTablesFailWithoutWriting(string problem, string expected)
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Current);
        var folder = Directory.CreateTempSubdirectory("GalaxyMapBadCells-");
        try
        {
            var template = Path.Combine(folder.FullName, "Template.pcc");
            var target = Path.Combine(folder.FullName, "BadRelay.pcc");
            var table = GalaxyMapTable.Relay;
            var exportName = PccGalaxyMapLoader.SupportedExports[table];
            new GalaxyMapTemplatePackageService().Create(template, [table]);
            using (var package = MEPackageHandler.OpenLE1Package(template, forceLoadFromDisk: true))
            {
                var export = package.Exports.Single(entry => entry.ObjectName.Name == exportName);
                var binary = new Bio2DABinary
                {
                    Export = export,
                    IsIndexed = true,
                    Cells = [],
                    ColumnNames = ["StartCluster", "EndCluster"]
                };
                var numbers = new List<IntProperty> { new(71) };
                if (problem == "duplicate") binary.ColumnNames.Add("startCLUSTER");
                if (problem == "missing") binary.ColumnNames[0] = "Unknown";
                binary.Cells.Add(0, problem == "badValue"
                    ? new Bio2DACell(new NameReference("oops"), package) : new Bio2DACell(10000));
                binary.Cells.Add(1, new Bio2DACell(20000));
                if (problem == "badIndex") binary.Cells.Add(100, new Bio2DACell(30000));
                if (problem == "duplicateRow")
                {
                    numbers.Add(new(71));
                    binary.Cells.Add(2, new Bio2DACell(30000));
                    binary.Cells.Add(3, new Bio2DACell(40000));
                }
                export.WritePropertyAndBinary(new ArrayProperty<IntProperty>(numbers, "m_lstRowNumbers"), binary);
                package.Save(target);
            }
            var before = GalaxyMapPackageFingerprint.Capture(target);
            var module = new GalaxyMapModule("Test", "BAD_RELAY", ModuleColor.Cyan, folder.FullName, false, 1);
            var error = Assert.ThrowsExactly<GalaxyMapLoadException>(() => new PccGalaxyMapLoader().Load(target, module));
            StringAssert.Contains(error.Message, expected);
            Assert.AreEqual(before, GalaxyMapPackageFingerprint.Capture(target));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // Keep LEC's PNG conversion as an independent reference in tests only.
    internal static IReadOnlyDictionary<string, PackageTextureData> ReferencePngTextures(string[] paths)
    {
        var resolver = new PccGalaxyMapTextureService();
        var resolved = paths.Select(path => (Path: path, Texture: resolver.Resolve([], path)
            ?? throw new InvalidDataException($"Missing test texture {path}."))).ToArray();
        var result = new Dictionary<string, PackageTextureData>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in resolved.GroupBy(pair => pair.Texture.PackagePath))
        {
            var indices = group.Select(pair => pair.Texture.ExportUIndex).ToHashSet();
            using var file = MEPackageHandler.UnsafePartialLoad(group.Key, e => indices.Contains(e.UIndex));
            foreach (var (path, reference) in group)
            {
                var texture = new Texture2D(file.GetUExport(reference.ExportUIndex));
                var mip = texture.GetMipWithDimension(1024, 1024) ?? texture.GetTopMip();
                result[path] = new("png:" + path, texture.GetPNG(mip));
            }
        }
        return result;
    }

    [TestMethod, TestCategory("Pcc")]
    public void RawPreviewPixelsMatchPngForMapAndMaterialChannels()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Current);
        if (LE1Directory.CookedPCPath is not { } root ||
            !File.Exists(Path.Combine(root, "BIOA_NOR10_03_GM_LAY.pcc")))
            Assert.Inconclusive("LE1 map package is unavailable.");

        var service = new GalaxyMapTextureService();
        string[] paths = [GalaxyMapTextureService.GalaxyTextureReference,
            "BIOA_GXM10_T.GXM_PlanetNormal01", "BIOA_GXM10_T.GXM_ContinentMask01"];
        var raw = service.GetPreviewTextureData([], paths);
        var encoded = ReferencePngTextures(paths);
        foreach (var path in paths)
        {
            var item = raw[path];
            Assert.AreNotEqual(item.CacheKey, encoded[path].CacheKey);
            Assert.AreSame(item, service.GetPreviewTextureData([], path));
            using var stream = new MemoryStream(encoded[path].Contents);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            Assert.AreEqual(bitmap.PixelWidth, item.BgraWidth);
            Assert.AreEqual(bitmap.PixelHeight, item.BgraHeight);
            var expected = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(expected, bitmap.PixelWidth * 4, 0);
            Assert.IsTrue(expected.AsSpan().SequenceEqual(item.Contents), $"Different B/G/R/A channels in {path}.");
        }
    }
}
