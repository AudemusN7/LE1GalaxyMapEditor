using System.IO;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[TestClass, TestCategory("Pcc")]
public sealed class PccSaveGuardTests
{
    [TestMethod]
    [DataRow("unrelated export")]
    [DataRow("table property")]
    [DataRow("export identity")]
    [DataRow("import identity")]
    [DataRow("name table")]
    [DataRow("package identity")]
    public void CandidateMustPreserveOriginalPackageOutsideRequestedEdits(string change)
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        var folder = Directory.CreateTempSubdirectory("MapGuard-");
        try
        {
            string file = new GalaxyMapTemplatePackageService().Create(Path.Combine(folder.FullName, "Original.pcc"));
            string temp = Path.Combine(folder.FullName, "Candidate.pcc");
            int edited;
            using (var copy = MEPackageHandler.OpenLE1Package(file, forceLoadFromDisk: true))
            {
                var table = GalaxyMapTemplatePackageService.RequireTable(copy, PccGalaxyMapLoader.SupportedExports[GalaxyMapTable.Map]);
                edited = table.UIndex;
                switch (change)
                {
                    case "unrelated export":
                        GalaxyMapTemplatePackageService.RequireTable(copy, PccGalaxyMapLoader.SupportedExports[GalaxyMapTable.Relay])
                            .WriteProperty(new IntProperty(9, "Extra"));
                        break;
                    case "table property": table.WriteProperty(new IntProperty(99, "CustomData")); break;
                    case "export identity": table.indexValue++; break;
                    case "import identity": copy.Imports[0].indexValue++; break;
                    case "name table": copy.replaceName(copy.Names.ToList().IndexOf(table.ObjectName.Name), "Substituted"); break;
                    case "package identity": copy.PackageGuid = Guid.NewGuid(); break;
                    default: Assert.Fail(change); break;
                }
                PccSaveGuard.SaveTemporary(copy, temp);
            }

            using var original = MEPackageHandler.OpenLE1Package(file, forceLoadFromDisk: true);
            using var candidate = MEPackageHandler.OpenLE1Package(temp, forceLoadFromDisk: true);
            Assert.ThrowsExactly<IOException>(() => PccSaveGuard.Verify(original, candidate, [edited]));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void UnrepresentableDraftCannotBeReportedAsSaved()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        var folder = Directory.CreateTempSubdirectory("MapGuard-");
        try
        {
            string path = new GalaxyMapTemplatePackageService().Create(Path.Combine(folder.FullName, "Target.pcc"));
            var module = new GalaxyMapModule("Test", "DLC_MOD_GUARD", ModuleColor.Cyan, folder.FullName, false, 40,
                galaxyMapPackagePath: path);
            var layer = new PccGalaxyMapLoader().Load(path, module);
            var row = GalaxyMapRowCloner.CloneForOverride(new CsvGalaxyMapLoader().LoadBuiltInLayer().Maps.First(), module);
            row.SetExtraField("CustomColumn", "123");
            row.CsvSnapshot!.MarkDirty("CustomColumn");
            layer.Add(row);
            var before = File.ReadAllBytes(path);
            var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
                new PccGalaxyMapWriter().WriteTables(layer, [GalaxyMapTable.Map]));
            StringAssert.Contains(error.Message, "CustomColumn");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.IsTrue(row.CsvSnapshot.HasChanges);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void IdenticalProfileListDoesNotReplaceALockedWorkspaceAfterSavingThePcc()
    {
        var folder = Directory.CreateTempSubdirectory("MapGuard-");
        try
        {
            var store = new GalaxyMapProfileWorkspaceStore(Path.Combine(folder.FullName, "workspace.json"));
            store.Save(["module"], "module");
            using var locked = File.Open(store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            store.Save(["module"], "module");
            Assert.AreEqual("module", store.Load().ActiveProfileId);
        }
        finally { folder.Delete(true); }
    }
}
