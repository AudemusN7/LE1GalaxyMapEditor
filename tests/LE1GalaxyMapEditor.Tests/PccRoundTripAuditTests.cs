using System.IO;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[TestClass]
public sealed class PccRoundTripAuditTests
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("LE1-pcc-audit-");
    private string Target => Path.Combine(_folder.FullName, "Test.pcc");
    private GalaxyMapModule Module => new("Audit", "DLC_MOD_AUDIT", ModuleColor.Cyan, _folder.FullName,
        isReadOnly: false, loadOrder: 10, galaxyMapPackagePath: Target);

    [TestInitialize]
    public void Initialize() => LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);

    [TestCleanup]
    public void Cleanup() => _folder.Delete(recursive: true);

    [TestMethod, TestCategory("Pcc")]
    [DataRow(GalaxyMapTable.Planet, "SunColor1", "4294967295", -1)]
    [DataRow(GalaxyMapTable.Planet, "SunColor2", "4278190081", -16777215)]
    [DataRow(GalaxyMapTable.Cluster, "Colour", "4278190081", -16777215)]
    [DataRow(GalaxyMapTable.System, "FlareTint", "4294967295", -1)]
    public void PackedColoursPreserveAll32Bits(GalaxyMapTable table, string column, string token, int expected)
    {
        new GalaxyMapTemplatePackageService().Create(Target, [table]);
        var layer = new PccGalaxyMapLoader().Load(Target, Module);
        var source = new CsvGalaxyMapLoader().LoadBuiltInLayer().Rows(table).First();
        var row = GalaxyMapRowCloner.CloneForOverride(source, layer.Module);
        row.SetExtraField(column, token);
        row.CsvSnapshot!.MarkDirty(column);
        layer.Add(row);
        new PccGalaxyMapWriter().WriteTables(layer, [table]);

        using var saved = MEPackageHandler.OpenLE1Package(Target, forceLoadFromDisk: true);
        var binary = Find(saved, table).GetBinaryData<Bio2DABinary>();
        var index = binary.ColumnNames.FindIndex(n => n.Instanced.Equals(column, StringComparison.OrdinalIgnoreCase));
        var cell = binary.Cells.Single(p => p.Key == index).Value;
        Assert.AreEqual(Bio2DACell.Bio2DADataType.TYPE_INT, cell.Type, $"{column} must never round through a float.");
        Assert.AreEqual(expected, cell.IntValue);
    }

    [TestMethod, TestCategory("Pcc")]
    [DataRow("-2147483649")]
    [DataRow("4294967296")]
    [DataRow("0.5")]
    public void UnrepresentablePackedColourCannotReplaceTheSource(string token)
    {
        new GalaxyMapTemplatePackageService().Create(Target, [GalaxyMapTable.System]);
        var before = File.ReadAllBytes(Target);
        var layer = new PccGalaxyMapLoader().Load(Target, Module);
        var source = new CsvGalaxyMapLoader().LoadBuiltInLayer().Systems.First();
        var row = GalaxyMapRowCloner.CloneForOverride(source, layer.Module);
        row.SetExtraField("Colour2", token);
        row.CsvSnapshot!.MarkDirty("Colour2");
        layer.Add(row);
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            new PccGalaxyMapWriter().WriteTables(layer, [GalaxyMapTable.System]));
        StringAssert.Contains(error.Message, "Colour2");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Target));
    }

    [TestMethod, TestCategory("Pcc")]
    [DataRow(true)]
    [DataRow(false)]
    public void LastRowDeletionKeepsCompressionAndUnrelatedProperties(bool compressed)
    {
        SeedMap(compressed: compressed);
        var layer = new PccGalaxyMapLoader().Load(Target, Module);
        layer.Maps.Clear();
        new PccGalaxyMapWriter().WriteTables(layer, [GalaxyMapTable.Map]);
        using var package = MEPackageHandler.OpenLE1Package(Target, forceLoadFromDisk: true);
        var map = Find(package, GalaxyMapTable.Map);
        Assert.AreEqual(compressed, package.IsCompressed);
        Assert.AreEqual(99, map.GetProperty<IntProperty>("CustomProperty").Value);
        Assert.IsNull(map.GetProperty<ArrayProperty<IntProperty>>("m_lstRowNumbers"));
        var binary = map.GetBinaryData<Bio2DABinary>();
        Assert.AreEqual(0, binary.Cells.Count);
        Assert.HasCount(3, binary.ColumnNames);
    }

    [TestMethod, TestCategory("Pcc")]
    public void RestoringANameBeforeCommitDoesNotReinterpretItsLiteralSuffix()
    {
        SeedMap();
        var layer = new PccGalaxyMapLoader().Load(Target, Module);
        var map = layer.Maps.Single();
        map.StartPoint = "Temporary";
        map.CsvSnapshot!.MarkDirty("StartPoint");
        map.StartPoint = "Landing_2";
        map.MapName = "BIOA_New";
        map.CsvSnapshot.MarkDirty("Map");
        new PccGalaxyMapWriter().WriteTables(layer, [GalaxyMapTable.Map]);

        using var package = MEPackageHandler.OpenLE1Package(Target, forceLoadFromDisk: true);
        var binary = Find(package, GalaxyMapTable.Map).GetBinaryData<Bio2DABinary>();
        var name = binary.Cells.Single(p => p.Key == 1).Value.NameValue;
        Assert.AreEqual("Landing_2", name.Name);
        Assert.AreEqual(0, name.Number);
    }

    [TestMethod, TestCategory("Pcc")]
    public void UnrecognisedTrailingBytesCannotBeSilentlyDeletedByAFieldEdit()
    {
        byte[] tail = [0xf1, 0xf2, 0xf3, 0xf4, 0xf5];
        SeedMap(tail);
        var before = File.ReadAllBytes(Target);
        var layer = new PccGalaxyMapLoader().Load(Target, Module);
        var map = layer.Maps.Single();
        map.MapName = "BIOA_New";
        map.CsvSnapshot!.MarkDirty("Map");
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            new PccGalaxyMapWriter().WriteTables(layer, [GalaxyMapTable.Map]));
        StringAssert.Contains(error.Message, "unsupported");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Target));
    }

    [TestMethod, TestCategory("Pcc")]
    public void CloningAPlanetKeepsItsLinkedMapLiteralNamesAndCustomCellTypes()
    {
        SeedMap();
        var module = Module.With(reservations: new(Planet: new(8100, 8199), Map: new(8200, 8299)));
        var layer = new PccGalaxyMapLoader().Load(Target, module);
        var baseLayer = new CsvGalaxyMapLoader().LoadBuiltInLayer();
        var earth = GalaxyMapRowCloner.CloneForOverride(baseLayer.Planets.Single(p => p.RowId == 6), module);
        earth.MapRowId = layer.Maps.Single().RowId;
        earth.CsvSnapshot!.MarkDirty("Map");
        layer.Upsert(earth);
        var workspace = new GalaxyMapWorkspace(baseLayer, [layer]);
        workspace.SetActiveModule(module);
        var session = new EditorSession(workspace);
        var edits = new EditSessionService(session);
        var workflow = new RowAuthoringWorkflow(session, edits, new InspectorEditWorkflow(session, edits));
        var source = workspace.EffectiveDocument.PlanetsByRowId[6];
        var result = workflow.Clone(source, new(8100, "Planet99", 0, "Copy", false),
            new(source.Key, NavigationTarget.Galaxy, module.Tag, false));
        Assert.IsTrue(result.Succeeded, result.Message);
        var clone = layer.Planets.Single(p => p.RowId == 8100);
        clone.SetExtraField("Shader", "AuditPlanet");
        clone.CsvSnapshot!.MarkDirty("Shader");
        Assert.AreEqual(8200, clone.MapRowId);
        var commit = edits.Commit();
        Assert.IsTrue(commit.Succeeded, commit.Message);
        var reopened = new PccGalaxyMapLoader().Load(Target, module);
        var saved = reopened.Maps.Single(m => m.RowId == 8200).CsvSnapshot!;
        Assert.AreEqual(GalaxyMapSourceCell.Name("Landing_2"), saved.GetOriginalCell("StartPoint"));
        Assert.AreEqual(GalaxyMapSourceCell.Int(819), saved.GetOriginalCell("CustomIndex"));
    }

    [TestMethod, TestCategory("Pcc")]
    public void PartialSavePreservesUnrelatedExportsAndPendingTablesAcrossSuccessiveCommits()
    {
        SeedMap();
        byte[] originalRelay;
        byte[] unrelated;
        using (var package = MEPackageHandler.OpenLE1Package(Target, forceLoadFromDisk: true))
        {
            var relay = Find(package, GalaxyMapTable.Relay);
            var binary = new Bio2DABinary
            {
                Export = relay, IsIndexed = true, Cells = [],
                ColumnNames = ["StartCluster", "EndCluster", "Gap", new NameReference("Extra", 5)]
            };
            // Opposite order to that used by the writer. Column 2 is sparse in both rows.
            binary.Cells.Add(0, new Bio2DACell(10000));
            binary.Cells.Add(1, new Bio2DACell(20000));
            binary.Cells.Add(3, new Bio2DACell(new NameReference("Literal_8"), package));
            binary.Cells.Add(4, new Bio2DACell(30000));
            binary.Cells.Add(5, new Bio2DACell(40000));
            binary.Cells.Add(7, new Bio2DACell(BitConverter.Int32BitsToSingle(unchecked((int)0x80000000))));
            relay.WritePropertyAndBinary(new ArrayProperty<IntProperty>([new(200), new(3)], "m_lstRowNumbers"), binary);
            var sibling = package.CreateExport("CustomSibling", "Bio2DANumberedRows", indexed: false);
            sibling.WriteBinary(new byte[] { 0x61, 0x72, 0x74, 0x00 });
            originalRelay = relay.DataReadOnly.ToArray();
            unrelated = sibling.DataReadOnly.ToArray();
            package.Save(Target);
        }

        var layer = new PccGalaxyMapLoader().Load(Target, Module);
        var map = layer.Maps.Single();
        var pending = layer.Relays.Single(row => row.RowId == 200);
        map.MapName = "BIOA_New";
        map.CsvSnapshot!.MarkDirty("Map");
        pending.EndClusterEncoded = 60000;
        pending.CsvSnapshot!.MarkDirty("EndCluster");
        var writer = new PccGalaxyMapWriter();
        writer.WriteTables(layer, [GalaxyMapTable.Map]);
        Assert.IsTrue(pending.CsvSnapshot.HasChanges);
        Assert.IsFalse(map.CsvSnapshot.HasChanges);

        byte[] committedMap;
        using (var first = MEPackageHandler.OpenLE1Package(Target, forceLoadFromDisk: true))
        {
            CollectionAssert.AreEqual(originalRelay, Find(first, GalaxyMapTable.Relay).DataReadOnly.ToArray());
            CollectionAssert.AreEqual(unrelated, first.Exports.Single(e => e.ObjectName.Name == "CustomSibling").DataReadOnly.ToArray());
            committedMap = Find(first, GalaxyMapTable.Map).DataReadOnly.ToArray();
        }

        writer.WriteTables(layer, [GalaxyMapTable.Relay]);
        Assert.IsFalse(pending.CsvSnapshot.HasChanges);
        using var second = MEPackageHandler.OpenLE1Package(Target, forceLoadFromDisk: true);
        CollectionAssert.AreEqual(committedMap, Find(second, GalaxyMapTable.Map).DataReadOnly.ToArray());
        CollectionAssert.AreEqual(unrelated, second.Exports.Single(e => e.ObjectName.Name == "CustomSibling").DataReadOnly.ToArray());
        var saved = Find(second, GalaxyMapTable.Relay);
        var data = saved.GetBinaryData<Bio2DABinary>();
        var ids = saved.GetProperty<ArrayProperty<IntProperty>>("m_lstRowNumbers").Select(p => p.Value).ToArray();
        CollectionAssert.AreEqual(new[] { 3, 200 }, ids);
        var cells = data.Cells.ToDictionary(p => p.Key, p => p.Value);
        CollectionAssert.AreEquivalent(new[] { 0, 1, 3, 4, 5, 7 }, cells.Keys.ToArray());
        Assert.AreEqual(60000, cells[5].IntValue);
        Assert.AreEqual(int.MinValue, BitConverter.SingleToInt32Bits(cells[3].FloatValue));
        Assert.AreEqual("Literal_8", cells[7].NameValue.Name);
        Assert.AreEqual(0, cells[7].NameValue.Number);
        Assert.AreEqual("Extra", data.ColumnNames[3].Name);
        Assert.AreEqual(5, data.ColumnNames[3].Number);
    }

    [TestMethod, TestCategory("Pcc")]
    public void FailureInSecondTableLeavesTheWholePccAndBothDraftsIntact()
    {
        SeedMap();
        var before = File.ReadAllBytes(Target);
        var layer = new PccGalaxyMapLoader().Load(Target, Module);
        var planet = GalaxyMapRowCloner.CloneForOverride(
            new CsvGalaxyMapLoader().LoadBuiltInLayer().Planets.Single(row => row.RowId == 6), layer.Module);
        layer.Add(planet);
        planet.SetExtraField("Brightness1", "not a number");
        planet.CsvSnapshot!.MarkDirty("Brightness1");
        var map = layer.Maps.Single();
        map.MapName = "BIOA_New";
        map.CsvSnapshot!.MarkDirty("Map");

        var writer = new PccGalaxyMapWriter();
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            writer.WriteTables(layer, [GalaxyMapTable.Map, GalaxyMapTable.Planet]));
        StringAssert.Contains(error.Message, "Brightness1");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Target));
        Assert.IsTrue(map.CsvSnapshot.HasChanges);
        Assert.IsTrue(planet.CsvSnapshot.HasChanges);
        Assert.IsEmpty(_folder.GetFiles("*.commit.pcc"));

        planet.SetExtraField("Brightness1", "1.25");
        writer.WriteTables(layer, [GalaxyMapTable.Map, GalaxyMapTable.Planet]);
        var reopened = new PccGalaxyMapLoader().Load(Target, layer.Module);
        Assert.AreEqual("BIOA_New", reopened.Maps.Single().MapName);
        Assert.AreEqual("1.25", reopened.Planets.Single().ExtraFields["Brightness1"]);
    }

    [TestMethod, TestCategory("Pcc")]
    public void DeletingAPlanetOverrideKeepsMapsUsedByAnotherModule()
    {
        SeedMap();
        var layer = new PccGalaxyMapLoader().Load(Target, Module);
        var other = new GalaxyMapLayer(new GalaxyMapModule("Other", "DLC_MOD_OTHER", ModuleColor.Pink,
            null, false, 11));
        var baseLayer = new CsvGalaxyMapLoader().LoadBuiltInLayer();
        var mapId = layer.Maps.Single().RowId;
        foreach (var (destination, id) in new[] { (layer, 6), (other, 7) })
        {
            var planet = GalaxyMapRowCloner.CloneForOverride(baseLayer.Planets.Single(p => p.RowId == id), destination.Module);
            planet.MapRowId = mapId;
            planet.CsvSnapshot!.MarkDirty("Map");
            destination.Add(planet);
        }
        new PccGalaxyMapWriter().WriteTables(layer, [GalaxyMapTable.Planet]);
        var workspace = new GalaxyMapWorkspace(baseLayer, [layer, other]);
        workspace.SetActiveModule(layer.Module);
        var session = new EditorSession(workspace);
        var edits = new EditSessionService(session);
        var workflow = new RowAuthoringWorkflow(session, edits, new InspectorEditWorkflow(session, edits));
        var earth = workspace.EffectiveDocument.PlanetsByRowId[6];
        var result = workflow.Delete(earth, new(earth.Key, NavigationTarget.Galaxy, layer.Module.Tag, false));
        Assert.IsTrue(result.Succeeded, result.Message);
        var commit = edits.Commit();
        Assert.IsTrue(commit.Succeeded, commit.Message);
        var saved = new PccGalaxyMapLoader().Load(Target, layer.Module);
        Assert.IsEmpty(saved.Planets);
        Assert.AreEqual(mapId, saved.Maps.SingleOrDefault()?.RowId);
        Assert.AreEqual(mapId, workspace.EffectiveDocument.PlanetsByRowId[7].LinkedMap?.RowId);
    }

    [TestMethod, TestCategory("Pcc")]
    public void DenseTableRemainsDenseUntilACellIsCleared()
    {
        SeedMap(indexed: false);
        var loader = new PccGalaxyMapLoader();
        var layer = loader.Load(Target, Module);
        var map = layer.Maps.Single();
        var writer = new PccGalaxyMapWriter();
        map.MapName = "BIOA_Edited";
        map.CsvSnapshot!.MarkDirty("Map");
        writer.WriteTables(layer, [GalaxyMapTable.Map]);
        using (var saved = MEPackageHandler.OpenLE1Package(Target, forceLoadFromDisk: true))
            Assert.IsFalse(Find(saved, GalaxyMapTable.Map).GetBinaryData<Bio2DABinary>().IsIndexed);

        map.StartPoint = "";
        map.CsvSnapshot!.MarkDirty("StartPoint");
        writer.WriteTables(layer, [GalaxyMapTable.Map]);
        using var reopened = MEPackageHandler.OpenLE1Package(Target, forceLoadFromDisk: true);
        var binary = Find(reopened, GalaxyMapTable.Map).GetBinaryData<Bio2DABinary>();
        Assert.IsTrue(binary.IsIndexed);
        Assert.IsFalse(binary.Cells.Any(cell => cell.Key == 1));
        Assert.AreEqual(819, binary.Cells.Single(cell => cell.Key == 2).Value.IntValue);
    }

    private void SeedMap(byte[]? extra = null, bool compressed = true, bool indexed = true)
    {
        var template = new GalaxyMapTemplatePackageService().Create(Path.Combine(_folder.FullName, "Template.pcc"),
            [GalaxyMapTable.Map, GalaxyMapTable.Relay]);
        using var package = MEPackageHandler.OpenLE1Package(template, forceLoadFromDisk: true);
        var map = Find(package, GalaxyMapTable.Map);
        var binary = new Bio2DABinary
        {
            Export = map, IsIndexed = indexed, ColumnNames = ["Map", "StartPoint", "CustomIndex"], Cells = []
        };
        binary.Cells.Add(0, new Bio2DACell(new NameReference("BIOA_Test"), package));
        binary.Cells.Add(1, new Bio2DACell(new NameReference("Landing_2"), package));
        binary.Cells.Add(2, new Bio2DACell(819));
        map.WriteProperty(new IntProperty(99, "CustomProperty"));
        map.WritePropertyAndBinary(new ArrayProperty<IntProperty>([new(123)], "m_lstRowNumbers"), binary);
        if (extra is not null) map.WriteBinary(map.GetBinaryData().Concat(extra).ToArray());
        package.Save(Target, compress: compressed);
    }

    private static ExportEntry Find(IMEPackage package, GalaxyMapTable table) =>
        package.Exports.Single(e => e.ObjectName.Name == PccGalaxyMapLoader.SupportedExports[table]);
}
