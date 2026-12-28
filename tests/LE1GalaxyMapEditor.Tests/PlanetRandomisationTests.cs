using System.Globalization;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using LE1GalaxyMapEditor.Workflows.Editing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass, TestCategory("Fast")]
public sealed class PlanetRandomisationTests
{
    [TestMethod]
    public void FilteredGroupRollChangesOnlyThatGroupAndMakesOneUndo()
    {
        var (designer, session, _) = Create();
        var original = session.Draft.Clone();
        designer.ParameterSearch = "Ocean_ColorR";
        var filtered = designer.VisibleGroups.Single();
        Assert.HasCount(1, filtered.Fields);
        var group = designer.Groups.Single(group => group.Name == "Ocean");
        Assert.AreSame(group.Randomisation, filtered.Randomisation);
        filtered.Randomisation!.RandomiseCommand.Execute(null);
        var changed = PlanetAppearanceCodec.ChangedColumns(original, session.Draft);
        Assert.IsNotEmpty(changed);
        var ocean = group.Fields.SelectMany(field => field.Definition.Columns).ToHashSet();
        Assert.IsTrue(changed.All(ocean.Contains));
        Assert.IsTrue(changed.Any(column => !filtered.Fields.Single().Definition.Columns.Contains(column)),
            "The button acts on the whole group even when the filter shows one field.");
        var variation = session.Draft.Clone();
        designer.UndoCommand.Execute(null);
        Assert.IsEmpty(PlanetAppearanceCodec.ChangedColumns(original, session.Draft));
        Assert.IsFalse(designer.UndoCommand.CanExecute(null));
        designer.RedoCommand.Execute(null);
        Assert.IsEmpty(PlanetAppearanceCodec.ChangedColumns(variation, session.Draft));
    }

    [TestMethod]
    public void GlobalRollRespectsLocksAndCustomTexturePathsWithoutModifyingIdentity()
    {
        var (designer, session, _) = Create();
        session.Draft["ContinentMask01"] = "DLC_MOD_Ocean.Materials.Custom";
        session.Draft["SunColor0"] = "0012345";
        session.Draft["Brightness0"] = "000.10";
        var original = session.Draft.Clone();
        designer.PreserveTextures = true;
        var locked = designer.Groups.Single(group => group.Name == "Atmosphere / Horizon");
        locked.Randomisation!.IsLocked = true;
        Assert.IsFalse(locked.Randomisation.RandomiseCommand.CanExecute(null));
        designer.RandomiseCommand.Execute(null);
        var changes = PlanetAppearanceCodec.ChangedColumns(original, session.Draft);
        Assert.IsNotEmpty(changes);
        var excluded = PlanetAppearanceSchema.Properties.Where(property =>
            property.Group == locked.Name || property.Editor is PlanetAppearanceEditorKind.Texture or PlanetAppearanceEditorKind.Shader ||
            property.Id is "SunColor0" or "Brightness0").SelectMany(property => property.Columns);
        Assert.IsEmpty(changes.Intersect(excluded).ToArray());
        foreach (var group in designer.Groups.Where(group => group.Randomisation is not null)) group.Randomisation!.IsLocked = true;
        Assert.IsFalse(designer.RandomiseCommand.CanExecute(null));
        designer.UnlockGroupsCommand.Execute(null);
        Assert.IsTrue(designer.RandomiseCommand.CanExecute(null));
        Assert.IsFalse(designer.UnlockGroupsCommand.CanExecute(null));
        designer.RandomisationStrength = 0;
        Assert.IsFalse(designer.RandomiseCommand.CanExecute(null));
        Assert.IsFalse(locked.Randomisation.RandomiseCommand.CanExecute(null));
    }

    [TestMethod]
    public void StrengthBlendsNumericValuesAndKeepsUnusedLightAndPackedAlpha()
    {
        var (_, session, workspace) = Create();
        var current = session.Draft;
        current["Bump_Amount"] = "4.0";
        current["SunColor1"] = "-1";
        var full = PlanetAppearanceRandomizer.Generate(current, workspace.BaseLayer.Planets, 184);
        var half = PlanetAppearanceRandomizer.Generate(current, workspace.BaseLayer.Planets, 184, options: new(50));
        var zero = PlanetAppearanceRandomizer.Generate(current, workspace.BaseLayer.Planets, 184, options: new(0));
        Assert.IsEmpty(PlanetAppearanceCodec.ChangedColumns(current, zero.Appearance));
        Assert.AreEqual(full.DonorRowId, half.DonorRowId);
        static double Value(PlanetAppearance input) => double.Parse(input["Bump_Amount"], CultureInfo.InvariantCulture);
        Assert.AreEqual((Value(current) + Value(full.Appearance)) * .5, Value(half.Appearance), 1e-6);
        Assert.AreEqual(255u, PlanetAppearanceCodec.ToRenderMaterial(half.Appearance).SunColor1 >> 24);
        Assert.AreEqual(current["SunColor0"], half.Appearance["SunColor0"]);
    }

    private static (PlanetDesignerViewModel Designer, PlanetDesignerSession Session, GalaxyMapWorkspace Workspace) Create()
    {
        var workspace = new GalaxyMapWorkspace(new CsvGalaxyMapLoader().LoadBuiltInLayer());
        var planet = workspace.EffectiveDocument.Planets.Single(item => item.NameText == "Earth");
        var session = new PlanetDesignerSession(planet);
        var designer = new PlanetDesignerViewModel(() => workspace, session,
            _ => throw new InvalidOperationException("Unapplied rolls may not write any row."),
            _ => false, _ => false, () => false, () => false, (_, _) => planet,
            new PlanetAppearanceTemplateStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName())));
        return (designer, session, workspace);
    }
}
