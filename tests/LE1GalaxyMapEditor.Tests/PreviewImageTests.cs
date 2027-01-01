using System.IO;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class PreviewImageTests
{
    [TestMethod, TestCategory("Fast")]
    public void DesignerOpensTheVisibleSelectionOrEarthWithoutChangingTheWorkspace()
    {
        var folder = Directory.CreateTempSubdirectory("DesignerSelection-");
        try
        {
            using var editor = new MainViewModel(new CsvGalaxyMapLoader(),
                workspaceStore: new GalaxyMapWorkspaceStore(Path.Combine(folder.FullName, "workspace.json")));
            Assert.IsTrue(editor.LoadBuiltIn());
            var earth = editor.Document!.PlanetsByRowId[6];
            var mars = editor.Document.PlanetsByRowId[7];
            var belt = editor.Document.Planets.First(p => p.IsAsteroidBelt);
            var requests = new List<GalaxyMapRowKey>();
            editor.PlanetDesignerRequested += (_, request) => requests.Add(request.PlanetKey);
            editor.DesignSelection(null);
            Assert.IsTrue(editor.ShowOnMap(mars.Key));
            editor.DesignSelection(null);
            Assert.IsTrue(editor.ShowOnMap(belt.Key));
            editor.DesignSelection(null);
            Assert.AreEqual(belt.Key, editor.Inspector.CurrentKey);
            Assert.IsTrue(editor.ShowOnMap(mars.Key));
            editor.ShowTable(GalaxyMapTable.Planet);
            editor.DesignSelection(null);
            editor.DesignSelection(mars.Key);
            editor.DesignSelection(belt.Key);
            CollectionAssert.AreEqual(new[] { earth.Key, mars.Key, earth.Key, earth.Key, mars.Key, earth.Key }, requests);
            Assert.IsTrue(editor.IsTableViewVisible);
            Assert.IsFalse(editor.HasPendingChanges);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod, TestCategory("Pcc")]
    public async Task ArtworkFollowsTheMappedMovieAndTheHighestMountedUiRow()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        if (LE1Directory.CookedPCPath is not { } root || !File.Exists(Path.Combine(root, "GUI_SF_GalaxyMap.pcc")))
            Assert.Inconclusive("This check needs the installed LE1 galaxy-map UI package.");

        var images = new GalaxyMapImageService();
        Task<DescriptionImage?> Load(int index, params GalaxyMapModule[] modules) =>
            images.LoadAsync(index, modules, CancellationToken.None);
        Assert.IsNull(await Load(-1));
        var earth = await Load(116);
        Assert.IsNotNull(earth);
        Assert.IsTrue(earth.Bitmap.IsFrozen);
        Assert.AreEqual("GUI_SF_GalaxyMap.galMap116", earth.Resource);
        Assert.AreSame(earth, await Load(116));
        var belt = await Load(70);
        Assert.IsNotNull(belt);
        Assert.AreNotEqual(earth.Resource, belt.Resource);

        var folder = Directory.CreateTempSubdirectory("PreviewImage-");
        try
        {
            GalaxyMapModule Override(string tag, int priority, string resource)
            {
                var template = new GalaxyMapTemplatePackageService().Create(Path.Combine(folder.FullName, tag + "_template.pcc"), []);
                string path = Path.Combine(folder.FullName, tag + ".pcc");
                using var package = MEPackageHandler.OpenLE1Package(template, forceLoadFromDisk: true);
                var export = package.CreateExport("Images_GalaxyMapImages_part_1", "Bio2DANumberedRows", indexed: false);
                var table = new Bio2DABinary
                {
                    Export = export, ColumnNames = ["Extra", "imageResource"], IsIndexed = true, Cells = []
                };
                table.Cells.Add(1, new Bio2DACell(new NameReference(resource), package));
                export.WritePropertyAndBinary(new ArrayProperty<IntProperty>([new IntProperty(116)], "m_lstRowNumbers"), table);
                package.Save(path);
                return new(tag, tag, ModuleColor.Cyan, folder.FullName, false, priority, resourcePackagePaths: [path]);
            }

            var alternate = Override("ALTERNATE", 10, belt.Resource);
            var missing = Override("MISSING", 20, "GUI_SF_GalaxyMap.no_such_movie");
            Assert.AreEqual(belt.Resource, (await Load(116, alternate))?.Resource);
            Assert.IsNull(await Load(116, alternate, missing), "An unresolved override must not display the previous image.");
            Assert.AreSame(earth, await Load(116), "Unlinking the partial table must reveal the installed row.");

            var choices = await images.BrowseAsync([missing, alternate], default);
            CollectionAssert.AreEqual(choices.Select(c => c.Index).Distinct().Order().ToArray(),
                choices.Select(c => c.Index).ToArray());
            var unavailable = choices.Single(c => c.Index == 116);
            Assert.AreEqual(missing.Tag, unavailable.Source);
            Assert.IsNull(await images.LoadThumbnailAsync(unavailable, default));
            Assert.IsNull(await Load(116, missing, alternate));

            var dlc = Directory.CreateDirectory(Path.Combine(folder.FullName, "DLC_MOD_TEST"));
            var cooked = dlc.CreateSubdirectory("CookedPCConsole");
            File.WriteAllText(Path.Combine(dlc.FullName, "AutoLoad.ini"),
                "[ME1DLCMOUNT]\nModName=Test\nModMount=9800\n[Packages]\n2DA1=TestUI\n");
            var module = new GalaxyMapModule("Test", dlc.Name, ModuleColor.Cyan, cooked.FullName, false,
                9800, dlcRootPath: dlc.FullName);
            var path = Path.Combine(cooked.FullName, "TestUI.pcc");
            File.Copy(alternate.ResourcePackagePaths.Single(), path);
            var choice = (await images.BrowseAsync([module], default)).Single(c => c.Index == 116);
            Assert.AreEqual(dlc.Name, choice.Source);
            Assert.AreEqual(belt.Resource, choice.Resource);
            var thumbnail = await images.LoadThumbnailAsync(choice, default);
            Assert.IsNotNull(thumbnail);
            Assert.IsTrue(thumbnail.Bitmap.IsFrozen && thumbnail.Bitmap.PixelWidth <= 256);
            Assert.AreEqual(thumbnail.Resource, (await Load(116, module))?.Resource);

            File.Move(path, Path.Combine(cooked.FullName, "Merge.pcc"));
            File.WriteAllText(Path.Combine(cooked.FullName, "Merge.m3da"), """
                [{"mergepackagefile":"Merge.pcc","mergetables":["BIOG_2DA_UI_X.Images_GalaxyMapImages_part_1"]}]
                """);
            var merged = (await images.BrowseAsync([module], default)).Single(c => c.Index == 116);
            Assert.AreEqual(belt.Resource, merged.Resource);
            Assert.AreEqual(dlc.Name, merged.Source);
        }
        finally { folder.Delete(true); }
    }
}
