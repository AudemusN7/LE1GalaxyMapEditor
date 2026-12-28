using System.Globalization;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;

namespace LE1GalaxyMapEditor.Workflows.Queries;

public sealed record TableColumn(string Name, int Ordinal, bool IsCanonical);

public sealed record CellInstanceValue(
    object? RawValue,
    string DisplayValue,
    string ModuleTag,
    ModuleColor ModuleColor);

public sealed record MergedTableCell(
    string DisplayValue,
    object? RawValue,
    string EffectiveModuleTag,
    ModuleColor EffectiveModuleColor,
    GalaxyMapModule EffectiveModule,
    bool IsStaged,
    bool DiffersFromLowerInstance,
    IReadOnlyList<CellInstanceValue> OverrideChain);

public sealed record MergedTableRow(
    GalaxyMapRowKey Key,
    IReadOnlyDictionary<string, MergedTableCell> Cells);

public sealed record MergedTableSnapshot(
    GalaxyMapTable Table,
    IReadOnlyList<TableColumn> Columns,
    IReadOnlyList<MergedTableRow> Rows,
    long SessionRevision);

/// <summary>
/// Builds immutable table-viewer read models from the live editor session. It
/// never reparses CSV files, so staged values and effective provenance exactly
/// match the map, hierarchy, and inspector.
/// </summary>
public sealed class TableProjectionService(EditorSession session)
{
    public MergedTableSnapshot Project(GalaxyMapTable table)
    {
        var source = Read(table);
        return new MergedTableSnapshot(table, source.Columns,
            source.Rows.Select(row => row.Snapshot(source.Columns)).ToArray(), source.Revision);
    }

    // The grid consumes rows in column order. Only callers requesting a full
    // snapshot need a dictionary and the entire override stack for every cell.
    internal TableSource Read(GalaxyMapTable table)
    {
        var workspace = session.Workspace;
        var document = session.Document;
        var columns = workspace is null && document is not null
            ? Columns(document, table)
            : CanonicalColumns(table);
        if (document is null) return new(columns, [], session.Revision);

        var dirty = session.Changes.DirtyTables;
        var rows = EffectiveRows(document, table).OrderBy(row => row.RowId).Select(row =>
        {
            var chain = workspace?.GetOverrideChain(row.Key) ?? [row];
            var winner = chain.LastOrDefault()?.Origin?.Module ?? row.Origin?.Module ?? GalaxyMapModule.BaseGame;
            var staged = workspace is not null && dirty.TryGetValue(winner.Tag, out var tables) && tables.Contains(table);
            return new RowSource(row, chain, winner, staged);
        }).ToArray();
        return new(columns, rows, session.Revision);
    }

    internal sealed record TableSource(
        IReadOnlyList<TableColumn> Columns, IReadOnlyList<RowSource> Rows, long Revision);

    internal readonly record struct RowSource(
        GalaxyMapRow Row, IReadOnlyList<GalaxyMapRow> Chain, GalaxyMapModule Winner, bool Staged)
    {
        internal CellValue Read(string column)
        {
            var raw = GalaxyMapRowValueAccessor.GetValue(Row, column);
            var lower = Chain.Count > 1 ? GalaxyMapRowValueAccessor.GetValue(Chain[^2], column) : null;
            return new(raw, Display(raw), Staged && Row.CsvSnapshot?.IsDirty(column) == true,
                Chain.Count > 1 && !Equals(raw, lower), Chain.Count > 1 ? Display(lower) : null);
        }

        internal MergedTableRow Snapshot(IReadOnlyList<TableColumn> columns)
        {
            var cells = new Dictionary<string, MergedTableCell>(columns.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var column in columns)
            {
                var cell = Read(column.Name);
                var instances = new CellInstanceValue[Chain.Count];
                for (var i = 0; i < Chain.Count; i++)
                {
                    var row = Chain[i];
                    var module = row.Origin?.Module ?? GalaxyMapModule.BaseGame;
                    var value = GalaxyMapRowValueAccessor.GetValue(row, column.Name);
                    instances[i] = new(value, Display(value), module.Tag, module.Color);
                }
                cells.Add(column.Name, new(cell.Text, cell.Raw, Winner.Tag, Winner.Color, Winner,
                    cell.Staged, cell.Differs, instances));
            }
            return new(Row.Key, cells);
        }
    }

    internal readonly record struct CellValue(object? Raw, string Text, bool Staged, bool Differs, string? Lower);

    private static IReadOnlyList<TableColumn> Columns(GalaxyMapDocument document, GalaxyMapTable table)
    {
        var canonical = CanonicalColumns(table);
        var names = canonical.Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = canonical.ToList();
        foreach (var row in EffectiveRows(document, table))
        {
            var headers = row.CsvSnapshot?.Headers ?? [];
            foreach (var header in headers.Concat(row.ExtraFieldOrder))
            {
                var name = string.IsNullOrWhiteSpace(header) ? CsvRowSnapshot.RowIdColumnName : header;
                if (names.Add(name))
                {
                    result.Add(new TableColumn(name, result.Count, IsCanonical: false));
                }
            }
        }

        return result;
    }

    private static IReadOnlyList<TableColumn> CanonicalColumns(GalaxyMapTable table)
        => CsvGalaxyMapLoader.GetCanonicalSchema(table).Headers
            .Select((header, index) => new TableColumn(
                index == 0 && string.IsNullOrWhiteSpace(header) ? CsvRowSnapshot.RowIdColumnName : header,
                index,
                IsCanonical: true))
            .ToArray();

    private static IEnumerable<GalaxyMapRow> EffectiveRows(GalaxyMapDocument document, GalaxyMapTable table)
        => table switch
        {
            GalaxyMapTable.Cluster => document.Clusters,
            GalaxyMapTable.System => document.Systems,
            GalaxyMapTable.Planet => document.Planets,
            GalaxyMapTable.PlotPlanet => document.PlotPlanets,
            GalaxyMapTable.Map => document.Maps,
            GalaxyMapTable.Relay => document.Relays,
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null)
        };

    private static string Display(object? value) => value switch
    {
        null => string.Empty,
        double number => GalaxyMapNumber.FormatDisplay(number),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
