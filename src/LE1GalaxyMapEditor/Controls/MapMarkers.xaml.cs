using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Controls;

public partial class MapMarkers : ItemsControl
{
    public static readonly DependencyProperty MarkerMenuProperty = DependencyProperty.Register(
        nameof(MarkerMenu), typeof(ContextMenu), typeof(MapMarkers));

    public ContextMenu? MarkerMenu
    {
        get => (ContextMenu?)GetValue(MarkerMenuProperty);
        set => SetValue(MarkerMenuProperty, value);
    }

    public MapMarkers() => InitializeComponent();

    protected override DependencyObject GetContainerForItemOverride() => new MapMarker();

    private void OpenMarker(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            sender is not MapMarker { DataContext: HierarchyNodeViewModel node }) return;

        switch (DataContext)
        {
            case GalaxyViewModel { IsAddingRelay: true }:
                break;
            case GalaxyViewModel galaxy when galaxy.EnterClusterCommand.CanExecute(node):
                galaxy.EnterClusterCommand.Execute(node);
                break;
            case ClusterViewModel cluster when cluster.EnterSystemCommand.CanExecute(node):
                cluster.EnterSystemCommand.Execute(node);
                break;
            case SystemViewModel when node.OpenPlanetDesignerCommand.CanExecute(null):
                node.OpenPlanetDesignerCommand.Execute(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
