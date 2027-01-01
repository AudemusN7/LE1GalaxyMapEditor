using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;

namespace LE1GalaxyMapEditor.Workflows.Editing;

public static class GalaxyMapRowAuthoring
{
    private static readonly string[] PlotPlanetAvailabilityColumns = [
        .. AvailabilityPreset.Columns(AvailabilityScope.Visible), .. AvailabilityPreset.Columns(AvailabilityScope.Usable)
    ];

    public static void PrepareNewRow(GalaxyMapLayer layer, GalaxyMapRow row, bool captureValues = false)
    {
        var schema = layer.GetSchema(row.Table);
        if (schema is null)
        {
            schema = CsvGalaxyMapLoader.GetCanonicalSchema(row.Table);
            layer.SetSchema(schema);
        }
        var known = GalaxyMapTableReader.KnownColumns(row.Table);
        foreach (var header in schema.Headers.Skip(1).Where(header => !known.Contains(header)))
        {
            if (!row.ExtraFields.ContainsKey(header))
            {
                row.AddExtraField(header, GalaxyMapDefaults.ExtraValue(row.Table, header));
            }
        }

        row.Origin = new GalaxyMapRowOrigin(layer.Module, OverridesLowerLayer: false);
        // Clones get a new identity, but still need the source's typed cells.
        // Match by column name because another module may have a different order.
        var source = row.CsvSnapshot;
        var cells = new GalaxyMapSourceCell[schema.Headers.Count];
        cells[0] = GalaxyMapSourceCell.Int(row.RowId);
        for (int index = 1; index < cells.Length; index++)
        {
            var header = schema.Headers[index];
            cells[index] = source?.GetOriginalCell(header) ??
                GalaxyMapSourceCell.Csv(captureValues ? GalaxyMapRowValueAccessor.GetCsvToken(row, header) : string.Empty);
        }
        var snapshot = CsvRowSnapshot.FromTypedRow($"GalaxyMap_{row.Table}_part.csv", 0, schema, cells);
        for (var index = 0; index < schema.Headers.Count; index++)
        {
            snapshot.MarkDirty(index == 0 ? CsvRowSnapshot.RowIdColumnName : schema.Headers[index]);
        }

        row.CsvSnapshot = snapshot;
    }

    public static CsvRowSnapshot EnsureSnapshot(GalaxyMapRow row)
        => row.CsvSnapshot ?? throw new InvalidOperationException(
            $"{row.Table} row {row.RowId} has no source snapshot and cannot be written safely.");

    public static void MarkDirty(GalaxyMapRow row, params string[] columns)
    {
        var snapshot = EnsureSnapshot(row);
        foreach (var column in columns)
        {
            snapshot.MarkDirty(column);
        }
    }

    public static PlotPlanetEntry CreatePlotPlanetRow(GalaxyMapLayer layer, Planet planet)
    {
        var plot = new PlotPlanetEntry
        {
            RowId = planet.RowId,
            Code = planet.ActiveWorld,
            Name = planet.Name,
            NameText = planet.NameText
        };
        PrepareNewRow(layer, plot);
        foreach (var column in PlotPlanetAvailabilityColumns)
        {
            if (planet.ExtraFields.TryGetValue(column, out var value))
            {
                plot.SetExtraField(column, value);
            }
        }

        return plot;
    }
}
