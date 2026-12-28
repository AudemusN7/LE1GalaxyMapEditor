using LE1GalaxyMapEditor.Models;

namespace LE1GalaxyMapEditor.Services;

/// <summary>Explicit PCC types for supported galaxy-map columns.</summary>
public static class GalaxyMapPccSchema
{
    private static readonly IReadOnlyDictionary<GalaxyMapTable, IReadOnlyDictionary<string, GalaxyMapCellType>> Types
        = BuildTypes();

    public static IReadOnlyDictionary<string, GalaxyMapCellType> DefaultCellTypes(
        GalaxyMapTable table,
        IEnumerable<string> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var supported = Types[table];
        return headers.ToDictionary(
            header => string.IsNullOrWhiteSpace(header) ? CsvRowSnapshot.RowIdColumnName : header,
            header => string.IsNullOrWhiteSpace(header)
                ? GalaxyMapCellType.Int
                : supported.GetValueOrDefault(header, FallbackType(table)),
            StringComparer.OrdinalIgnoreCase);
    }

    internal static bool IsPackedColour(GalaxyMapTable table, string column) =>
        (table, column.ToUpperInvariant()) switch
        {
            (GalaxyMapTable.Cluster or GalaxyMapTable.System, "COLOUR" or "COLOUR2") => true,
            (GalaxyMapTable.System, "FLARETINT") => true,
            (GalaxyMapTable.Planet, "RINGCOLOR" or "SUNCOLOR0" or "SUNCOLOR1" or "SUNCOLOR2") => true,
            _ => false
        };

    public static GalaxyMapCellType DefaultCellType(GalaxyMapTable table, string columnName)
        => string.Equals(columnName, CsvRowSnapshot.RowIdColumnName, StringComparison.OrdinalIgnoreCase)
            ? GalaxyMapCellType.Int
            : Types[table].GetValueOrDefault(columnName, FallbackType(table));

    private static IReadOnlyDictionary<GalaxyMapTable, IReadOnlyDictionary<string, GalaxyMapCellType>> BuildTypes()
    {
        var tables = new Dictionary<GalaxyMapTable, IReadOnlyDictionary<string, GalaxyMapCellType>>
        {
            [GalaxyMapTable.Cluster] = Map(
                ["Label", "NameText", "Background"],
                ["X", "Y"],
                ["Name"]),
            [GalaxyMapTable.System] = Map(
                ["Label", "NameText"],
                ["X", "Y"],
                ["Cluster", "Name", "ShowNebula"]),
            [GalaxyMapTable.Planet] = PlanetTypes(),
            [GalaxyMapTable.PlotPlanet] = Map(
                ["NameText"],
                [],
                ["Code", "Name"]),
            [GalaxyMapTable.Map] = Map(
                ["Map", "StartPoint"],
                [],
                []),
            [GalaxyMapTable.Relay] = Map(
                [],
                [],
                ["StartCluster", "EndCluster"])
        };
        return tables;
    }

    private static IReadOnlyDictionary<string, GalaxyMapCellType> PlanetTypes()
    {
        var result = new Dictionary<string, GalaxyMapCellType>(StringComparer.OrdinalIgnoreCase);
        Add(result, GalaxyMapCellType.Name, ["Label", "NameText", "Event", "EventMessage"]);
        Add(result, GalaxyMapCellType.Float, ["X", "Y", "Scale"]);
        Add(result, GalaxyMapCellType.Int, [
            "System", "Name", "ActiveWorld", "Description", "ButtonLabel", "Map", "RingColor",
            "OrbitRing", "SystemLevelType", "PlanetLevelType", "ImageIndex"]);

        foreach (var property in PlanetAppearanceSchema.Properties)
        {
            var type = property.Editor switch
            {
                PlanetAppearanceEditorKind.Shader or PlanetAppearanceEditorKind.Texture => GalaxyMapCellType.Name,
                PlanetAppearanceEditorKind.PackedColor => GalaxyMapCellType.Int,
                _ => GalaxyMapCellType.Float
            };
            Add(result, type, property.Columns);
        }

        return result;
    }

    private static IReadOnlyDictionary<string, GalaxyMapCellType> Map(
        IEnumerable<string> names,
        IEnumerable<string> floats,
        IEnumerable<string> ints)
    {
        var result = new Dictionary<string, GalaxyMapCellType>(StringComparer.OrdinalIgnoreCase);
        Add(result, GalaxyMapCellType.Name, names);
        Add(result, GalaxyMapCellType.Float, floats);
        Add(result, GalaxyMapCellType.Int, ints);
        return result;
    }

    private static void Add(
        IDictionary<string, GalaxyMapCellType> result,
        GalaxyMapCellType type,
        IEnumerable<string> columns)
    {
        foreach (var column in columns)
        {
            result[column] = type;
        }
    }

    private static GalaxyMapCellType FallbackType(GalaxyMapTable table)
        => table == GalaxyMapTable.Map ? GalaxyMapCellType.Name : GalaxyMapCellType.Int;
}
