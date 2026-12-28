using System.IO;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Tests;

internal static partial class Program
{
    private static void FinderPreservesIdentity()
    {
        WithFixture(folder =>
        {
            using var editor = new MainViewModel(new CsvGalaxyMapLoader(),
                workspaceStore: new GalaxyMapWorkspaceStore(Path.Combine(folder, "workspace.json")));
            True(editor.LoadFolder(folder), "Load sparse reference rows.");
            var results = editor.NavigationResults().ToList();
            var planet = results.Single(result => result.Key == new GalaxyMapRowKey(GalaxyMapTable.Planet, 1));
            True(planet.Matches("#1") && !planet.Matches("#11"), "Exact row query does not include prefixes.");
            True(results.Count(result => result.Matches("#1")) > 1, "Same row number in several tables.");
            var node = editor.HierarchyRoots.Single().Children.Single(n => n.Item.RowId == 6);
            node.IsExpanded = false;
            editor.HierarchySearch = "sol";
            True(node.IsExpanded, "Search opens the matching branch.");
            editor.HierarchySearch = string.Empty;
            True(!node.IsExpanded, "Clear restores the user's expanded branches.");

            var relayKey = new GalaxyMapRowKey(GalaxyMapTable.Relay, 1);
            editor.ShowOnMap(planet.Key);
            editor.ShowTable(relayKey.Table, relayKey.RowId);
            True(editor.ShowOnMap(relayKey), "Relay opens independently of the previous planet.");
            True(editor.SelectedNode is null && editor.Inspector.CurrentKey == relayKey,
                "A standalone row cannot retain a planet action from the previous selection.");
            True(editor.ShowOnMap(new(GalaxyMapTable.Map, 0)), "Valid zero map identity.");
            True(editor.Inspector.CurrentKey == planet.Key, "Unique map link opens its planet.");
            True(!editor.ShowOnMap(new(GalaxyMapTable.Planet, int.MaxValue)), "Missing rows are not substituted.");
        });
    }

    private static void InspectorFilterPreservesEditBuffer()
    {
        var row = new Planet { RowId = 17, NameText = "Original", Scale = 2 };
        var inspector = new PropertyInspectorViewModel();
        inspector.Inspect(row, true);
        var section = inspector.Sections.Single(group => group.Fields.Any(item => item.Name == "Scale"));
        section.IsExpanded = false;
        var field = section.Fields.Single(item => item.Name == "Scale");
        inspector.Filter = "object scale";
        var match = inspector.VisibleSections.Single();
        True(match.IsExpanded && ReferenceEquals(field, match.Fields.Single()), "Filtering reuses the original field.");
        field.Value = "invalid";
        inspector.Filter = "";
        True(field.HasError && !section.IsExpanded, "Filtering keeps invalid input and the previous expansion state.");
        inspector.Filter = "ActiveWorld";
        True(inspector.VisibleSections.Any(group => group.Fields.Any(item => item.Name == "ActiveWorld")),
            "The original column name works even with an editor label.");
        inspector.Inspect(new GalaxySystem { RowId = 17 });
        Equal("", inspector.Filter, "Different table with same ID resets the filter.");
    }

    private static void TableJumpPccRoundTrip()
    {
        WithTemporaryDirectory(folder =>
        {
            var dlc = Path.Combine(folder, "DLC_MOD_NAVIGATION");
            var cooked = Directory.CreateDirectory(Path.Combine(dlc, "CookedPCConsole")).FullName;
            File.WriteAllText(Path.Combine(dlc, "AutoLoad.ini"), "[ME1DLCMOUNT]\r\nModName=Navigation\r\nModMount=4123\r\n");
            var package = Path.Combine(cooked, "BIOG_Navigation.pcc");
            MainViewModel CreateEditor() => new(new CsvGalaxyMapLoader(),
                profileWorkspaceStore: new GalaxyMapProfileWorkspaceStore(Path.Combine(folder, "workspace.json")),
                profileStore: new GalaxyMapModuleProfileStore(Path.Combine(folder, "profiles")),
                editTargetSelector: (_, modules) => modules.Single(module => !module.IsReadOnly));

            using var editor = CreateEditor();
            True(editor.LoadBuiltIn(), "Load BASEGAME.");
            True(editor.CreatePccModule(package, ModuleColor.Magenta, TestReservations()), editor.ErrorMessage);
            var key = editor.Document!.Planets.Single(row => row.DisplayName == "Earth").Key;
            var table = editor.TableViewer;
            var planet = editor.ShowTable(key.Table, key.RowId)!;
            table.Search = $"#{key.RowId} Earth";
            Equal(planet, table.VisibleRows.Single(), "Exact ID plus a cell value identifies one row.");
            table.Search = "";
            var column = table.Columns.Single(c => c.Name == "NameText").Ordinal;
            True(table.CommitCellEdit(planet, column, "Terra").Succeeded, "Stage a same-ID override.");
            table.RefreshIfNeeded();
            table.StagedOnly = table.OverridesOnly = true;
            var edited = table.VisibleRows.Single();
            True(ReferenceEquals(planet, edited), "A scalar edit preserves the table's selected row.");
            var cell = edited.Cells[column];
            Equal("Terra", cell.DisplayValue, "New value displayed.");
            Equal("Earth", cell.LowerValue!, "Original value retained for comparison.");
            True(cell.IsStaged && cell.DiffersFromLowerInstance, "Changed cell highlighted.");
            editor.UndoCommand.Execute(null);
            True(table.NoMatches, "Undo removes the staged override from the filtered table.");
            editor.RedoCommand.Execute(null);
            True(table.VisibleRows.Single().Key == key, "Redo restores the same row.");
            True(editor.ShowOnMap(key), "Return to edited planet.");
            Equal("Sol", editor.CurrentSystem!.DisplayName, "Containing system opened.");
            Equal("Terra", editor.Inspector.Title, "Map and table share effective values.");
            True(editor.CommitPendingChanges(), editor.ErrorMessage);
            using var reopened = CreateEditor();
            True(reopened.LoadRememberedWorkspace(), reopened.ErrorMessage);
            var saved = reopened.ShowTable(key.Table, key.RowId)!;
            Equal("Terra", saved.Cells[column].DisplayValue, "PCC contains the edited value after reopening.");
            Equal("Earth", saved.Cells[column].LowerValue!, "BASEGAME is still intact.");
            True(!saved.Cells[column].IsStaged, "Saved row no longer has an uncommitted marker.");
        });
    }
}
