using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LE1GalaxyMapEditor.Presentation;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Controls;

/// <summary>
/// Only the displayed extent of the map changes. The child, coordinate grid, hit tests and Shift-drag
/// all use the same local square, so zoom never enters the document's normalised coordinates.
/// </summary>
public sealed class SquareViewport : Decorator
{
    private const double MaxZoom = 6;
    private const double WheelStep = 1.2;

    private static readonly DependencyPropertyKey ZoomPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(Zoom), typeof(double), typeof(SquareViewport), new FrameworkPropertyMetadata(1d));

    public static readonly DependencyProperty ZoomProperty = ZoomPropertyKey.DependencyProperty;
    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(
        nameof(Scene), typeof(MapViewModelBase), typeof(SquareViewport), new PropertyMetadata(null, SceneChanged));
    public static readonly DependencyProperty ShowLabelsProperty = DependencyProperty.RegisterAttached(
        nameof(ShowLabels), typeof(bool), typeof(SquareViewport),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty ShowReticleProperty = DependencyProperty.Register(
        nameof(ShowReticle), typeof(bool), typeof(SquareViewport), new PropertyMetadata(true));
    public static readonly DependencyProperty ShowRelaysProperty = DependencyProperty.Register(
        nameof(ShowRelays), typeof(bool), typeof(SquareViewport), new PropertyMetadata(true));

    public bool ShowReticle
    {
        get => (bool)GetValue(ShowReticleProperty);
        set => SetValue(ShowReticleProperty, value);
    }

    public bool ShowRelays
    {
        get => (bool)GetValue(ShowRelaysProperty);
        set => SetValue(ShowRelaysProperty, value);
    }

    public static readonly DependencyProperty AnimateProperty = DependencyProperty.RegisterAttached(
        nameof(Animate), typeof(bool), typeof(SquareViewport),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

    public bool Animate
    {
        get => (bool)GetValue(AnimateProperty);
        set => SetValue(AnimateProperty, value);
    }

    // Relative to the child, so overlays can stay inside the visible portion when zoomed in.
    internal static readonly DependencyProperty VisibleAreaProperty = DependencyProperty.RegisterAttached(
        "VisibleArea", typeof(Rect), typeof(SquareViewport),
        new FrameworkPropertyMetadata(Rect.Empty, FrameworkPropertyMetadataOptions.Inherits));

    private Point _centre = new(0.5, 0.5);
    private Point _panStart;
    private Point _panCentre;
    private MouseButton? _panButton;

    private readonly SystemSurfacePreview _surfaces = new();
    private CancellationTokenSource? _transition;
    private MapViewModelBase? _requested;
    private bool _showSurfaces;

    public SquareViewport()
    {
        ClipToBounds = true;
        Animate = SystemParameters.ClientAreaAnimation;
        Unloaded += (_, _) => CancelTransition();
    }

    protected override void OnRender(DrawingContext dc) =>
        dc.DrawRectangle(Gutter, null, new Rect(RenderSize));

    private static readonly Brush Gutter = MakeGutter();

    private static Brush MakeGutter()
    {
        var brush = new SolidColorBrush(Color.FromRgb(9, 17, 29));
        brush.Freeze();
        return brush;
    }

    public double Zoom => (double)GetValue(ZoomProperty);

    public bool ShowLabels
    {
        get => (bool)GetValue(ShowLabelsProperty);
        set => SetValue(ShowLabelsProperty, value);
    }

    public MapBackdrop Backdrop { get; } = new();

    internal void CancelTransition()
    {
        _transition?.Cancel();
        _transition = null;
        if (_requested is ClusterViewModel cluster) cluster.PropertyChanged -= ClusterTextureChanged;
        _requested = null;
        IsEnabled = true;
    }

    private void ClusterTextureChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ClusterViewModel.BackgroundTexture) &&
            sender is ClusterViewModel cluster && DataContext is MainViewModel editor)
        {
            CancelTransition();
            ShowScene(editor, cluster, _showSurfaces);
        }
    }

    internal async void ShowScene(MainViewModel editor, MapViewModelBase view, bool showSurfaces)
    {
        if (ReferenceEquals(_requested, view) && _showSurfaces == showSurfaces) return;
        CancelTransition();
        _requested = view;
        _showSurfaces = showSurfaces;
        if (view is ClusterViewModel cluster) cluster.PropertyChanged += ClusterTextureChanged;
        using var request = new CancellationTokenSource();
        _transition = request;
        var token = request.Token;
        var system = view as SystemViewModel;
        Task<MapBackdrop.Prepared?>? sky = null;
        try
        {
            // The old map stays visible but cannot edit a stale selection. Let a burst
            // of navigation settle before starting either renderer.
            bool sameMap = IsSameMap(Scene, view);
            IsEnabled = sameMap;
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            token.ThrowIfCancellationRequested();
            sky = Backdrop.PrepareAsync(MapBackdrop.Scene.From(view), token);
            var surfaces = _surfaces.PrepareAsync(editor, showSurfaces ? system : null, token);
            await Task.WhenAll(sky, surfaces);
            token.ThrowIfCancellationRequested();

            // No dispatcher turn between publishing the new layers and fitting the camera.
            Backdrop.PresentScene(sky.Result, Math.Min(ActualWidth, ActualHeight) * (sameMap ? Zoom : 1));
            sky = null;
            SystemSurfacePreview.Present(Scene as SystemViewModel, system, surfaces.Result);
            Scene = view;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (sky is { IsCompletedSuccessfully: true }) sky.Result?.Renderer?.Dispose();
            if (ReferenceEquals(_transition, request))
            {
                _transition = null;
                IsEnabled = true;
            }
        }
    }

    public MapViewModelBase? Scene
    {
        get => (MapViewModelBase?)GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    private static bool IsSameMap(MapViewModelBase? previous, MapViewModelBase? next) => (previous, next) switch
    {
        (GalaxyViewModel oldView, GalaxyViewModel newView) => oldView.IsAddingRelay || !newView.IsAddingRelay,
        (ClusterViewModel oldView, ClusterViewModel newView) => oldView.Cluster.RowId == newView.Cluster.RowId,
        (SystemViewModel oldView, SystemViewModel newView) => oldView.System.RowId == newView.System.RowId,
        _ => false
    };

    private static void SceneChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        // Composing an edit can replace the view model for the same map. Keep its camera.
        if (!IsSameMap((MapViewModelBase?)e.OldValue, (MapViewModelBase?)e.NewValue)) ((SquareViewport)sender).Fit();
    }

    public void Fit()
    {
        EndPan();
        SetValue(ZoomPropertyKey, 1d);
        _centre = new Point(0.5, 0.5);
        InvalidateMeasure();
    }

    public void StepZoom(int steps) =>
        ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), Math.Pow(WheelStep, steps));

    internal void ZoomAt(Point pointer, double factor)
    {
        var side = Math.Min(ActualWidth, ActualHeight);
        var zoom = Math.Clamp(Zoom * factor, 1, MaxZoom);
        // Reciprocal wheel steps can leave a tiny remainder at the fitted scale.
        if (zoom - 1 < 0.00001) zoom = 1;
        if (side <= 0 || Math.Abs(zoom - Zoom) < 0.00001) return;

        var fromCentre = pointer - new Point(ActualWidth / 2, ActualHeight / 2);
        _centre += fromCentre * ((1 / Zoom - 1 / zoom) / side);
        SetValue(ZoomPropertyKey, zoom);
        InvalidateMeasure();
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (Scene is null || Mouse.Captured is not null) return;
        ZoomAt(e.GetPosition(this), Math.Pow(WheelStep, e.Delta / 120d));
        e.Handled = true;
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (Scene is null || Mouse.Captured is not null) return;

        // Leave ordinary button presses, Shift-drag editing and context menus to the map.
        if (e.ChangedButton == MouseButton.Left)
        {
            if (Keyboard.Modifiers != ModifierKeys.None || IsButton(e.OriginalSource as DependencyObject)) return;
            if (e.ClickCount == 2)
            {
                Fit();
                e.Handled = true;
                return;
            }
        }
        else if (e.ChangedButton != MouseButton.Middle)
        {
            return;
        }

        if (Zoom <= 1 || !CaptureMouse()) return;
        _panButton = e.ChangedButton;
        _panStart = e.GetPosition(this);
        _panCentre = _centre;
        Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private bool IsButton(DependencyObject? source)
    {
        for (var item = source; item is Visual && item != this; item = VisualTreeHelper.GetParent(item))
        {
            if (item is ButtonBase) return true;
        }
        return false;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_panButton is null || Child is null || Child.RenderSize.Width <= 0) return;
        _centre = _panCentre - (e.GetPosition(this) - _panStart) / Child.RenderSize.Width;
        InvalidateArrange();
        e.Handled = true;
    }

    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseUp(e);
        if (e.ChangedButton != _panButton) return;
        EndPan();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!IsMouseCaptured) EndPan();
    }

    private void EndPan()
    {
        if (_panButton is null) return;
        _panButton = null;
        ClearValue(CursorProperty);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null) return default;
        var side = Math.Min(constraint.Width, constraint.Height);
        if (double.IsInfinity(side))
        {
            Child.Measure(constraint);
            side = Math.Max(Child.DesiredSize.Width, Child.DesiredSize.Height);
        }
        else
        {
            Child.Measure(new Size(side * Zoom, side * Zoom));
        }

        return new Size(
            double.IsInfinity(constraint.Width) ? side : constraint.Width,
            double.IsInfinity(constraint.Height) ? side : constraint.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (Child is null) return size;
        var side = Math.Min(size.Width, size.Height) * Zoom;
        if (side <= 0)
        {
            Child.Arrange(new Rect());
            return size;
        }

        // Cover at least the original fitted square. Forcing the map to fill the wider axis too
        // would cause the anchor to drift towards the pointer on the first few wheel steps.
        var limit = 0.5 / Zoom;
        _centre = new Point(Math.Clamp(_centre.X, limit, 1 - limit), Math.Clamp(_centre.Y, limit, 1 - limit));
        var origin = new Point(size.Width / 2 - _centre.X * side, size.Height / 2 - _centre.Y * side);
        var visible = new Rect(-origin.X, -origin.Y, size.Width, size.Height);
        visible.Intersect(new Rect(0, 0, side, side));
        Child.SetValue(VisibleAreaProperty, visible);
        Child.Arrange(new Rect(origin, new Size(side, side)));
        return size;
    }
}
