using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LE1GalaxyMapEditor.Controls;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using LE1GalaxyMapEditor.Views;
using LE1GalaxyMapEditor.Infrastructure;

namespace LE1GalaxyMapEditor;

public partial class MainWindow : Window
{
    private PlanetDesignerWindow? _planetDesigner;
    private MainViewModel? _subscribedViewModel;
    private HierarchyNodeViewModel? _coordinateDragNode;
    private Point _coordinateDragStart;
    private Point _coordinateDragOffset;
    private bool _coordinateDragMoved;

    private readonly EditorPreferencesStore _preferenceStore;
    private readonly EditorPreferences _initialPreferences;
    private DesignerPreferences _designerPreferences;

    public MainWindow() : this(new EditorPreferencesStore()) { }

    internal MainWindow(EditorPreferencesStore preferenceStore)
    {
        _preferenceStore = preferenceStore;
        _initialPreferences = preferenceStore.Load();
        _designerPreferences = _initialPreferences.Designer;
        InitializeComponent();
        Title += $" · {ApplicationInfo.Version}";
        MapViewport.ShowRelays = _initialPreferences.Relays;
        MapViewport.ShowLabels = _initialPreferences.Names;
        MapViewport.ShowReticle = _initialPreferences.TargetingLines;
        MapViewport.Animate = _initialPreferences.Animate;
        Surfaces.IsChecked = _initialPreferences.Surfaces;
        DarkTitleBar.Apply(this);
        Loaded += SurfaceModeChanged;
        Surfaces.Checked += SurfaceModeChanged;
        Surfaces.Unchecked += SurfaceModeChanged;
        InspectorPane.TableRequested += ShowTable;
        Finder.TableRequested += ShowTable;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        DataContextChanged += MainWindow_OnDataContextChanged;
        MapSquare.PreviewMouseMove += OnMapSquarePreviewMouseMove;
        MapSquare.PreviewMouseLeftButtonDown += OnMapSquarePreviewMouseLeftButtonDown;
        MapSquare.PreviewMouseLeftButtonUp += OnMapSquarePreviewMouseLeftButtonUp;
        MapSquare.LostMouseCapture += OnMapSquareLostMouseCapture;
        MapSquare.MouseLeave += OnMapSquareMouseLeave;
        CoordinateGrid.IsVisibleChanged += OnCoordinateGridIsVisibleChanged;
        PreviewKeyDown += MainWindow_OnPreviewKeyDown;
        PreviewKeyUp += MainWindow_OnPreviewKeyUp;
        Deactivated += MainWindow_OnDeactivated;
        Closed += MainWindow_OnClosed;
        Closing += MainWindow_OnClosing;
    }

    private void MainWindow_OnClosing(object? sender, CancelEventArgs eventArgs)
    {
        EndCoordinateDrag(cancel: true);
        // WPF closes owned windows without raising their Closing event.
        // Apply the draft before checking the shared commit history.
        if (!FinishEditing() || (_planetDesigner is { } designer && !designer.ConfirmClose()))
        {
            eventArgs.Cancel = true;
            return;
        }
        if (DataContext is not MainViewModel { HasPendingChanges: true } viewModel)
        {
            return;
        }

        var dialog = new ConfirmationWindow(
            "Uncommitted galaxy-map changes",
            "There are uncommitted module changes. Commit them before closing?",
            "Commit",
            "Discard",
            "Cancel")
        {
            Owner = this
        };
        dialog.ShowDialog();
        if (dialog.Choice == ConfirmationChoice.Cancel)
        {
            eventArgs.Cancel = true;
        }
        else if (dialog.Choice == ConfirmationChoice.Primary && !viewModel.CommitPendingChanges())
        {
            eventArgs.Cancel = true;
        }
        else if (dialog.Choice == ConfirmationChoice.Secondary)
        {
            viewModel.AbandonPendingChangesForShutdown();
        }
    }

    private void OnMapSquarePreviewMouseMove(object sender, MouseEventArgs eventArgs)
    {
        var shiftHeld = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        UpdateShiftDragMode(shiftHeld);

        var position = eventArgs.GetPosition(MapSquare);
        if (_coordinateDragNode is not null)
        {
            PreviewCoordinateDrag(position);
            eventArgs.Handled = true;
            if (eventArgs.LeftButton != MouseButtonState.Pressed) EndCoordinateDrag(cancel: false);
        }

        if (CoordinateGrid.IsVisible)
        {
            CoordinateGrid.ShowCursor(position);
        }
        else
        {
            CoordinateGrid.HideCursor();
        }
    }

