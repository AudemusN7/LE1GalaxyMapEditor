using System.Windows;
using System.Windows.Controls;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Controls;

public sealed class NormalizedCanvas : Panel
{
    public static readonly DependencyProperty XProperty = DependencyProperty.RegisterAttached(
        "X", typeof(double), typeof(NormalizedCanvas),
        new FrameworkPropertyMetadata(0.5d, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static readonly DependencyProperty YProperty = DependencyProperty.RegisterAttached(
        "Y", typeof(double), typeof(NormalizedCanvas),
        new FrameworkPropertyMetadata(0.5d, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static void SetX(DependencyObject element, double value) => element.SetValue(XProperty, value);
    public static double GetX(DependencyObject element) => (double)element.GetValue(XProperty);
    public static void SetY(DependencyObject element, double value) => element.SetValue(YProperty, value);
    public static double GetY(DependencyObject element) => (double)element.GetValue(YProperty);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == SquareViewport.VisibleAreaProperty) InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }

        return new Size(
            double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var anchors = new MapLabelLayout.Anchor[InternalChildren.Count];
        for (var i = 0; i < anchors.Length; i++)
        {
            var marker = (MapMarker)InternalChildren[i];
            var centre = new Point(GetX(marker) * finalSize.Width, GetY(marker) * finalSize.Height);
            anchors[i] = new MapLabelLayout.Anchor(centre, marker.Radius(finalSize.Width),
                marker.DesiredSize);
        }
        var visible = (Rect)GetValue(SquareViewport.VisibleAreaProperty);
        if (visible.IsEmpty) visible = new Rect(finalSize);
        var labels = MapLabelLayout.Arrange(finalSize, anchors, DataContext as MapViewModelBase, visible);
        for (var i = 0; i < anchors.Length; i++)
        {
            ((MapMarker)InternalChildren[i]).Place(anchors[i], labels[i], visible);
        }
        return finalSize;
    }
}
