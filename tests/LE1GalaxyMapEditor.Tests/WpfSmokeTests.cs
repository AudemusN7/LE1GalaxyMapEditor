using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LE1GalaxyMapEditor;
using LE1GalaxyMapEditor.Controls;
using LE1GalaxyMapEditor.Converters;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Presentation;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using LE1GalaxyMapEditor.Views;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;
using LE1GalaxyMapEditor.Workflows.Ports;
using LE1GalaxyMapEditor.Workflows.Queries;
using LegendaryExplorerCore.Packages;

namespace LE1GalaxyMapEditor.Tests;

internal static partial class Program
{
    private static void WpfViewsComposeAfterLoad()
    {
        WithFixture(folder =>
        {
            var application = new App(launchEditor: false);
            application.InitializeComponent();
            application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            TlkEditingTests.CheckDialogPairing();
            CheckPickerFeedback(folder);
            Exception? dispatcherFailure = null;
            application.DispatcherUnhandledException += (_, eventArgs) =>
            {
                dispatcherFailure = eventArgs.Exception;
                eventArgs.Handled = true;
            };

            using var viewModel = new MainViewModel(
                new CsvGalaxyMapLoader(),
                new GalaxyMapTextureService(),
                new GalaxyMapWorkspaceStore(Path.Combine(folder, "workspace.json")));
            True(viewModel.LoadBuiltIn(), "embedded BASEGAME loads");

            string settings = Path.Combine(folder, "preferences.json");
            File.WriteAllText(settings, "invalid file");
            var store = new EditorPreferencesStore(settings);
            var defaults = store.Load();
            True(defaults.Names && defaults.Surfaces && !defaults.Grid, "Invalid preferences use safe defaults.");
            var chosen = defaults with
            {
                Grid = true, Relays = false, Surfaces = false, Animate = false, Names = false, TargetingLines = false,
                Designer = new DesignerPreferences { Lighting = false, Paused = true, CloudSpeed = 2.5, KeepTextures = true }
            };
            store.Save(chosen);
            var window = new MainWindow(store) { DataContext = viewModel };
            Equal($"LE1 Galaxy Map Editor · {Infrastructure.ApplicationInfo.Version}", window.Title, "Main caption shows the build version.");
            Compose(window, application.Dispatcher);
            NotNull(window.FindName("MapSquare"), "main map composes");
            var viewport = (SquareViewport)window.FindName("MapViewport");
            // This smoke test never shows the window. Give its content the same
            // layout pass a live HWND would provide before issuing zoom steps.
            Compose((FrameworkElement)window.Content, application.Dispatcher);
            True(window.GridToggle.IsChecked == true && viewModel.IsCoordinateGridVisible, "Grid restores from preferences.");
            True(!viewport.ShowLabels && !viewport.ShowReticle && !viewport.Animate && !viewport.ShowRelays &&
                 window.Surfaces.IsChecked == false, "All map display settings restore before the first frame.");
            window.GridToggle.IsChecked = false;
            viewport.ShowLabels = true;
            window.Surfaces.IsChecked = true;
            True(!viewModel.IsCoordinateGridVisible && !viewModel.HasPendingChanges, "View settings stay out of the workspace.");
            True(viewport.ActualWidth > 0 && viewport.ActualHeight > 0, "The map has a zoomable extent.");
            var tools = (MapNavigator)window.FindName("NavigationTools");
            var fit = (Button)tools.FindName("FitButton");
            True(!fit.IsEnabled, "Fit is disabled until the user zooms.");
            viewport.StepZoom(2);
            Compose(window, application.Dispatcher);
            True(fit.IsEnabled, "A zoomed map can be fitted.");
            fit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Compose(window, application.Dispatcher);
            True(!fit.IsEnabled && viewport.Zoom == 1, "Fitting restores the disabled state.");
            viewport.StepZoom(3);
            viewport.StepZoom(-3);
            Compose(window, application.Dispatcher);
            True(!fit.IsEnabled, "Returning by wheel steps also disables Fit.");

            var clusterNode = viewModel.HierarchyRoots.Single().Children.First();
            clusterNode.IsSelected = true;
            Compose(window, application.Dispatcher);
            True(viewModel.CurrentViewModel is ClusterViewModel, "cluster navigation composes");

            var systemNode = clusterNode.Children.First();
            systemNode.IsSelected = true;
            Compose(window, application.Dispatcher);
            True(viewModel.CurrentViewModel is SystemViewModel, "system navigation composes");
            var path = (StackPanel)window.FindName("MapPath");
            var labels = path.Children.Cast<FrameworkElement>().Where(element => element.Visibility == Visibility.Visible).ToArray();
            Equal(5, labels.Length, "The system path displays all levels and both separators.");
            foreach (var label in labels)
                Equal(MapFonts.Heading, label.GetValue(System.Windows.Documents.TextElement.FontFamilyProperty),
                    "Parent and current names keep the same heading face.");

            var horseHead = viewModel.HierarchyRoots.Single().Children.Single(node => node.DisplayName == "Horse Head Nebula");
            True(viewModel.ShowOnMap(horseHead.Children.First().Item.Key), "Open a system in Horse Head Nebula.");
            Compose((FrameworkElement)window.Content, application.Dispatcher, 1050, 620);
            var parentName = (TextBlock)path.Children.OfType<Button>().Last().Content;
            Equal("Horse Head Nebula", parentName.Text, "Long cluster names survive navigation.");
            foreach (var segment in new[] { parentName, path.Children.OfType<TextBlock>().Last() })
            {
                Equal(TextTrimming.None, segment.TextTrimming, "Map path segments do not trim.");
                True(double.IsPositiveInfinity(segment.MaxWidth), "The entire path can scale to the available width.");
            }

            var planet = viewModel.Document!.Planets.Single(row => row.DisplayName == "Earth");
            var table = (TableWorkspace)window.FindName("Tables");
            var grid = (DataGrid)table.FindName("TableGrid");
            foreach (var tab in viewModel.TableViewer.Tabs)
            {
                viewModel.ShowTable(tab.Table);
                Compose(window, application.Dispatcher, 1050, 620);
                Equal(viewModel.TableViewer.ColumnCount, grid.Columns.Count, "Columns follow the selected 2DA schema.");
                Equal(viewModel.TableViewer.RowCount, grid.Items.Count, "The grid displays all rows on a fresh tab.");
            }
            var mars = viewModel.Document.Planets.Single(row => row.DisplayName == "Mars");
            var marsRow = viewModel.ShowTable(mars.Table, mars.RowId)!;
            Compose(window, application.Dispatcher);
            grid.CurrentCell = new DataGridCellInfo(marsRow, grid.Columns[0]);
            Equal(mars.Key, table.ActiveRowKey!.Value, "Designer sees the selected planet.");
            viewModel.ShowTable(GalaxyMapTable.System);
            Compose(window, application.Dispatcher);
            True(table.ActiveRowKey?.Table != GalaxyMapTable.Planet, "Changing tables clears stale Designer targets.");
            table.ShowOnMap();
            True(viewModel.IsTableViewVisible, "Ctrl+J cannot navigate to a stale row from the previous table.");
            True(table.CellDetail.Text.Contains("Select a table cell"), "A missing selection explains the failed jump.");
            table.GoToColumn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            True(table.CellDetail.Text.Contains("column name"), "A blank column jump asks for a column.");
            viewModel.TableViewer.Search = "#99999999";
            Compose(window, application.Dispatcher);
            table.ColumnSearch.Text = "Name";
            table.GoToColumn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            True(table.CellDetail.Text.Contains("filters"), "Jumping with no visible rows explains how to show them.");
            var selected = viewModel.ShowTable(planet.Table, planet.RowId)!;
            viewModel.TableViewer.Search = $"#{planet.RowId}";
            Compose(window, application.Dispatcher);
            True(ReferenceEquals(grid.Items[0], selected) && grid.Items.Count == 1, "Filtered grid matches the requested row.");
            var cell = new DataGridCellInfo(selected, grid.Columns[0]);
            grid.CurrentCell = cell;
            grid.SelectedCells.Add(cell);
            // A toolbar click moves focus out of the DataGrid. The highlighted
            // cell remains selected after WPF clears its current-cell cursor.
            grid.CurrentCell = default;
            var show = (Button)table.FindName("MapButton");
            True(show.IsEnabled, "A selected row survives the toolbar focus change.");
            var nameCell = new DataGridCellInfo(selected, grid.Columns.Single(c => c.Header as string == "Name"));
            grid.CurrentCell = nameCell;
            grid.SelectedCells.Add(nameCell);
            grid.CurrentCell = default;
            var editTlk = (Button)table.FindName("TlkButton");
            True(editTlk.Visibility == Visibility.Visible, "The last active StrRef survives a multi-cell toolbar focus change.");
            show.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            True(viewModel.IsGalaxyViewVisible && !viewModel.IsTableViewVisible, "Show on map leaves the table workspace.");
            Compose(window, application.Dispatcher);
            Equal(planet.DisplayName, viewModel.Inspector.Title, "Map inspector reopens the selected row.");
            var review = new CommitPreviewWindow(new CommitPreview("Review", 1, 1,
                [new CommitPreviewSection("Navigation", "BIOG_Navigation.pcc",
                    [new CommitPreviewEntry("Earth", ["X changed"])])]));
            Compose(review, application.Dispatcher);
            var query = (TextBox)review.FindName("ReviewSearch");
            query.Text = "unknown";
            Equal(0, ((ItemsControl)review.FindName("ReviewSections")).Items.Count, "Review hides unrelated entries.");
            query.Text = "navigation earth";
            Equal(1, ((ItemsControl)review.FindName("ReviewSections")).Items.Count, "Review searches modules and entries together.");
            review.Close();

            window.Close();
            Equal(chosen with { Grid = false, Names = true, Surfaces = true },
                new EditorPreferencesStore(settings).Load(), "Closing saves toggles without replacing unopened Designer settings.");
            application.Shutdown();
            if (dispatcherFailure is not null)
            {
                throw new InvalidOperationException(
                    $"WPF dispatcher failure: {dispatcherFailure.Message}", dispatcherFailure);
            }
        });
    }
    private static void CheckPickerFeedback(string folder)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var picker = new ColorPickerWindow("-1");
        picker.RBox.Text = "17";
        Click(picker.ApplyFieldsButton);
        Equal("#FF11FFFF", picker.HexBox.Text, "A previously valid hex value cannot override a new red channel.");
        picker.HexBox.Text = "#80112233";
        Click(picker.ApplyFieldsButton);
        Equal("128", picker.ABox.Text, "Hex applies alpha.");
        Equal("51", picker.BBox.Text, "Hex applies blue.");
        picker.HexBox.Text = "#zzzzzzzz";
        Click(picker.UseButton);
        True(picker.Result is null && picker.ErrorText.Text.Length > 0, "Invalid hex cannot silently accept the old colour.");
        picker.BBox.Text = "256";
        Click(picker.ApplyFieldsButton);
        True(picker.ErrorText.Text.Contains("255"), "Invalid components explain their range.");
        picker.Close();