    private void PreviewCoordinateDrag(Point position)
    {
        if (_coordinateDragNode?.Model is not { } row || DataContext is not MainViewModel editor) return;
        if (!_coordinateDragMoved &&
            Math.Abs(position.X - _coordinateDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - _coordinateDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _coordinateDragMoved = true;
        var normalized = CoordinateGridLayer.NormalizePosition(position, MapSquare.RenderSize);
        editor.PreviewCoordinateDrag(row,
            new Point(normalized.X + _coordinateDragOffset.X, normalized.Y + _coordinateDragOffset.Y));
    }

    private void OnMapSquarePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs eventArgs)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ||
            FindHierarchyNode(eventArgs.OriginalSource as DependencyObject) is not { Model: { } row } node ||
            DataContext is not MainViewModel { IsAddingRelay: false } viewModel)
        {
            return;
        }

        UpdateShiftDragMode(true);
        viewModel.SelectMapNode(node);
        eventArgs.Handled = true;
        if (!viewModel.BeginCoordinateDrag(row))
        {
            return;
        }

        if (!Mouse.Capture(MapSquare, CaptureMode.SubTree))
        {
            viewModel.CompleteCoordinateDrag(cancel: true);
            return;
        }
        _coordinateDragNode = node;
        var position = eventArgs.GetPosition(MapSquare);
        var normalized = CoordinateGridLayer.NormalizePosition(
            position,
            new Size(MapSquare.ActualWidth, MapSquare.ActualHeight));
        var rowCoordinates = RowCoordinates(row);
        _coordinateDragStart = position;
        _coordinateDragOffset = new Point(
            rowCoordinates.X - normalized.X,
            rowCoordinates.Y - normalized.Y);
        _coordinateDragMoved = false;
        CoordinateGrid.ShowCursor(position);
    }

    private void OnMapSquarePreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs eventArgs)
    {
        if (_coordinateDragNode is null)
        {
            return;
        }

        eventArgs.Handled = true;
        PreviewCoordinateDrag(eventArgs.GetPosition(MapSquare));
        EndCoordinateDrag(cancel: false);
    }

    private void OnMapSquareLostMouseCapture(object sender, MouseEventArgs eventArgs)
    {
        if (_coordinateDragNode is not null && !MapSquare.IsMouseCaptured)
        {
            EndCoordinateDrag(cancel: eventArgs.LeftButton == MouseButtonState.Pressed);
        }
    }

    private void OnMapSquareMouseLeave(object sender, MouseEventArgs eventArgs)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _coordinateDragNode is null)
        {
            CoordinateGrid.HideCursor();
        }
    }

    private void OnCoordinateGridIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs eventArgs)
    {
        if (!CoordinateGrid.IsVisible)
        {
            CoordinateGrid.HideCursor();
        }
    }

    private void MainWindow_OnPreviewKeyDown(object sender, KeyEventArgs eventArgs)
    {
        if (Finder.IsVisible) return;
        if (HandleShortcut(eventArgs))
        {
            eventArgs.Handled = true;
            return;
        }
        if (eventArgs.Key is Key.LeftShift or Key.RightShift)
        {
            UpdateShiftDragMode(true);
        }
        else if (eventArgs.Key == Key.Escape && _coordinateDragNode is not null)
        {
            EndCoordinateDrag(cancel: true);
            eventArgs.Handled = true;
        }
    }

    private void MainWindow_OnPreviewKeyUp(object sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.Key is not (Key.LeftShift or Key.RightShift))
        {
            return;
        }

        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            EndCoordinateDrag(cancel: false);
            UpdateShiftDragMode(false);
        }
    }

    private void MainWindow_OnDeactivated(object? sender, EventArgs eventArgs)
    {
        EndCoordinateDrag(cancel: true);
        UpdateShiftDragMode(false);
        CoordinateGrid.HideCursor();
    }

    private void MainWindow_OnClosed(object? sender, EventArgs eventArgs)
    {
        var viewModel = _subscribedViewModel ?? DataContext as MainViewModel;
        if (viewModel is not null)
        {
            var preferences = new EditorPreferences
            {
                Relays = MapViewport.ShowRelays, Names = MapViewport.ShowLabels,
                TargetingLines = MapViewport.ShowReticle, Animate = MapViewport.Animate,
                Grid = viewModel.IsCoordinateGridVisible, Surfaces = Surfaces.IsChecked == true,
                Designer = _designerPreferences
            };
            if (preferences != _initialPreferences) _preferenceStore.Save(preferences);
        }
        MapViewport.CancelTransition();
        SubscribeToViewModel(null);
        MapSquare.ForceCursor = false;
        MapSquare.ClearValue(CursorProperty);
        viewModel?.Dispose();
    }

    private void MainWindow_OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.NewValue is MainViewModel editor)
            editor.IsCoordinateGridVisible = _subscribedViewModel?.IsCoordinateGridVisible ?? _initialPreferences.Grid;
        SubscribeToViewModel(eventArgs.NewValue as MainViewModel);
        RefreshMap();
    }

    private void SubscribeToViewModel(MainViewModel? viewModel)
    {
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PlanetDesignerRequested -= ViewModel_OnPlanetDesignerRequested;
            _subscribedViewModel.Inspector.PropertyChanged -= Inspector_Changed;
            _subscribedViewModel.PropertyChanged -= Scene_Changed;
        }

        _subscribedViewModel = viewModel;
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PlanetDesignerRequested += ViewModel_OnPlanetDesignerRequested;
            _subscribedViewModel.Inspector.PropertyChanged += Inspector_Changed;
            _subscribedViewModel.PropertyChanged += Scene_Changed;
        }
    }

    private void SurfaceModeChanged(object sender, RoutedEventArgs args) => RefreshMap();

    private void Scene_Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainViewModel.CurrentViewModel) or nameof(MainViewModel.IsTableViewVisible))
            RefreshMap();
    }

    private void RefreshMap()
    {
        if (!IsLoaded) return;
        if (_subscribedViewModel is { IsGalaxyViewVisible: true, CurrentViewModel: MapViewModelBase scene } editor)
            MapViewport.ShowScene(editor, scene, Surfaces.IsChecked == true);
        else
            MapViewport.CancelTransition();
    }

    private void Inspector_Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PropertyInspectorViewModel.InspectedRow))
            InspectorPane.RefreshArtwork();
        if (args.PropertyName == nameof(PropertyInspectorViewModel.CurrentKey))
            InspectorPane.ResetScroll();
    }

    private void ViewModel_OnPlanetDesignerRequested(object? sender, PlanetDesignerRequestedEventArgs eventArgs)
    {
        if (_planetDesigner is { } existing)
        {
            existing.NavigateToPlanet(eventArgs.PlanetKey, eventArgs.ModuleTag);
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }
            existing.Activate();
            return;
        }

        if (_subscribedViewModel is null)
        {
            return;
        }

        try
        {
            var editor = _subscribedViewModel;
            var model = editor.CreatePlanetDesigner(eventArgs.PlanetKey, eventArgs.ModuleTag);
            _designerPreferences.Apply(model);
            var window = new PlanetDesignerWindow(model) { Owner = this };
            window.Preview.AnimationPaused = _designerPreferences.Paused;
            _planetDesigner = window;
            editor.MapNamesChanged += model.RefreshMapNames;
            window.Closed += (_, _) =>
            {
                editor.MapNamesChanged -= model.RefreshMapNames;
                _designerPreferences = DesignerPreferences.Capture(model, window.Preview.AnimationPaused);
                if (ReferenceEquals(_planetDesigner, window))
                {
                    _planetDesigner = null;
                }
            };
            window.PrepareForFirstShow();
            window.Show();
        }
        catch (InvalidOperationException exception)
        {
            MessageBox.Show(this, exception.Message, "Planet Designer", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void UpdateShiftDragMode(bool enabled)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.SetShiftDragMode(enabled);
        }
        MapSquare.ForceCursor = enabled;
        if (enabled)
        {
            MapSquare.Cursor = Cursors.SizeAll;
        }
        else
        {
            MapSquare.ClearValue(CursorProperty);
        }
        if (enabled && MapSquare.IsMouseOver)
        {
            CoordinateGrid.ShowCursor(Mouse.GetPosition(MapSquare));
        }
    }

    private void EndCoordinateDrag(bool cancel)
    {
        if (_coordinateDragNode is null && DataContext is not MainViewModel { HasActiveCoordinateDrag: true })
        {
            return;
        }

        // Release capture before the drop can open the module picker.
        _coordinateDragNode = null;
        _coordinateDragMoved = false;
        _coordinateDragOffset = default;
        if (MapSquare.IsMouseCaptured) MapSquare.ReleaseMouseCapture();
        if (DataContext is MainViewModel viewModel) viewModel.CompleteCoordinateDrag(cancel);
    }

    private static HierarchyNodeViewModel? FindHierarchyNode(DependencyObject? source)
    {
        for (var current = source; current is not null; current = GetParent(current))
        {
            if (current is FrameworkElement { DataContext: HierarchyNodeViewModel node })
            {
                return node;
            }
        }

        return null;
    }

    private static Point RowCoordinates(GalaxyMapRow row) => row switch
    {
        Cluster cluster => new Point(cluster.X, cluster.Y),
        GalaxySystem system => new Point(system.X, system.Y),
        Planet planet => new Point(planet.X, planet.Y),
        _ => default
    };

    private void ValidationSearch_Changed(object sender, TextChangedEventArgs args) => ApplyValidationFilter();

    private void ValidationFilter_Changed(object sender, RoutedEventArgs args) => ApplyValidationFilter();

    private void ApplyValidationFilter()
    {
        if (DiagnosticsList is null) return;
        var hideInfo = HideInfo.IsChecked == true;
        var terms = ValidationSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        DiagnosticsList.Items.Filter = item =>
        {
            if (item is not ValidationDiagnostic diagnostic || hideInfo && diagnostic.Severity == ValidationSeverity.Info)
                return false;
            var text = $"{diagnostic.Code} {diagnostic.Severity} {diagnostic.Location} {diagnostic.Message}";
            return terms.All(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));
        };
    }

    private void DiagnosticsHeader_OnDragDelta(object sender, DragDeltaEventArgs eventArgs)
    {
        DiagnosticsTransform.X += eventArgs.HorizontalChange;
        DiagnosticsTransform.Y += eventArgs.VerticalChange;
    }

    private void DiagnosticsResize_OnDragDelta(object sender, DragDeltaEventArgs eventArgs)
    {
        var oldWidth = DiagnosticsPanel.ActualWidth;
        var oldHeight = DiagnosticsPanel.ActualHeight;
        var newWidth = Math.Max(DiagnosticsPanel.MinWidth, oldWidth + eventArgs.HorizontalChange);
        var newHeight = Math.Max(DiagnosticsPanel.MinHeight, oldHeight + eventArgs.VerticalChange);
        DiagnosticsPanel.Width = newWidth;
        DiagnosticsPanel.Height = newHeight;
        // The panel is right/bottom anchored. Offset it by the applied growth so
        // its top-left corner stays still while the resize grip follows the mouse.
        DiagnosticsTransform.X += newWidth - oldWidth;
        DiagnosticsTransform.Y += newHeight - oldHeight;
    }

    private void HierarchyItem_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs eventArgs)
    {
        if (eventArgs.ChangedButton != MouseButton.Left ||
            sender is not TreeViewItem treeViewItem ||
            treeViewItem.DataContext is not HierarchyNodeViewModel node ||
            !ReferenceEquals(FindNearestTreeViewItem(eventArgs.OriginalSource as DependencyObject), treeViewItem) ||
            !node.IsSelected ||
            IsInsideExpanderToggle(eventArgs.OriginalSource as DependencyObject, treeViewItem) ||
            DataContext is not MainViewModel viewModel)
        {
            return;
        }

        // Clicking an already-selected row does not change IsSelected. Activate
        // it explicitly so a map-selected item still navigates from the sidebar.
        viewModel.ActivateHierarchyNode(node);
    }

    private void HierarchyItem_OnMouseDoubleClick(object sender, MouseButtonEventArgs eventArgs)
    {
        if (sender is TreeViewItem { DataContext: HierarchyNodeViewModel node } treeViewItem &&
            ReferenceEquals(FindNearestTreeViewItem(eventArgs.OriginalSource as DependencyObject), treeViewItem) &&
            !IsInsideExpanderToggle(eventArgs.OriginalSource as DependencyObject, treeViewItem) &&
            node.OpenPlanetDesignerCommand.CanExecute(null))
        {
            node.OpenPlanetDesignerCommand.Execute(null);
            eventArgs.Handled = true;
        }
    }

    private static TreeViewItem? FindNearestTreeViewItem(DependencyObject? source)
    {
        for (var current = source; current is not null; current = GetParent(current))
        {
            if (current is TreeViewItem item)
            {
                return item;
            }
        }

        return null;
    }

    private static bool IsInsideExpanderToggle(DependencyObject? source, DependencyObject boundary)
    {
        for (var current = source; current is not null && !ReferenceEquals(current, boundary); current = GetParent(current))
        {
            if (current is ToggleButton)
            {
                return true;
            }
        }

        return false;
    }

    private static DependencyObject? GetParent(DependencyObject child)
    {
        if (child is ContentElement contentElement)
        {
            return ContentOperations.GetParent(contentElement) ??
                   (contentElement as FrameworkContentElement)?.Parent;
        }

        return child is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(child)
            : LogicalTreeHelper.GetParent(child);
    }
}
