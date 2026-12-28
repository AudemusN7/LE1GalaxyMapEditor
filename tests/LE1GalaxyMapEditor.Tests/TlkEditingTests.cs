using System.IO;
using System.Windows;
using System.Windows.Controls;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using LE1GalaxyMapEditor.Views;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.TLK;
using LegendaryExplorerCore.TLK.ME1;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class TlkEditingTests
{
    // Run in the existing WPF smoke test's application. WPF only permits one App per process.
    internal static void CheckDialogPairing()
    {
        CheckNewStringDialog();
        using var fixture = new Module();
        var editor = fixture.Editor;
        var service = fixture.Service;
        var targets = service.Targets(editor.ActiveModule);
        var male = fixture.Male;
        var female = fixture.Female;
        var french = fixture.French;
        var frenchPair = GalaxyMapTlkService.Counterpart(french, targets)!;
        Assert.IsTrue(editor.StageTlk(female, 73, "Different", false).Succeeded);
        Assert.IsTrue(editor.StageTlk(male, 99, "One side only", false).Succeeded);
        var dialog = new TlkEditorWindow(editor.ActiveModule!, service, targets, "73", editor.StageTlk);
        void Toggle()
        {
            dialog.Both.IsChecked = !dialog.Both.IsChecked;
            dialog.Both.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        dialog.Exports.SelectedItem = male;
        Assert.AreEqual("Also update Female TLK in this PCC", dialog.Both.Content);
        Assert.IsTrue(dialog.Both.IsChecked, "Divergent texts still default to a paired update.");
        Assert.IsFalse(dialog.Stage.IsEnabled);
        Assert.IsTrue(dialog.Entries.IsEnabled, "Browsing divergent strings must not start a draft.");
        Toggle();
        Toggle();
        Assert.IsTrue(dialog.Stage.IsEnabled, "Explicit rechecking can sync a divergent line.");
        Click(dialog.Revert);
        Assert.IsFalse(dialog.Stage.IsEnabled);
        dialog.StringId.Text = "99";
        Assert.IsTrue(dialog.Both.IsChecked, "A missing paired string is created by default.");
        dialog.Draft.Text = "New text for both";
        Click(dialog.Stage);
        Assert.AreEqual("New text for both", service.Text(male, 99));
        Assert.AreEqual("New text for both", service.Text(female, 99));

        Toggle();
        dialog.StringId.Text = "";
        dialog.StringId.Text = "73";
        dialog.Exports.SelectedItem = female;
        Assert.AreEqual("Also update Male TLK in this PCC", dialog.Both.Content);
        Assert.IsFalse(dialog.Both.IsChecked);
        dialog.Locales.SelectedItem = MELocalization.FRA;
        dialog.Exports.SelectedItem = french;
        Assert.IsFalse(dialog.Both.IsChecked, "Changing locale must preserve the opt-out.");
        dialog.Draft.Text = "Nouveau";
        Click(dialog.Stage);
        Assert.IsFalse(dialog.Both.IsChecked, "Staging must preserve the opt-out.");
        Assert.AreEqual("Nouveau", service.Text(french, 73));
        Assert.AreEqual("Keep this", service.Text(frenchPair, 73));
        dialog.Close();

        // Limit the dialog to an unpaired export, then switch back to a paired locale.
        var reopened = new TlkEditorWindow(editor.ActiveModule!, service,
            targets.Where(t => t != female).ToArray(), "73", editor.StageTlk);
        Assert.AreEqual(Visibility.Collapsed, reopened.Both.Visibility);
        reopened.Draft.Text = "Male only";
        Click(reopened.Stage);
        Assert.AreEqual("Male only", service.Text(male, 73));
        Assert.AreEqual("Different", service.Text(female, 73));
        reopened.Locales.SelectedItem = MELocalization.FRA;
        Assert.IsTrue(reopened.Both.IsChecked, "A new window starts with pairing on.");
        Assert.IsFalse(reopened.Stage.IsEnabled);
        reopened.Close();
    }

    private static void CheckNewStringDialog()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var service = fixture.Service;
        var dialog = new TlkEditorWindow(editor.ActiveModule!, service, service.Targets(editor.ActiveModule),
            "73", editor.StageTlk);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.Search.Text = "Keep";
        Click(dialog.NewString);
        Assert.AreEqual((Module.Id + 1).ToString(), dialog.StringId.Text);
        Assert.IsTrue(dialog.StringId.IsReadOnly);
        Assert.IsTrue(dialog.Revert.IsEnabled);
        Assert.IsFalse(dialog.Stage.IsEnabled);
        Click(dialog.Revert);
        Assert.AreEqual("73", dialog.StringId.Text);
        Assert.AreEqual("Keep this", dialog.Draft.Text);
        Assert.IsFalse(editor.HasPendingChanges);

        Click(dialog.NewString);
        dialog.Draft.Text = "New moon";
        Assert.IsFalse(dialog.NewString.IsEnabled);
        Click(dialog.Stage);
        Assert.AreEqual("", dialog.Search.Text);
        Assert.IsNotNull(dialog.Entries.SelectedItem);
        Assert.AreEqual("New moon", dialog.MapText.Text);
        Assert.IsTrue(dialog.CopyToDraft.IsEnabled);
        Assert.IsFalse(dialog.Stage.IsEnabled);
        Assert.AreEqual(4, editor.CreateCommitPreview().ChangeCount);
        dialog.Locales.SelectedItem = MELocalization.FRA;
        Assert.AreEqual("New moon", dialog.Draft.Text);
        dialog.Draft.Text = "Nouvelle lune";
        Click(dialog.Stage);
        Assert.AreEqual("Nouvelle lune", dialog.MapText.Text);
        Assert.AreEqual("New moon", service.Text(fixture.Male, Module.Id + 1));
        Click(dialog.NewString);
        Assert.AreEqual((Module.Id + 2).ToString(), dialog.StringId.Text);
        Click(dialog.Revert);
        dialog.Close();
    }

    [TestMethod, TestCategory("Pcc")]
    public void AppendUsesOneIdAndUndoStepAcrossTheMatchingLanguagePackages()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var service = fixture.Service;
        var male = fixture.Male;
        var path = male.PackagePath;
        string Sibling(string suffix) => Path.Combine(Path.GetDirectoryName(path)!,
            Path.GetFileNameWithoutExtension(path) + "_" + suffix + ".pcc");
        foreach (var suffix in new[] { "FE", "DE", "GE", "IE", "IT", "PL", "PLPC", "RA", "RU", "JA", "ES", "HU" })
            File.Copy(path, Sibling(suffix));
        var unrelated = Path.Combine(Path.GetDirectoryName(path)!, "Unrelated_GlobalTlk.pcc");
        File.Copy(path, unrelated);
        var untouched = new[] { unrelated, Sibling("HU"), editor.ActiveModule!.GalaxyMapPackagePath! }
            .ToDictionary(file => file, GalaxyMapPackageFingerprint.Capture);
        // The last ID in French is an unused slot and still needs to be preserved.
        RewriteTalk(fixture, fixture.French, new TLKStringRef(73, "Garder"),
            new TLKStringRef(Module.Id, "Terre"), new TLKStringRef(719000, null!, flags: 0));
        var plan = service.PlanAppend(male, service.Targets(editor.ActiveModule))!;
        Assert.AreEqual(719001, plan.StringRef);
        Assert.HasCount(26, plan.Targets);
        Assert.AreEqual("Terre", service.Find(MELocalization.FRA, Module.Id)?.Text);
        Assert.IsTrue(editor.StageTlk(male, plan.StringRef, "Luna", true, append: true).Succeeded);
        Assert.HasCount(13, editor.CreateCommitPreview().Sections);
        Assert.IsTrue(plan.Targets.All(t => service.Text(t, plan.StringRef) == "Luna"));
        editor.UndoCommand.Execute(null);
        Assert.IsFalse(editor.HasPendingChanges);
        Assert.IsTrue(plan.Targets.All(t => service.Text(t, plan.StringRef) is null));
        editor.RedoCommand.Execute(null);
        Assert.IsFalse(editor.StageTlk(male, plan.StringRef, "Overwrite", true, append: true).Succeeded);
        Assert.IsTrue(editor.StageTlk(male, plan.StringRef + 1, "Only male", false, append: true).Succeeded);
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);

        foreach (var file in plan.Targets.GroupBy(t => t.PackagePath))
        {
            using var reopened = MEPackageHandler.OpenLE1Package(file.Key, forceLoadFromDisk: true);
            foreach (var export in file)
            {
                Assert.AreEqual("Luna", Text(reopened, export, plan.StringRef));
                var entries = new ME1TalkFile(reopened, export.ExportIndex).StringRefs;
                var next = entries.SingleOrDefault(e => e.StringID == plan.StringRef + 1);
                if (export.ExportPath.EndsWith("_M")) Assert.AreEqual("Only male", next?.Data);
                else Assert.IsNull(next);
            }
        }
        foreach (var (file, before) in untouched)
            Assert.AreEqual(before, GalaxyMapPackageFingerprint.Capture(file));
    }

    [TestMethod, TestCategory("Pcc")]
    public void AppendRejectsStaleTranslationsBeforeStagingAndNeverWrapsPastIntMax()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var target = fixture.Male;
        var french = fixture.French;
        File.SetLastWriteTimeUtc(french.PackagePath, french.Fingerprint.LastWriteTimeUtc.AddMinutes(1));
        var attempt = editor.StageTlk(target, Module.Id + 1, "New", true, append: true);
        Assert.IsFalse(attempt.Succeeded);
        StringAssert.Contains(attempt.Error!, french.FileName);
        Assert.IsFalse(editor.HasPendingChanges);
        Assert.IsTrue(editor.StageTlk(target, int.MaxValue, "Last ID", false).Succeeded);
        Assert.IsNull(fixture.Service.PlanAppend(target, fixture.Service.Targets(editor.ActiveModule)));
    }

    [TestMethod, TestCategory("Pcc")]
    public void HistoryRestoresTalkSourcesWhenUndoDropsANewerMount()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var lower = fixture.Male;
        var planet = editor.Document!.Planets.Single(item => item.Name == Module.Id);
        Assert.IsTrue(editor.ShowOnMap(planet.Key));
        Assert.IsTrue(editor.StageTlk(lower, Module.Id, "Staged below", true).Succeeded);
        fixture.OpenHigherModule();
        var higher = editor.ActiveModule!;
        Assert.AreEqual("Higher", fixture.Service.Find(MELocalization.INT, Module.Id)?.Text);

        editor.UndoCommand.Execute(null);
        Assert.AreEqual(lower.ModuleTag, editor.Workspace!.Modules.Single().Tag);
        Assert.AreEqual("Original", fixture.Service.Find(MELocalization.INT, Module.Id)?.Text);
        Assert.IsEmpty(fixture.Service.Targets(higher));
        Assert.AreEqual("Original", editor.Inspector.Sections.SelectMany(section => section.Fields)
            .Single(field => field.Name == "Name").StrRefLookup?.Text);

        editor.RedoCommand.Execute(null);
        Assert.HasCount(2, editor.Workspace.Modules);
        Assert.AreEqual("Higher", fixture.Service.Find(MELocalization.INT, Module.Id)?.Text);
        Assert.AreEqual("Staged below", fixture.Service.Text(lower, Module.Id));
        Assert.HasCount(2, fixture.Service.Targets(higher));
    }

    [TestMethod, TestCategory("Pcc")]
    public void OrdinaryTextHistoryUsesTheAlreadyLoadedTalkFiles()
    {
        using var fixture = new Module();
        var target = fixture.Male;
        Assert.IsTrue(fixture.Editor.StageTlk(target, Module.Id, "Staged", true).Succeeded);
        using var locked = File.Open(target.PackagePath, FileMode.Open, FileAccess.Read, FileShare.None);
        fixture.Editor.UndoCommand.Execute(null);
        Assert.AreEqual("Original", fixture.Service.Find(MELocalization.INT, Module.Id)?.Text);
        fixture.Editor.RedoCommand.Execute(null);
        Assert.AreEqual("Staged", fixture.Service.Find(MELocalization.INT, Module.Id)?.Text);
    }

    [TestMethod, TestCategory("Pcc")]
    public void EditsAreUndoableReviewedAndPersistedToOnlyTheChosenExport()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var service = fixture.Service;
        var male = fixture.Male;
        var before = GalaxyMapPackageFingerprint.Capture(male.PackagePath);
        var otherLanguage = GalaxyMapPackageFingerprint.Capture(fixture.French.PackagePath);
        var mapBefore = GalaxyMapPackageFingerprint.Capture(editor.ActiveModule!.GalaxyMapPackagePath!);
        var key = editor.Document!.Planets.Single(planet => planet.Name == Module.Id).Key;
        Assert.IsTrue(editor.ShowOnMap(key));
        string? DisplayedText() => editor.Inspector.Sections.SelectMany(section => section.Fields)
            .Single(field => field.Name == "Name").StrRefLookup?.Text;

        Assert.AreEqual("Original", DisplayedText());
        const string text = "Terre d’origine\n第二行";
        Assert.IsTrue(editor.StageTlk(male, Module.Id, text, false).Succeeded);
        Assert.AreEqual(text, DisplayedText());
        Assert.AreEqual("Original", service.Text(fixture.Female, Module.Id));
        Assert.AreEqual(before, GalaxyMapPackageFingerprint.Capture(male.PackagePath));
        var review = editor.CreateCommitPreview();
        Assert.AreEqual(1, review.ChangeCount);
        var section = review.Sections.Single();
        Assert.AreEqual(male.FileName, section.FileName);
        StringAssert.Contains(section.Entries.Single().Title, male.ExportPath);
        StringAssert.Contains(section.Entries.Single().Details.Single(), text);

        editor.UndoCommand.Execute(null);
        Assert.AreEqual("Original", DisplayedText());
        Assert.IsFalse(editor.HasPendingChanges);
        editor.RedoCommand.Execute(null);
        Assert.AreEqual(text, DisplayedText());
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
        Assert.IsFalse(editor.HasPendingChanges);
        Assert.IsFalse(editor.UndoCommand.CanExecute(null));
        Assert.AreEqual(text, DisplayedText());
        Assert.AreEqual(otherLanguage, GalaxyMapPackageFingerprint.Capture(fixture.French.PackagePath));
        Assert.AreEqual(mapBefore, GalaxyMapPackageFingerprint.Capture(editor.ActiveModule!.GalaxyMapPackagePath!));
        using var reopened = MEPackageHandler.OpenLE1Package(male.PackagePath, forceLoadFromDisk: true);
        Assert.AreEqual(text, Text(reopened, male, Module.Id));
        Assert.AreEqual("Original", Text(reopened, fixture.Female, Module.Id));
        Assert.AreEqual("Keep this", Text(reopened, male, 73));
        Assert.IsNull(Text(reopened, male, 86));
    }

    [TestMethod, TestCategory("Pcc")]
    public void PairedNewAndPreviouslyUnusedStringsStayInTheirOwnLocale()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var french = fixture.French;
        var other = GalaxyMapPackageFingerprint.Capture(fixture.Male.PackagePath);
        Assert.IsTrue(editor.StageTlk(french, 719000, "Nouvelle planète", true).Succeeded);
        Assert.IsTrue(editor.StageTlk(french, 86, "Pleine lune", true).Succeeded);
        Assert.AreEqual(4, editor.CreateCommitPreview().ChangeCount);
        Assert.IsNull(fixture.Service.Find(MELocalization.INT, 719000));
        Assert.AreEqual("Nouvelle planète", fixture.Service.Find(MELocalization.FRA, 719000)?.Text);
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
        Assert.AreEqual(other, GalaxyMapPackageFingerprint.Capture(fixture.Male.PackagePath));
        using var saved = MEPackageHandler.OpenLE1Package(french.PackagePath, forceLoadFromDisk: true);
        var pair = fixture.Service.Targets(editor.ActiveModule).Where(target => target.Locale == MELocalization.FRA).ToArray();
        Assert.HasCount(2, pair);
        foreach (var export in pair)
        {
            Assert.AreEqual("Nouvelle planète", Text(saved, export, 719000));
            Assert.AreEqual("Pleine lune", Text(saved, export, 86));
            Assert.AreEqual("Terre", Text(saved, export, Module.Id));
        }
    }

    [TestMethod, TestCategory("Pcc")]
    public void DiscardRestoresOriginalAndExternalEditsBlockBothPccWrites()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var male = fixture.Male;
        var before = GalaxyMapPackageFingerprint.Capture(male.PackagePath);
        Assert.IsTrue(editor.StageTlk(male, Module.Id, "Ignored", false).Succeeded);
        editor.DiscardPendingChanges();
        Assert.AreEqual("Original", fixture.Service.Find(MELocalization.INT, Module.Id)?.Text);
        Assert.IsFalse(editor.HasPendingChanges);
        Assert.AreEqual(before, GalaxyMapPackageFingerprint.Capture(male.PackagePath));
        var planet = editor.Document!.Planets.Single(item => item.Name == Module.Id);
        var gridRow = editor.ShowTable(planet.Table, planet.RowId)!;
        var nameColumn = editor.TableViewer.Columns.Single(column => column.Name == "NameText").Ordinal;
        Assert.IsTrue(editor.TableViewer.CommitCellEdit(gridRow, nameColumn, "Second Earth").Succeeded);
        var map = editor.ActiveModule!.GalaxyMapPackagePath!;
        var originalMap = GalaxyMapPackageFingerprint.Capture(map);
        Assert.IsTrue(editor.StageTlk(fixture.Male, Module.Id, "Terra", true).Succeeded);
        File.SetLastWriteTimeUtc(male.PackagePath, before.LastWriteTimeUtc.AddMinutes(5));
        var outside = GalaxyMapPackageFingerprint.Capture(male.PackagePath);
        Assert.IsFalse(editor.CommitPendingChanges());
        StringAssert.Contains(editor.ErrorMessage, "changed outside");
        Assert.AreEqual(originalMap, GalaxyMapPackageFingerprint.Capture(map));
        Assert.AreEqual(outside, GalaxyMapPackageFingerprint.Capture(male.PackagePath));
        Assert.IsTrue(editor.HasPendingChanges);
    }

    [TestMethod, TestCategory("Pcc")]
    public void EditingOneSiblingDoesNotHideTheOtherInMergedLookups()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var female = fixture.Female;
        Assert.IsTrue(editor.StageTlk(female, Module.Id, "Female line", false).Succeeded);
        Assert.AreEqual("Female line", fixture.Service.Text(female, Module.Id));
        Assert.AreEqual("Original", fixture.Service.Find(MELocalization.INT, Module.Id)?.Text,
            "The normal lookup still reads the higher-priority male export.");
        Assert.IsTrue(editor.StageTlk(fixture.Male, Module.Id, "Male line", false).Succeeded);
        Assert.AreEqual("Male line", fixture.Service.Find(MELocalization.INT, Module.Id)?.Text);
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
        using var saved = MEPackageHandler.OpenLE1Package(female.PackagePath, forceLoadFromDisk: true);
        Assert.AreEqual("Female line", Text(saved, female, Module.Id));
        Assert.AreEqual("Male line", Text(saved, fixture.Male, Module.Id));
    }

    [TestMethod, TestCategory("Pcc")]
    public void TextOnlyCommitDoesNotRewriteAnUnchangedWorkspace()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var target = fixture.Male;
        Assert.IsTrue(editor.StageTlk(target, 73, "Updated", false).Succeeded);
        using var locked = File.Open(fixture.Settings, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
        Assert.IsFalse(editor.HasPendingChanges);
        using var reopened = MEPackageHandler.OpenLE1Package(target.PackagePath, forceLoadFromDisk: true);
        Assert.AreEqual("Updated", Text(reopened, target, 73));
    }

    [TestMethod, TestCategory("Pcc")]
    public void LockedSecondPackageLeavesOnlyItsOwnChangesPendingForRetry()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var first = fixture.Male;
        var second = fixture.French;
        Assert.IsTrue(editor.StageTlk(first, Module.Id, "First", true).Succeeded);
        Assert.IsTrue(editor.StageTlk(second, Module.Id, "Second", true).Succeeded);
        using (File.Open(second.PackagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.IsFalse(editor.CommitPendingChanges());
            Assert.AreEqual(2, editor.PendingChangeCount);
            Assert.AreEqual(second.Fingerprint, GalaxyMapPackageFingerprint.Capture(second.PackagePath));
            Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(second.PackagePath)!, "*.commit.pcc"));
        }
        var firstSaved = GalaxyMapPackageFingerprint.Capture(first.PackagePath);
        Assert.AreNotEqual(first.Fingerprint, firstSaved);
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
        Assert.IsFalse(editor.HasPendingChanges);
        Assert.AreEqual(firstSaved, GalaxyMapPackageFingerprint.Capture(first.PackagePath));
        Assert.AreEqual("First", fixture.Service.Text(fixture.Male, Module.Id));
        Assert.AreEqual("Second", fixture.Service.Text(fixture.French, Module.Id));
    }

    [TestMethod, TestCategory("Pcc")]
    public void GalaxyMapAndResourcePccCannotAlsoBeTalkWriteTargets()
    {
        using var fixture = new Module();
        var target = fixture.Male;
        var module = fixture.Editor.ActiveModule!;
        foreach (bool isMap in new[] { true, false })
        {
            var overlap = new GalaxyMapModule(module.Name, module.Tag, module.Color, module.FolderPath,
                false, module.LoadOrder, galaxyMapPackagePath: isMap ? target.PackagePath : module.GalaxyMapPackagePath,
                resourcePackagePaths: isMap ? [] : [target.PackagePath]);
            Assert.IsFalse(fixture.Service.Targets(overlap).Contains(target));
            Assert.Throws<InvalidOperationException>(() => TlkPackageWriter.Write(overlap,
                [new TlkTextEdit(target, Module.Id, "Original", "Unsuitable")]));
        }
        Assert.AreEqual(target.Fingerprint, GalaxyMapPackageFingerprint.Capture(target.PackagePath));
    }

    [TestMethod, TestCategory("Pcc")]
    public void RepeatedEmptySlotsSurviveEditingAndAddingRealStrings()
    {
        using var fixture = new Module();
        var target = fixture.Male;
        RewriteTalk(fixture, target,
            new TLKStringRef(0, null!, flags: 0), new TLKStringRef(0, null!, flags: 0),
            new TLKStringRef(73, "Keep this"), new TLKStringRef(86, null!, flags: 0),
            new TLKStringRef(Module.Id, "Original"));

        var editor = fixture.Editor;
        Assert.HasCount(4, fixture.Service.Targets(editor.ActiveModule),
            "Pinnacle Station uses repeated empty StrRef 0 slots for padding.");
        target = fixture.Male;
        Assert.IsTrue(editor.StageTlk(target, Module.Id, "New", true).Succeeded);
        Assert.IsTrue(editor.StageTlk(target, 719001, "Addition", false).Succeeded);
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);

        using var reopened = MEPackageHandler.OpenLE1Package(target.PackagePath, forceLoadFromDisk: true);
        var entries = new ME1TalkFile(reopened, target.ExportIndex).StringRefs;
        Assert.AreEqual(42, reopened.GetUExport(target.ExportIndex).GetProperty<IntProperty>("CustomMetadata").Value);
        Assert.HasCount(6, entries);
        Assert.AreEqual(2, entries.Count(entry => entry.StringID == 0 && entry.Flags == 0));
        Assert.AreEqual(0, entries.Single(entry => entry.StringID == 86).Flags);
        Assert.AreEqual("Keep this", Text(reopened, target, 73));
        Assert.AreEqual("New", Text(reopened, target, Module.Id));
        Assert.AreEqual("New", Text(reopened, fixture.Female, Module.Id));
        Assert.AreEqual("Addition", Text(reopened, target, 719001));
    }

    [TestMethod, TestCategory("Pcc")]
    [DataRow(1, Module.Id)]
    [DataRow(2, 123)]
    public void UnsupportedOrAmbiguousEntriesCannotBeSilentlyRewritten(int flags, int otherId)
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var target = fixture.Male;
        RewriteTalk(fixture, target, new TLKStringRef(Module.Id, "Original -1"),
            new TLKStringRef(otherId, "Hidden payload", flags: flags));
        var before = GalaxyMapPackageFingerprint.Capture(target.PackagePath);
        target = target with { Fingerprint = before };
        Assert.IsFalse(fixture.Service.Targets(editor.ActiveModule).Contains(target));
        Assert.IsFalse(editor.StageTlk(target, Module.Id, "New -1", false).Succeeded);
        Assert.Throws<GalaxyMapLoadException>(() => TlkPackageWriter.Write(editor.ActiveModule!,
            [new TlkTextEdit(target, Module.Id, "Original -1", "New -1")]));
        Assert.AreEqual(before, GalaxyMapPackageFingerprint.Capture(target.PackagePath));
        Assert.IsTrue(editor.StageTlk(fixture.Female, 73, "Safe edit", false).Succeeded);
        Assert.IsTrue(editor.CommitPendingChanges(), editor.ErrorMessage);
        using var saved = MEPackageHandler.OpenLE1Package(target.PackagePath, forceLoadFromDisk: true);
        Assert.AreEqual("Safe edit", Text(saved, fixture.Female, 73));
    }

    private static void RewriteTalk(Module fixture, TlkExportTarget target, params TLKStringRef[] entries)
    {
        using (var package = MEPackageHandler.OpenLE1Package(target.PackagePath, forceLoadFromDisk: true))
        {
            var encoder = new HuffmanCompression();
            encoder.LoadInputData(entries.ToList());
            var export = package.GetUExport(target.ExportIndex);
            export.WriteProperty(new IntProperty(42, "CustomMetadata"));
            encoder.SerializeTalkfileToExport(export);
            package.Save(target.PackagePath);
        }
        fixture.Service.Reload(fixture.Editor.Workspace!.Modules);
    }

    [TestMethod, TestCategory("Pcc")]
    public void RejectsForeignTargetsAndRestagingOriginalClearsOnlyThatString()
    {
        using var fixture = new Module();
        var editor = fixture.Editor;
        var male = fixture.Male;
        Assert.IsEmpty(fixture.Service.Targets(GalaxyMapModule.BaseGame));
        Assert.IsFalse(editor.StageTlk(male with { ModuleTag = "OTHER" }, 1, "unsafe", false).Succeeded);
        Assert.IsFalse(editor.StageTlk(male with { Locale = MELocalization.DEU }, 1, "unsafe", false).Succeeded);
        Assert.IsFalse(editor.StageTlk(male, 0, "unsafe", false).Succeeded);
        Assert.IsFalse(editor.StageTlk(male, 1, "nul\0value", false).Succeeded);
        Assert.IsFalse(editor.HasPendingChanges);
        Assert.IsTrue(editor.StageTlk(male, 73, "Pending", false).Succeeded);
        Assert.IsTrue(editor.StageTlk(male, Module.Id, "Terra", false).Succeeded);
        Assert.IsTrue(editor.StageTlk(male, Module.Id, "Original", false).Succeeded);
        Assert.AreEqual(1, editor.PendingChangeCount);
        Assert.AreEqual("Original", fixture.Service.Find(MELocalization.INT, Module.Id)?.Text);
        Assert.AreEqual("Pending", fixture.Service.Find(MELocalization.INT, 73)?.Text);
    }

    private static string? Text(IMEPackage package, TlkExportTarget export, int id)
        => new ME1TalkFile(package, export.ExportIndex).StringRefs.Single(entry => entry.StringID == id).Data;

    internal sealed class Module : IDisposable
    {
        public const int Id = 135833;
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("GalaxyMapTlk-");
        public MainViewModel Editor { get; }
        public string Settings => Path.Combine(_folder.FullName, "workspace.json");
        public GalaxyMapTlkService Service { get; }
        private IReadOnlyList<TlkExportTarget> Targets => Service.Targets(Editor.ActiveModule);
        public TlkExportTarget Male => Targets.Single(t => t.Locale == MELocalization.INT && t.ExportPath.EndsWith("_M"));
        public TlkExportTarget Female => Targets.Single(t => t.Locale == MELocalization.INT && !t.ExportPath.EndsWith("_M"));
        public TlkExportTarget French => Targets.Single(t => t.Locale == MELocalization.FRA && t.ExportPath.EndsWith("_M"));

        public Module()
        {
            LegendaryExplorerCoreService.Initialize(TaskScheduler.Current);
            var root = _folder.FullName;
            var dlc = Path.Combine(root, "DLC_MOD_TLK");
            var cooked = Directory.CreateDirectory(Path.Combine(dlc, "CookedPCConsole")).FullName;
            File.WriteAllText(Path.Combine(dlc, "AutoLoad.ini"),
                "[Packages]\nGlobalTalkTable1=DLC_MOD_TLK_GlobalTlk.GlobalTlk_tlk\n[ME1DLCMOUNT]\nModName=TLK editing\nModMount=9810\n");
            var template = new GalaxyMapTemplatePackageService().Create(Path.Combine(root, "Template.pcc"), []);
            CreateTalkFile(template, Path.Combine(cooked, "DLC_MOD_TLK_GlobalTlk.pcc"), "Original");
            CreateTalkFile(template, Path.Combine(cooked, "DLC_MOD_TLK_GlobalTlk_FR.pcc"), "Terre");
            Service = new GalaxyMapTlkService(Path.Combine(root, "absent.json"));
            Editor = new MainViewModel(new CsvGalaxyMapLoader(), tlkService: Service,
                profileWorkspaceStore: new GalaxyMapProfileWorkspaceStore(Settings),
                profileStore: new GalaxyMapModuleProfileStore(Path.Combine(root, "modules")));
            Assert.IsTrue(Editor.LoadBuiltIn(), Editor.ErrorMessage);
            Assert.IsTrue(Editor.CreatePccModule(Path.Combine(cooked, "BIOG_TlkTest.pcc"), ModuleColor.Green,
                new ModuleIdReservations(new(100,199), new(1000,1099), new(10000,10099), new(1000,1099), new(1000,1099))),
                Editor.ErrorMessage);
            Assert.IsTrue(Editor.CommitPendingChanges(), Editor.ErrorMessage);
            Assert.HasCount(4, Targets, string.Join("; ", Service.Diagnostics));
        }

        public void OpenHigherModule()
        {
            var dlc = Path.Combine(_folder.FullName, "DLC_MOD_HIGHER");
            var cooked = Directory.CreateDirectory(Path.Combine(dlc, "CookedPCConsole")).FullName;
            File.WriteAllText(Path.Combine(dlc, "AutoLoad.ini"),
                "[Packages]\nGlobalTalkTable1=DLC_MOD_HIGHER_GlobalTlk.GlobalTlk_tlk\n[ME1DLCMOUNT]\nModName=Higher\nModMount=9811\n");
            CreateTalkFile(Path.Combine(_folder.FullName, "Template.pcc"),
                Path.Combine(cooked, "DLC_MOD_HIGHER_GlobalTlk.pcc"), "Higher");
            var package = new GalaxyMapTemplatePackageService().Create(Path.Combine(cooked, "BIOG_Higher.pcc"));
            Assert.IsTrue(Editor.OpenExistingModule(package), Editor.ErrorMessage);
        }

        private static void CreateTalkFile(string template, string path, string original)
        {
            using var package = MEPackageHandler.OpenLE1Package(template, forceLoadFromDisk: true);
            foreach (var name in new[] { "GlobalTlk_tlk", "GlobalTlk_tlk_M" })
            {
                var export = package.CreateExport(name, "BioTlkFile", indexed: false);
                var encoder = new HuffmanCompression();
                encoder.LoadInputData([new TLKStringRef(Id, original), new TLKStringRef(73, "Keep this"),
                    new TLKStringRef(86, null!, flags: 0)]);
                encoder.SerializeTalkfileToExport(export);
            }
            package.Save(path);
        }

        public void Dispose()
        {
            Editor.Dispose();
            _folder.Delete(recursive: true);
        }
    }
}
