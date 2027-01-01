using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using LE1GalaxyMapEditor.Workflows.Editing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
[TestCategory("Fast")]
public sealed class DesignerInspectorTests
{
    [TestMethod]
    public void PackedColoursRejectOverflowAndKeepSignedArgbValues()
    {
        var (designer, _) = CreateDesigner();
        var color = Field(designer, "SunColor1");
        color.Primary.Value = "4294967296";
        Assert.IsTrue(color.HasError);
        color.Primary.Value = "-1";
        Assert.IsFalse(color.HasError);
        Assert.AreEqual(uint.MaxValue, designer.CreateRenderMaterial().SunColor1);
        color.Primary.Value = "4294967295";
        Assert.IsFalse(color.HasError);
        Assert.AreEqual(uint.MaxValue, designer.CreateRenderMaterial().SunColor1);
    }

    [TestMethod]
    public void ChangedFilterAndResetTreatAnHdrValueAsOneUndoableField()
    {
        var (designer, session) = CreateDesigner();
        var ocean = Field(designer, "Ocean_Color");
        var original = designer.CreateOriginalMaterial().OceanColor;
        designer.BeginDraftPropertyEdit();
        ocean.Components[0].Value = "1.5";
        ocean.Components[2].Value = "0.6";
        ocean.Components[3].Value = "0.875";
        designer.EndDraftPropertyEdit();

        designer.ChangedOnly = true;
        designer.ParameterSearch = "Ocean_ColorB";
        Assert.AreEqual(1, designer.ChangedCount);
        Assert.AreSame(ocean, designer.VisibleGroups.Single().Fields.Single());
        Assert.AreEqual(original, designer.CreateOriginalMaterial().OceanColor);
        Assert.AreNotEqual(original, designer.CreateRenderMaterial().OceanColor);

        designer.ResetField(ocean);
        Assert.IsFalse(designer.IsDirty);
        Assert.AreEqual("0.250000", session.Draft["Ocean_ColorR"]);
        Assert.IsEmpty(designer.VisibleGroups);
        designer.UndoCommand.Execute(null);
        Assert.AreEqual(1.5f, designer.CreateRenderMaterial().OceanColor.X);
        Assert.AreEqual(0.875f, designer.CreateRenderMaterial().OceanColor.W);
        Assert.AreSame(ocean, designer.VisibleGroups.Single().Fields.Single());
    }

    [TestMethod]
    public void SameLeafTexturesAreIndividuallySelectableAndRestoreTheirExactPaths()
    {
        var (designer, session) = CreateDesigner();
        var texture = Field(designer, "Ocean_Texture");
        var choices = texture.TextureOptions.ToArray();
        var references = new HashSet<string>();
        foreach (var label in choices)
        {
            texture.Primary.Value = label;
            references.Add(session.Draft["Ocean_Texture"]);
        }

        Assert.Contains("DLC_A.Materials.Detail", references);
        Assert.Contains("DLC_B.Materials.Detail", references);
        Assert.Contains("BIOA_GXM10_T.GXM_DiffuseMask01", references);
        texture.Primary.Value = "GXM_DiffuseMask01";
        designer.ResetField(texture);
        Assert.AreEqual("DLC_B.Materials.Detail", session.Draft["Ocean_Texture"]);
        Assert.IsFalse(designer.IsDirty);
    }

    [TestMethod]
    public void CopyDraftExcludesShaderAndResetAllCanBeUndone()
    {
        var (designer, session) = CreateDesigner();
        Field(designer, "Shader").Primary.Value = "Other";
        Field(designer, "Bump_Amount").Primary.Value = "0.875";
        designer.CopyDraft();
        designer.ResetDraft();
        Assert.IsFalse(designer.IsDirty);
        designer.UndoCommand.Execute(null);
        Assert.AreEqual("Other", session.Draft.Shader);
        Assert.AreEqual(2, designer.ChangedCount);
        designer.RedoCommand.Execute(null);
        Assert.IsTrue(designer.PasteAppearance());
        Assert.AreEqual("Original", session.Draft.Shader);
        Assert.AreEqual(0.875f, designer.CreateRenderMaterial().BumpAmount);
        Assert.IsFalse(designer.ApplyCommand.CanExecute(null));
        Assert.IsFalse(designer.TryApply(), "A preview without a writable module must never reach the save callback.");
    }

    private static PlanetAppearanceFieldViewModel Field(PlanetDesignerViewModel designer, string id) =>
        designer.Groups.SelectMany(group => group.Fields).Single(field => field.Definition.Id == id);

    private static (PlanetDesignerViewModel, PlanetDesignerSession) CreateDesigner()
    {
        var planet = new Planet { RowId = 4, NameText = "Test", PlanetLevelType = 1 };
        foreach (var column in PlanetAppearanceSchema.Columns) planet.SetExtraField(column, "0");
        planet.SetExtraField("Shader", "Original");
        planet.SetExtraField("Ocean_ColorR", "0.250000");
        planet.SetExtraField("Ocean_Texture", "DLC_B.Materials.Detail");
        var session = new PlanetDesignerSession(planet);
        var workspace = new GalaxyMapWorkspace(new GalaxyMapLayer(GalaxyMapModule.BaseGame));
        var designer = new PlanetDesignerViewModel(
            () => workspace, session, _ => throw new InvalidOperationException("Unexpected apply"),
            _ => false, _ => false, () => false, () => false, (_, _) => planet,
            _ => throw new InvalidOperationException("Unexpected texture link"), _ => null,
            new PlanetAppearanceTemplateStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName())),
            packageTextureOptions: () => ["DLC_A.Materials.Detail", "DLC_B.Materials.Detail"]);
        return (designer, session);
    }
}
