namespace LE1GalaxyMapEditor.Models;

/// <summary>
/// Creates a detached data copy of a physical or effective row. Derived
/// relationship properties are deliberately omitted and rebuilt after composition.
/// </summary>
public static class GalaxyMapRowCloner
{
    public static T Clone<T>(T source) where T : GalaxyMapRow
        => (T)Clone((GalaxyMapRow)source);

    public static GalaxyMapRow Clone(GalaxyMapRow source)
    {
        ArgumentNullException.ThrowIfNull(source);
        GalaxyMapRow clone = source switch
        {
            Cluster row => new Cluster
            {
                SphereSize = row.SphereSize,
                Background = row.Background
            },
            GalaxySystem row => new GalaxySystem
            {
                ClusterRowId = row.ClusterRowId,
                Scale = row.Scale,
                ShowNebula = row.ShowNebula
            },
            Planet row => new Planet
            {
                SystemRowId = row.SystemRowId,
                ActiveWorld = row.ActiveWorld,
                Description = row.Description,
                ButtonLabel = row.ButtonLabel,
                MapRowId = row.MapRowId,
                Scale = row.Scale,
                RingColor = row.RingColor,
                OrbitRing = row.OrbitRing,
                SystemLevelType = row.SystemLevelType,
                PlanetLevelType = row.PlanetLevelType,
                Event = row.Event,
                ImageIndex = row.ImageIndex
            },
            PlotPlanetEntry row => new PlotPlanetEntry
            {
                Code = row.Code,
                Name = row.Name,
                NameText = row.NameText
            },
            MapEntry row => new MapEntry
            {
                MapName = row.MapName,
                StartPoint = row.StartPoint
            },
            RelayConnection row => new RelayConnection
            {
                StartClusterEncoded = row.StartClusterEncoded,
                EndClusterEncoded = row.EndClusterEncoded
            },
            _ => throw new ArgumentException(
                $"Unsupported galaxy-map row type {source.GetType().Name}.", nameof(source))
        };

        clone.RowId = source.RowId;
        if (source is GalaxyMapMarker marker && clone is GalaxyMapMarker copy)
        {
            copy.Label = marker.Label;
            copy.Name = marker.Name;
            copy.NameText = marker.NameText;
            copy.X = marker.X;
            copy.Y = marker.Y;
        }
        clone.ShareExtraColumnsFrom(source);
        clone.Origin = source.Origin;
        clone.CsvSnapshot = source.CsvSnapshot?.Clone();
        return clone;
    }

    /// <summary>
    /// Copies the effective lower-layer row for insertion into the active layer.
    /// Keep the clone's independent dirty columns. A lower layer may have
    /// staged values that still differ from its original on-disk cells.
    /// </summary>
    public static T CloneForOverride<T>(T source, GalaxyMapModule targetModule) where T : GalaxyMapRow
    {
        ArgumentNullException.ThrowIfNull(targetModule);
        var clone = Clone(source);
        clone.Origin = new GalaxyMapRowOrigin(targetModule, OverridesLowerLayer: true);
        return clone;
    }
}
