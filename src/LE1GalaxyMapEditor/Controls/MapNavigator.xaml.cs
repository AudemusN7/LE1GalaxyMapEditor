using System.Windows;
using System.Windows.Controls;

namespace LE1GalaxyMapEditor.Controls;

public partial class MapNavigator : UserControl
{
    public static readonly DependencyProperty ViewportProperty = DependencyProperty.Register(
        nameof(Viewport), typeof(SquareViewport), typeof(MapNavigator));

    public SquareViewport? Viewport
    {
        get => (SquareViewport?)GetValue(ViewportProperty);
        set => SetValue(ViewportProperty, value);
    }

    public MapNavigator() => InitializeComponent();

    private void ZoomOut(object sender, RoutedEventArgs e) => Viewport?.StepZoom(-1);
    private void ZoomIn(object sender, RoutedEventArgs e) => Viewport?.StepZoom(1);
    private void FitMap(object sender, RoutedEventArgs e) => Viewport?.Fit();
}