        var hdr = new HdrColorPickerWindow(System.Numerics.Vector4.One);
        hdr.IntensityBox.Text = "NaN";
        True(hdr.ErrorText.Text.Length > 0, "Invalid HDR intensity is reported.");
        hdr.IntensityBox.Text = "2";
        Equal("", hdr.ErrorText.Text, "Correcting the intensity clears the message.");
        hdr.Close();

        var module = new GalaxyMapModule("Test", "TEST", ModuleColor.Cyan, folder, false, 1000);
        var chooser = new ModuleTargetWindow([module]);
        True(chooser.UseModule.IsEnabled, "The preselected module can be accepted.");
        chooser.ModuleList.SelectedIndex = -1;
        True(!chooser.UseModule.IsEnabled, "Use module requires a selection.");
        chooser.Close();
        var setup = new ModuleSetupWindow(false, folder, "Test", "TEST", ModuleIdReservations.Empty,
            identityReadOnly: true, suggestedResourcePackages: [Path.Combine(folder, "Resource.pcc")]);
        True(!setup.RemoveResource.IsEnabled, "Remove requires a selected resource.");
        setup.ResourcePackageList.SelectedIndex = 0;
        True(setup.RemoveResource.IsEnabled, "The selected package can be removed.");
        Click(setup.RemoveResource);
        True(!setup.RemoveResource.IsEnabled, "Remove disables after removing the resource.");
        setup.Close();
    }

    private static void Compose(
        FrameworkElement element,
        Dispatcher dispatcher,
        double width = 1440,
        double height = 860)
    {
        element.InvalidateMeasure();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }

    private static HierarchyNodeViewModel FindNode(MainViewModel viewModel, Func<GalaxyMapRow, bool> predicate)
    {
        static IEnumerable<HierarchyNodeViewModel> Flatten(IEnumerable<HierarchyNodeViewModel> nodes)
        {
            foreach (var node in nodes)
            {
                yield return node;
                foreach (var child in Flatten(node.Children))
                {
                    yield return child;
                }
            }
        }

        return Flatten(viewModel.HierarchyRoots)
            .Single(node => node.Model is { } model && predicate(model));
    }
}
