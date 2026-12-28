using System.Collections.ObjectModel;

namespace LE1GalaxyMapEditor.Models;

public sealed class GalaxySystem : GalaxyMapMarker
{
    private int _clusterRowId;
    private Cluster? _cluster;
    private double _scale;
    private int _showNebula;

    public override GalaxyMapTable Table => GalaxyMapTable.System;

    public int ClusterRowId { get => _clusterRowId; set => SetProperty(ref _clusterRowId, value); }
    public Cluster? Cluster { get => _cluster; internal set => SetProperty(ref _cluster, value); }

    public double Scale { get => _scale; set => SetProperty(ref _scale, value); }
    public int ShowNebula { get => _showNebula; set => SetProperty(ref _showNebula, value); }

    public ObservableCollection<Planet> Planets { get; } = [];
}
