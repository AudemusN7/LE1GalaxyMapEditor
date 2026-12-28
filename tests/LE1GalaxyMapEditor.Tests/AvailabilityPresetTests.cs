using System.IO;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class AvailabilityPresetTests
{
    [TestMethod, TestCategory("Fast")]
    public void PresetsRecogniseOnlyCompleteVanillaTriplets()
    {
        var planet = new Planet();
        GalaxyMapDefaults.ApplyTemplateExtraValues(planet, PlanetCreationTemplate.HiddenAnomaly);
        Assert.IsFalse(AvailabilityPreset.Current(planet, AvailabilityScope.Visible));
        Assert.IsTrue(AvailabilityPreset.Current(planet, AvailabilityScope.Usable));
        Assert.IsFalse(AvailabilityPreset.Current(planet, AvailabilityScope.UsablePlanet));
        planet.SetExtraField("VisibleParameter", "0");
        Assert.IsNull(AvailabilityPreset.Current(planet, AvailabilityScope.Visible));
        var inspector = new PropertyInspectorViewModel();
        inspector.Inspect(planet, false);
        var rules = inspector.Sections.SelectMany(section => section.Rules).ToList();
        Assert.HasCount(3, rules);
        Assert.IsTrue(rules.All(rule => !rule.SetAlways.CanExecute(null) && !rule.SetNever.CanExecute(null)));
        inspector.Filter = "VisibleParameter";
        Assert.AreEqual("VisibleParameter", inspector.VisibleSections.Single().EditorFields.Single().Name);
    }

    [TestMethod, TestCategory("Pcc")]
    public void IndependentRulesMirrorLinkedColumnsAndSurviveCommit()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        var folder = Directory.CreateTempSubdirectory("LE1-map-rules-");
        try
        {
            var dlc = Path.Combine(folder.FullName, "DLC_MOD_GALAXY_EXPANDED");
            var cooked = Directory.CreateDirectory(Path.Combine(dlc, "CookedPCConsole")).FullName;
            File.WriteAllText(Path.Combine(dlc, "AutoLoad.ini"), "[ME1DLCMOUNT]\r\nModName=Map test\r\nModMount=4500\r\n");
            var path = Path.Combine(cooked, "BIOG_Test_GalaxyMap.pcc");
            using var editor = new MainViewModel(new CsvGalaxyMapLoader(),
                profileWorkspaceStore: new GalaxyMapProfileWorkspaceStore(Path.Combine(folder.FullName, "workspace.json")),
                profileStore: new GalaxyMapModuleProfileStore(Path.Combine(folder.FullName, "profiles")),
                editTargetSelector: (_, modules) => modules.Single(module => !module.IsReadOnly));
            Assert.IsTrue(editor.LoadBuiltIn());
            Assert.IsTrue(editor.CreatePccModule(path, ModuleColor.Purple, ModuleIdReservations.Empty), editor.ErrorMessage);
            InspectorRuleViewModel Rule(AvailabilityScope scope) => editor.Inspector.Sections
                .SelectMany(section => section.Rules).Single(rule => rule.Scope == scope);
            Planet Citadel() => editor.Document!.PlanetsByRowId[1];

            Assert.IsTrue(editor.ShowOnMap(Citadel().Key));
            Rule(AvailabilityScope.UsablePlanet).SetNever.Execute(null);
            Assert.AreEqual("975", Citadel().ExtraFields["UsablePlanetFunction"]);
            Assert.IsEmpty(editor.Workspace!.ActiveLayer!.PlotPlanets, "A button rule must not create a PlotPlanet override.");
            Assert.AreEqual("GALAXY_EXPANDED", editor.SelectedNode!.ModuleCaption);
            Assert.AreEqual("DLC_MOD_GALAXY_EXPANDED", editor.SelectedNode.ModuleTag);

            Rule(AvailabilityScope.Visible).SetNever.Execute(null);
            Assert.AreEqual("975", Citadel().PlotPlanet!.ExtraFields["VisibleFunction"]);
            Assert.AreEqual("974", Citadel().ExtraFields["UsableFunction"]);
            editor.UndoCommand.Execute(null);
            Assert.AreEqual("974", Citadel().ExtraFields["VisibleFunction"]);
            Assert.AreEqual("975", Citadel().ExtraFields["UsablePlanetFunction"]);
            Assert.IsEmpty(editor.Workspace.ActiveLayer!.PlotPlanets, "Undo removes the mirrored row together with the source edit.");
            editor.RedoCommand.Execute(null);

            Assert.IsTrue(editor.ShowOnMap(new(GalaxyMapTable.Cluster, 3)));
            Assert.IsNull(Rule(AvailabilityScope.Visible).Current);
            Rule(AvailabilityScope.Visible).SetAlways.Execute(null);
            Assert.IsTrue(editor.ShowOnMap(new(GalaxyMapTable.System, 4)));
            Rule(AvailabilityScope.Usable).SetNever.Execute(null);
            Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
            var saved = new PccGalaxyMapLoader().Load(path, editor.ActiveModule!);
            Assert.IsTrue(AvailabilityPreset.Current(saved.Clusters.Single(), AvailabilityScope.Visible));
            Assert.AreEqual("4681", saved.Clusters.Single().ExtraFields["UsableFunction"]);
            Assert.IsFalse(AvailabilityPreset.Current(saved.Systems.Single(), AvailabilityScope.Usable));
            Assert.IsFalse(AvailabilityPreset.Current(saved.Planets.Single(), AvailabilityScope.Visible));
            Assert.IsFalse(AvailabilityPreset.Current(saved.Planets.Single(), AvailabilityScope.UsablePlanet));
            Assert.IsFalse(AvailabilityPreset.Current(saved.PlotPlanets.Single(), AvailabilityScope.Visible));
            Assert.IsFalse(saved.PlotPlanets.Single().ExtraFields.ContainsKey("UsablePlanetFunction"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
