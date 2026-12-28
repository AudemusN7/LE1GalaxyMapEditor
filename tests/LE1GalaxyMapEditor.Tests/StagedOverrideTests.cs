using System.IO;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[TestClass]
public sealed class StagedOverrideTests
{
    [TestMethod, TestCategory("Pcc")]
    public void RelabellingSolInHigherModuleKeepsEarthsUncommittedCoordinateAfterReload()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Current);
        var folder = Directory.CreateTempSubdirectory("GalaxyMapStagedOverride-");
        try
        {
            var loader = new PccGalaxyMapLoader();
            GalaxyMapLayer CreateLayer(string tag, int priority)
            {
                var path = Path.Combine(folder.FullName, tag + ".pcc");
                new GalaxyMapTemplatePackageService().Create(path);
                var module = new GalaxyMapModule(tag, tag, ModuleColor.Cyan, folder.FullName,
                    isReadOnly: false, loadOrder: priority, galaxyMapPackagePath: path);
                return loader.Load(path, module);
            }

            var lower = CreateLayer("LOWER", 10);
            var higher = CreateLayer("HIGHER", 20);
            var baseLayer = new CsvGalaxyMapLoader().LoadBuiltInLayer();
            var workspace = new GalaxyMapWorkspace(baseLayer, [lower, higher]);
            var session = new EditorSession(workspace);
            var edits = new EditSessionService(session);
            var table = new InspectorEditWorkflow(session, edits);
            var earth = workspace.EffectiveDocument.PlanetsByRowId[6];
            var presentation = new HistoryPresentationState(earth.Key, NavigationTarget.Galaxy, null, false);

            workspace.SetActiveModule(lower.Module);
            var move = table.ApplyTableCellEdit(earth, "X", "0.75", lower.Module, presentation);
            Assert.IsTrue(move.Succeeded, move.Message);

            // Sol's label change copies its effective planets to the higher
            // module and updates their ActiveWorld values before either save.
            workspace.SetActiveModule(higher.Module);
            var sol = workspace.EffectiveDocument.SystemsByRowId[earth.SystemRowId];
            var rename = table.ApplyTableCellEdit(sol, "Label", "System03", higher.Module, presentation);
            Assert.IsTrue(rename.Succeeded, rename.Message);
            var staged = workspace.EffectiveDocument.PlanetsByRowId[earth.RowId];
            Assert.AreEqual(0.75, staged.X);
            Assert.AreEqual(30303, staged.ActiveWorld);
            Assert.IsFalse(lower.Planets.Single().CsvSnapshot!.IsDirty("ActiveWorld"));

            var commit = edits.Commit();
            Assert.IsTrue(commit.Succeeded, commit.Message);
            var savedLower = loader.Load(lower.SourcePackagePath!, lower.Module);
            var savedHigher = loader.Load(higher.SourcePackagePath!, higher.Module);
            Assert.AreEqual(0.75, savedLower.Planets.Single().X);
            Assert.AreEqual(30103, savedLower.Planets.Single().ActiveWorld);
            var reopened = new GalaxyMapWorkspace(baseLayer, [savedLower, savedHigher]);
            var winner = reopened.EffectiveDocument.PlanetsByRowId[earth.RowId];
            Assert.AreSame(higher.Module, winner.Origin!.Module);
            Assert.AreEqual(staged.ActiveWorld, winner.ActiveWorld);
            Assert.AreEqual(staged.X, winner.X, "The higher override must retain the lower module's staged X.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
