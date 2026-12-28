using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Module = LE1GalaxyMapEditor.Tests.TlkEditingTests.Module;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class TlkDisplayTests
{
    [TestMethod, TestCategory("Pcc")]
    public void StagingRefreshesTheCurrentMarkerInspectorAndSearchWithoutChangingThe2DA()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var earth = editor.Document!.PlanetsByRowId[6];
        Assert.IsTrue(editor.ShowOnMap(earth.Key));
        var node = editor.SelectedNode!;
        var map = editor.CurrentViewModel;
        string? notified = null;
        node.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HierarchyNodeViewModel.DisplayName)) notified = node.DisplayName;
        };
        editor.HierarchySearch = "Gaia";
        Assert.IsFalse(node.IsVisible);
        Assert.IsTrue(editor.StageTlk(fixture.Male, earth.Name, "Gaia", true).Succeeded);
        Assert.AreSame(map, editor.CurrentViewModel);
        Assert.AreEqual("Gaia", notified);
        Assert.IsTrue(node.IsVisible);
        Assert.AreEqual("Gaia", editor.Inspector.Title);
        var result = editor.NavigationResults().Single(item => item.Key == earth.Key);
        Assert.AreEqual("Gaia", result.Name);
        Assert.IsTrue(result.Matches("Earth"));
        editor.HierarchySearch = "Earth";
        Assert.IsTrue(node.IsVisible);
        Assert.AreEqual("Earth", earth.NameText);
        Assert.IsEmpty(editor.Workspace!.ActiveLayer!.Planets);

        editor.UndoCommand.Execute(null);
        Assert.AreEqual("Original", editor.SelectedNode!.DisplayName);
        Assert.AreEqual("Original", editor.Inspector.Title);
        editor.RedoCommand.Execute(null);
        Assert.AreEqual("Gaia", editor.SelectedNode!.DisplayName);
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
        Assert.AreEqual("Gaia", editor.Inspector.Title);
        Assert.AreEqual("Earth", editor.Document.PlanetsByRowId[6].NameText);
    }

    [TestMethod, TestCategory("Pcc")]
    public void StagingWithNoMapSelectionRefreshesTheDesignerAndKeepsItsDraftHistory()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var planet = editor.Document!.PlanetsByRowId[6];
        var designer = editor.CreatePlanetDesigner(planet.Key);
        editor.MapNamesChanged += designer.RefreshMapNames;
        var bump = designer.Groups.SelectMany(group => group.Fields)
            .Single(field => field.Definition.Id == "Bump_Amount").Primary;
        var initial = bump.Value;
        bump.Value = "0.8125";
        editor.HierarchySearch = "Gaia";
        Assert.IsNull(editor.SelectedNode);
        var root = editor.HierarchyRoots.Single();
        Assert.IsFalse(root.IsVisible);
        Assert.IsTrue(editor.StageTlk(fixture.Male, planet.Name, "Gaia", true).Succeeded);
        Assert.IsTrue(root.IsVisible);
        Assert.AreEqual("Gaia", designer.PlanetName);
        StringAssert.Contains(designer.Title, "Gaia");
        designer.PresetSearch = "Gaia";
        Assert.IsTrue(designer.PresetModules.SelectMany(m => m.Clusters).SelectMany(c => c.Systems)
            .SelectMany(s => s.Planets).Any(p => p.PlanetKey == planet.Key));
        Assert.AreEqual("0.8125", bump.Value);
        designer.UndoCommand.Execute(null);
        Assert.AreEqual(initial, bump.Value);
        Assert.AreEqual("Gaia", designer.PlanetName);
        editor.UndoCommand.Execute(null);
        Assert.AreEqual("Original", designer.PlanetName);
    }

    [TestMethod, TestCategory("Pcc")]
    public void TheSelectedInspectorTabKeepsItsOwnNameWhenAnotherVersionUsesADifferentStrRef()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var earth = editor.Document!.PlanetsByRowId[6];
        var row = editor.ShowTable(earth.Table, earth.RowId)!;
        var column = editor.TableViewer.Columns.ToList().FindIndex(c => c.Name == "Name");
        Assert.IsTrue(editor.TableViewer.CommitCellEdit(row, column, "721001").Succeeded);
        Assert.IsTrue(editor.ShowOnMap(earth.Key));
        Assert.IsTrue(editor.StageTlk(fixture.Male, 721001, "Gaia", true).Succeeded);
        Assert.AreEqual("Gaia", editor.SelectedNode!.DisplayName);
        editor.RowInstanceTabs.Single(tab => !tab.IsEffective).SelectCommand.Execute(null);
        Assert.AreEqual("Original", editor.Inspector.Title);

        Assert.IsTrue(editor.StageTlk(fixture.Male, earth.Name, "Terra", true).Succeeded);
        Assert.AreEqual("Terra", editor.Inspector.Title);
        Assert.AreEqual("Gaia", editor.SelectedNode.DisplayName);
        Assert.AreEqual("Earth", editor.Workspace!.ActiveLayer!.Planets.Single().NameText);
    }

    [TestMethod, TestCategory("Pcc")]
    public void StagedTextRespectsLocaleAndMountPriorityAndUpdatesTheOpenTableFilter()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var earth = editor.Document!.PlanetsByRowId[6];
        Assert.IsTrue(editor.ShowOnMap(earth.Key));
        Assert.IsTrue(editor.StageTlk(fixture.French, earth.Name, "La Terre", true).Succeeded);
        Assert.AreEqual("Original", editor.Inspector.Title);

        var row = editor.ShowTable(earth.Table, earth.RowId)!;
        editor.TableViewer.Search = "Gaia";
        Assert.IsEmpty(editor.TableViewer.VisibleRows);
        var lower = fixture.Male;
        Assert.IsTrue(editor.StageTlk(lower, earth.Name, "Gaia", true).Succeeded);
        Assert.AreSame(row, editor.TableViewer.VisibleRows.Single());
        Assert.AreEqual("Gaia", editor.SelectedNode!.DisplayName);
        fixture.OpenHigherModule();
        Assert.IsTrue(editor.ShowOnMap(earth.Key));
        Assert.AreEqual("Higher", editor.Inspector.Title);
        Assert.IsTrue(editor.StageTlk(fixture.Male, earth.Name, "", true).Succeeded);
        Assert.AreEqual("Earth", editor.SelectedNode!.DisplayName);
    }
}
