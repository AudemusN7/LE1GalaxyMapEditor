using System.IO;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class InspectorOverrideTests
{
    [TestMethod, TestCategory("Pcc")]
    public void BasePlanetDragPicksItsModuleOnlyAfterTheDropAndSavesBothCoordinates()
    {
        var prompts = 0;
        WithEarth(editor =>
        {
            var earth = editor.Document!.PlanetsByRowId[6];
            Assert.IsTrue(editor.BeginCoordinateDrag(earth));
            Assert.AreEqual(0, prompts, "A modal chooser on mouse-down consumes the drag.");
            editor.PreviewCoordinateDrag(earth, new(0.62, 0.43));
            Assert.AreEqual(0, prompts);
            Assert.IsTrue(editor.CompleteCoordinateDrag(), editor.ErrorMessage);
            Assert.AreEqual(1, prompts);
            Assert.IsFalse(editor.HasActiveCoordinateDrag);
            Assert.AreEqual(0.62, editor.Document.PlanetsByRowId[6].X);
            Assert.AreEqual(0.43, editor.Document.PlanetsByRowId[6].Y);
            editor.UndoCommand.Execute(null);
            Assert.IsFalse(editor.HasPendingChanges);
            Assert.AreEqual(0.46, editor.Document.PlanetsByRowId[6].X);
            editor.RedoCommand.Execute(null);
            var saved = CommitAndReload(editor).Planets.Single();
            Assert.AreEqual(6, saved.RowId);
            Assert.AreEqual(0.62, saved.X, 0.00001);
            Assert.AreEqual(0.43, saved.Y, 0.00001);
            Assert.IsTrue(editor.BeginCoordinateDrag(editor.Document.PlanetsByRowId[6]));
            editor.PreviewCoordinateDrag(editor.Document.PlanetsByRowId[6], new(0.53, 0.52));
            Assert.IsTrue(editor.CompleteCoordinateDrag());
            Assert.AreEqual(1, prompts, "Moving an existing override should reuse its owner.");
        }, () => ++prompts == 1);
    }

    [TestMethod, TestCategory("Pcc")]
    public void CancelledMovesAndShiftClicksDoNotCreateOverrides()
    {
        var prompts = 0;
        WithEarth(editor =>
        {
            var earth = editor.Document!.PlanetsByRowId[6];
            Assert.IsTrue(editor.BeginCoordinateDrag(earth));
            editor.CompleteCoordinateDrag();
            Assert.IsTrue(editor.BeginCoordinateDrag(earth));
            editor.PreviewCoordinateDrag(earth, new(0.61, 0.41));
            editor.CompleteCoordinateDrag(cancel: true);
            Assert.AreEqual(0, prompts);
            Assert.IsTrue(editor.BeginCoordinateDrag(earth));
            editor.PreviewCoordinateDrag(earth, new(0.61, 0.41));
            editor.CompleteCoordinateDrag();
            Assert.AreEqual(1, prompts);
            Assert.IsFalse(editor.HasActiveCoordinateDrag);
            Assert.AreEqual(0.46, earth.X);
            Assert.AreEqual(0.36, earth.Y);
            Assert.IsFalse(editor.HasPendingChanges);
            Assert.IsFalse(editor.UndoCommand.CanExecute(null));
            StringAssert.Contains(editor.StatusMessage, "cancelled");
        }, () => { prompts++; return false; });
    }

    [TestMethod, TestCategory("Pcc")]
    public void CancellingAnInspectorOverrideRestoresTheFieldAndAllowsTheSameValueAgain()
    {
        var prompts = 0;
        WithEarth(editor =>
        {
            Edit(editor, "NameText", "Terra");
            Assert.IsFalse(editor.HasPendingChanges);
            Assert.AreEqual("Earth", editor.Inspector.Sections.SelectMany(s => s.Fields)
                .Single(f => f.Name == "NameText").Value);
            Edit(editor, "NameText", "Terra");
            Assert.AreEqual(2, prompts);
            Assert.AreEqual("Terra", CommitAndReload(editor).Planets.Single().NameText);
        }, () => ++prompts > 1);
    }

    [TestMethod, TestCategory("Pcc")]
    public void EditingBaseTabChangesOnlySelectedCellsInAnExistingOverride()
    {
        WithEarth(editor =>
        {
            Edit(editor, "ImageIndex", "118");
            var before = CommitAndReload(editor).Planets.Single();
            Edit(editor, "NameText", "Test Earth");
            SelectBase(editor);
            Edit(editor, "X", "0.66");
            SelectBase(editor);
            Edit(editor, "Description", "");
            SelectBase(editor);
            Edit(editor, "EventParameter", "47");

            var after = CommitAndReload(editor).Planets.Single();
            Assert.AreEqual(0.66, after.X, 0.00001);
            Assert.IsNull(after.Description);
            Assert.AreEqual("47", after.ExtraFields["EventParameter"]);
            Assert.AreEqual("Test Earth", after.NameText);
            Assert.AreEqual(118, after.ImageIndex);
            foreach (var column in before.CsvSnapshot!.Headers.Skip(1))
            {
                if (column is "X" or "Description" or "EventParameter" or "NameText") continue;
                Assert.AreEqual(before.CsvSnapshot.GetOriginalCell(column), after.CsvSnapshot!.GetOriginalCell(column), column);
            }
        });
    }

    [TestMethod, TestCategory("Pcc")]
    public void CreatingLinksFromBaseTabKeepsTheOverrideAndProtectsSharedMaps()
    {
        WithEarth(editor =>
        {
            Edit(editor, "NameText", "Test Earth");
            Edit(editor, "ImageIndex", "118");
            SelectBase(editor);
            RunAction(editor, "Add PlotPlanet properties");
            SelectBase(editor);
            RunAction(editor, "Add linked Map");
            Assert.IsTrue(editor.ShowOnMap(new(GalaxyMapTable.Planet, 7)));
            Edit(editor, "Map", "8000");
            var saved = CommitAndReload(editor);
            var earth = saved.Planets.Single(row => row.RowId == 6);
            Assert.AreEqual(118, earth.ImageIndex);
            Assert.AreEqual("Test Earth", earth.NameText);
            Assert.AreEqual(earth.NameText, saved.PlotPlanets.Single().NameText);
            Assert.AreEqual(8000, saved.Maps.Single().RowId);
            Assert.IsTrue(saved.Planets.All(planet => planet.MapRowId == 8000));

            Assert.IsTrue(editor.ShowOnMap(earth.Key));
            RunAction(editor, "Delete linked Map");
            Assert.IsFalse(editor.HasPendingChanges);
            Assert.IsTrue(editor.ErrorMessage.Contains("Mars", StringComparison.Ordinal));
            Assert.AreEqual(8000, editor.Document!.PlanetsByRowId[7].LinkedMap?.RowId);
        });
    }

    [TestMethod, TestCategory("Pcc")]
    public void RelabellingFromBaseTabRetainsTargetSystemAndDerivesTheMatchingActiveWorld()
    {
        WithEarth(editor =>
        {
            Edit(editor, "System", "5");
            SelectBase(editor);
            Edit(editor, "Label", "Planet97");
            var planet = CommitAndReload(editor).Planets.Single();
            Assert.AreEqual(5, planet.SystemRowId);
            Assert.AreEqual("Planet97", planet.Label);
            Assert.AreEqual(30297, planet.ActiveWorld);
        });
    }

    [TestMethod, TestCategory("Pcc")]
    public void EquivalentInspectorValuesDoNotConsumeRedo()
    {
        WithEarth(editor =>
        {
            Edit(editor, "ImageIndex", "118");
            editor.UndoCommand.Execute(null);
            Assert.IsTrue(editor.RedoCommand.CanExecute(null));
            Edit(editor, "ImageIndex", "0116");
            Edit(editor, "X", "0.460");
            Edit(editor, "ButtonLabel", " ");
            Assert.IsFalse(editor.HasPendingChanges);
            Assert.IsFalse(editor.UndoCommand.CanExecute(null));
            Assert.IsTrue(editor.RedoCommand.CanExecute(null));
            editor.RedoCommand.Execute(null);
            Assert.AreEqual(118, editor.Document!.PlanetsByRowId[6].ImageIndex);
        });
    }

    [TestMethod, TestCategory("Pcc")]
    public void BaseTabDisplaysItsOwnSystemAndMapWithoutReplacingTheDlcLink()
    {
        WithEarth(editor =>
        {
            Edit(editor, "System", "5");
            RunAction(editor, "Add linked Map");
            Assert.AreEqual(8000, CommitAndReload(editor).Planets.Single().MapRowId);
            SelectBase(editor);
            var inspected = (Planet)editor.Inspector.InspectedRow!;
            Assert.AreEqual(4, inspected.SystemRowId);
            Assert.AreEqual(inspected.SystemRowId, inspected.System?.RowId);
            Assert.AreEqual(-1, inspected.MapRowId);
            Assert.IsNull(inspected.LinkedMap);

            RunAction(editor, "Add linked Map");
            Assert.IsFalse(editor.HasPendingChanges);
            Assert.AreEqual(8000, editor.Document!.PlanetsByRowId[6].MapRowId);
        });
    }

    private static void SelectBase(MainViewModel editor) =>
        editor.RowInstanceTabs.Single(tab => !tab.IsEffective).SelectCommand.Execute(null);

    private static void RunAction(MainViewModel editor, string label) =>
        editor.Inspector.Sections.SelectMany(s => s.Actions).Single(a => a.Label == label).Command.Execute(null);

    private static void Edit(MainViewModel editor, string name, string value)
    {
        var field = editor.Inspector.Sections.SelectMany(s => s.Fields).First(f => f.Name == name);
        Assert.IsTrue(field.IsEditable, name);
        field.Value = value;
        Assert.IsFalse(field.HasError, field.ValidationError);
        Assert.IsFalse(editor.HasError, editor.ErrorMessage);
    }

    private static GalaxyMapLayer CommitAndReload(MainViewModel editor)
    {
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
        var module = editor.ActiveModule!;
        return new PccGalaxyMapLoader().Load(module.GalaxyMapPackagePath!, module);
    }

    private static void WithEarth(Action<MainViewModel> check, Func<bool>? acceptTarget = null)
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        var folder = Directory.CreateTempSubdirectory("InspectorOverride-");
        try
        {
            var dlc = folder.CreateSubdirectory("DLC_MOD_TEST");
            var cooked = dlc.CreateSubdirectory("CookedPCConsole");
            File.WriteAllText(Path.Combine(dlc.FullName, "AutoLoad.ini"), "[ME1DLCMOUNT]\r\nModName=Test\r\nModMount=8800\r\n");
            using var editor = new MainViewModel(new CsvGalaxyMapLoader(),
                profileWorkspaceStore: new GalaxyMapProfileWorkspaceStore(Path.Combine(folder.FullName, "workspace.json")),
                profileStore: new GalaxyMapModuleProfileStore(Path.Combine(folder.FullName, "profiles")),
                editTargetSelector: (_, modules) => acceptTarget?.Invoke() == false ? null : modules.Single(m => !m.IsReadOnly),
                confirmAction: _ => true);
            Assert.IsTrue(editor.LoadBuiltIn());
            Assert.IsTrue(editor.CreatePccModule(Path.Combine(cooked.FullName, "BIOG_Test_GalaxyMap.pcc"),
                ModuleColor.Cyan, new ModuleIdReservations(Map: new RowIdRange(8000, 8099))), editor.ErrorMessage);
            Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
            Assert.IsTrue(editor.ShowOnMap(new(GalaxyMapTable.Planet, 6)));
            check(editor);
        }
        finally { folder.Delete(true); }
    }
}
