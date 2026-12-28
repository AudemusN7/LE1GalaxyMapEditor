using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.ViewModels;
using static LE1GalaxyMapEditor.Controls.MapDrawing;

namespace LE1GalaxyMapEditor.Controls;

/// <summary>LE1's two sight lines, below the markers. Moving the sight never changes the data.</summary>
public sealed class MapReticle : FrameworkElement
{
    private static readonly Pen Haze = CreatePen(Color.FromArgb(31, 243, 60, 33), 7);
    private static readonly Pen Halo = CreatePen(Color.FromArgb(79, 237, 62, 34), 3.5);
    private static readonly Pen Beam = CreatePen(Color.FromArgb(205, 255, 88, 56), 1.25);
    private static readonly Pen Centre = CreatePen(Color.FromArgb(222, 255, 163, 98), 1.1);

    public static readonly DependencyProperty SelectionProperty = DependencyProperty.Register(
        nameof(Selection), typeof(HierarchyNodeViewModel), typeof(MapReticle),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RefreshTokenProperty = DependencyProperty.Register(
        nameof(RefreshToken), typeof(int), typeof(MapReticle),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public HierarchyNodeViewModel? Selection
    {
        get => (HierarchyNodeViewModel?)GetValue(SelectionProperty);
        set => SetValue(SelectionProperty, value);
    }

    public int RefreshToken
    {
        get => (int)GetValue(RefreshTokenProperty);
        set => SetValue(RefreshTokenProperty, value);
    }

    public MapReticle() => IsHitTestVisible = false;

    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        if (oldParent is UIElement previous)
        {
            previous.PreviewMouseMove -= Move;
            previous.MouseEnter -= Move;
            previous.MouseLeave -= Move;
        }
        base.OnVisualParentChanged(oldParent);
        if (VisualTreeHelper.GetParent(this) is UIElement current)
        {
            current.PreviewMouseMove += Move;
            current.MouseEnter += Move;
            current.MouseLeave += Move;
        }
    }

    private void Move(object sender, MouseEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        bool over = Parent is UIElement { IsMouseOver: true };
        // A displaced text label still targets its actual row, including during a coordinate drag.
        var target = over && Mouse.Captured is null
            ? (Mouse.DirectlyOver as FrameworkElement)?.DataContext as HierarchyNodeViewModel
            : Selection;
        var marker = Position(DataContext, target?.Item, RenderSize);
        if (!over && marker is null) return;
        var point = marker ?? Mouse.GetPosition(this);
        if (!new Rect(RenderSize).Contains(point)) return;
        double gap = marker is null ? 12 : target?.Item is Planet ? 20 : 16;
        if (point.X > gap) Ray(new(0, point.Y), new(point.X - gap, point.Y));
        if (point.X + gap < ActualWidth) Ray(new(ActualWidth, point.Y), new(point.X + gap, point.Y));
        if (point.Y > gap) Ray(new(point.X, 0), new(point.X, point.Y - gap));
        if (point.Y + gap < ActualHeight) Ray(new(point.X, ActualHeight), new(point.X, point.Y + gap));

        if (marker is null || target?.IsSelected != true)
        {
            dc.DrawEllipse(null, Halo, point, gap, gap);
            dc.DrawEllipse(null, Beam, point, gap, gap);
            dc.DrawEllipse(null, Centre, point, gap - 3, gap - 3);
        }

        void Ray(Point start, Point end)
        {
            dc.DrawLine(Haze, start, end);
            dc.DrawLine(Halo, start, end);
            dc.DrawLine(Beam, start, end);
        }
    }

    internal static Point? Position(object? scene, GalaxyMapRow? row, Size size) => (scene, row) switch
    {
        (GalaxyViewModel, Cluster c) => new Point(c.X * size.Width, c.Y * size.Height),
        (ClusterViewModel v, GalaxySystem s) when s.ClusterRowId == v.Cluster.RowId =>
            new Point(s.X * size.Width, s.Y * size.Height),
        (SystemViewModel v, Planet p) when p.SystemRowId == v.System.RowId =>
            new Point(p.X * size.Width, p.Y * size.Height),
        _ => null
    };
}
