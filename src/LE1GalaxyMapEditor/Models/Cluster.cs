using System.Collections.ObjectModel;

namespace LE1GalaxyMapEditor.Models;

public sealed class Cluster : GalaxyMapMarker
{
    private double _sphereSize;
    private string _background = string.Empty;

    public override GalaxyMapTable Table => GalaxyMapTable.Cluster;

    public double SphereSize { get => _sphereSize; set => SetProperty(ref _sphereSize, value); }
    public string Background { get => _background; set => SetProperty(ref _background, value); }

    public ObservableCollection<GalaxySystem> Systems { get; } = [];
}
