using System.Collections.ObjectModel;

namespace LE1GalaxyMapEditor.Models;

public enum GalaxyMapCellType
{
    Text,
    Int,
    Float,
    Name,
    Null
}

/// <summary>Storage-neutral cell value retained from CSV or PCC source data.</summary>
public readonly record struct GalaxyMapSourceCell(
    GalaxyMapCellType Type,
    string Text,
    int IntValue = 0,
    float FloatValue = 0,
    string? NameValue = null,
    int NameNumber = 0)
{
    public static GalaxyMapSourceCell Csv(string? value)
        => new(GalaxyMapCellType.Text, value ?? string.Empty);

    public static GalaxyMapSourceCell Int(int value)
        => new(GalaxyMapCellType.Int, value.ToString(System.Globalization.CultureInfo.InvariantCulture), IntValue: value);

    public static GalaxyMapSourceCell Float(float value)
        => new(GalaxyMapCellType.Float, value.ToString("R", System.Globalization.CultureInfo.InvariantCulture), FloatValue: value);

    // "Landing_2" may be a literal name or "Landing" with instance 3.
    // The display token alone cannot reproduce an untouched PCC cell.
    public static GalaxyMapSourceCell Name(string? value, int number = 0)
        => new(GalaxyMapCellType.Name,
            number > 0 ? FormattableString.Invariant($"{value}_{number - 1}") : value ?? string.Empty,
            NameValue: value ?? string.Empty, NameNumber: number);

    public static GalaxyMapSourceCell Null()
        => new(GalaxyMapCellType.Null, string.Empty);
}

public sealed record GalaxyMapTableSourceIdentity(
    string PackagePath,
    string ExportObjectName,
    string ExportClassName);

/// <summary>
/// Preserves source cell values and types so an override can copy every untouched
/// value. The legacy name remains while BASEGAME is sourced from embedded CSV.
/// </summary>
public sealed class CsvRowSnapshot
{
    public const string RowIdColumnName = "Row ID";

    private readonly SourceColumnLayout _columns;
    private HashSet<string>? _dirtyColumns;

    public CsvRowSnapshot(
        string sourceName,
        int sourceRowNumber,
        IEnumerable<string> headers,
        IEnumerable<string> originalValues)
        : this(sourceName, sourceRowNumber, new SourceColumnLayout(headers),
            originalValues.Select(GalaxyMapSourceCell.Csv).ToArray())
    {
    }

    private CsvRowSnapshot(
        string sourceName,
        int sourceRowNumber,
        SourceColumnLayout columns,
        GalaxyMapSourceCell[] cells,
        string[]? values = null)
    {
        if (columns.Headers.Count != cells.Length)
            throw new ArgumentException("Source headers and row values must have the same length.");

        SourceName = sourceName ?? string.Empty;
        SourceRowNumber = sourceRowNumber;
        _columns = columns;
        OriginalCells = Array.AsReadOnly(cells);
        OriginalValues = Array.AsReadOnly(values ?? Array.ConvertAll(cells, static cell => cell.Text));
    }

    private CsvRowSnapshot(CsvRowSnapshot source, bool copyDirtyColumns)
    {
        SourceName = source.SourceName;
        SourceRowNumber = source.SourceRowNumber;
        _columns = source._columns;
        OriginalCells = source.OriginalCells;
        OriginalValues = source.OriginalValues;
        if (copyDirtyColumns && source._dirtyColumns is not null)
            _dirtyColumns = new HashSet<string>(source._dirtyColumns, StringComparer.OrdinalIgnoreCase);
    }

    public string SourceName { get; }
    public int SourceRowNumber { get; }
    public IReadOnlyList<string> Headers => _columns.Headers;
    public IReadOnlyList<string> OriginalValues { get; }
    public IReadOnlyList<GalaxyMapSourceCell> OriginalCells { get; }
    public IReadOnlySet<string> DirtyColumns =>
        (IReadOnlySet<string>?)_dirtyColumns ?? System.Collections.Frozen.FrozenSet<string>.Empty;
    public bool HasChanges => _dirtyColumns is { Count: > 0 };

    public void MarkDirty(string columnName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(columnName);
        (_dirtyColumns ??= new(StringComparer.OrdinalIgnoreCase)).Add(columnName.Trim());
    }

    public bool IsDirty(string columnName)
        => _dirtyColumns is not null && !string.IsNullOrWhiteSpace(columnName) &&
           _dirtyColumns.Contains(columnName.Trim());

    public string? GetOriginalValue(string columnName)
        => _columns.TryFind(columnName, out var index) ? OriginalValues[index] : null;

    public GalaxyMapSourceCell? GetOriginalCell(string columnName)
        => _columns.TryFind(columnName, out var index) ? OriginalCells[index] : null;

    public CsvRowSnapshot Clone() => new(this, copyDirtyColumns: true);

    public CsvRowSnapshot CloneForOverride() => new(this, copyDirtyColumns: false);

    // Only parsers and writers transfer owned arrays here. Public construction
    // above copies caller data. Clones share immutable cells and header indexes.
    internal static CsvRowSnapshot FromParsedRow(
        string sourceName, int sourceRowNumber, CsvTableSchema schema, string[] values)
        => new(sourceName, sourceRowNumber, schema.Columns,
            Array.ConvertAll(values, GalaxyMapSourceCell.Csv), values);

    internal static CsvRowSnapshot FromTypedRow(
        string sourceName, int sourceRowNumber, CsvTableSchema schema, GalaxyMapSourceCell[] cells)
        => new(sourceName, sourceRowNumber, schema.Columns, cells);
}

/// <summary>One case-insensitive name index per table, including the unnamed ID column.</summary>
internal sealed class SourceColumnLayout
{
    private readonly Dictionary<string, int> _indexes;

    public SourceColumnLayout(IEnumerable<string> headers)
    {
        Headers = Array.AsReadOnly(headers.ToArray());
        _indexes = new(Headers.Count, StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < Headers.Count; index++)
        {
            var header = index == 0 && string.IsNullOrWhiteSpace(Headers[index])
                ? CsvRowSnapshot.RowIdColumnName : Headers[index];
            _indexes.TryAdd(header, index);
        }
    }

    public IReadOnlyList<string> Headers { get; }

    public bool TryFind(string columnName, out int index)
    {
        index = -1;
        return !string.IsNullOrWhiteSpace(columnName) &&
               (_indexes.TryGetValue(columnName, out index) || _indexes.TryGetValue(columnName.Trim(), out index));
    }
}

/// <summary>Column and physical-source metadata for one galaxy-map table.</summary>
public sealed class CsvTableSchema
{
    internal SourceColumnLayout Columns { get; }
    private readonly IReadOnlyDictionary<string, GalaxyMapCellType> _defaultCellTypes;

    public CsvTableSchema(
        GalaxyMapTable table,
        IEnumerable<string> headers,
        IReadOnlyDictionary<string, GalaxyMapCellType>? defaultCellTypes = null,
        GalaxyMapTableSourceIdentity? sourceIdentity = null)
    {
        Table = table;
        Columns = new SourceColumnLayout(headers);
        if (Headers.Count == 0)
        {
            throw new ArgumentException("A CSV table schema must contain at least its Row ID column.", nameof(headers));
        }

        _defaultCellTypes = new ReadOnlyDictionary<string, GalaxyMapCellType>(new Dictionary<string, GalaxyMapCellType>(
            defaultCellTypes ?? new Dictionary<string, GalaxyMapCellType>(),
            StringComparer.OrdinalIgnoreCase));
        SourceIdentity = sourceIdentity;
    }

    public GalaxyMapTable Table { get; }
    public IReadOnlyList<string> Headers => Columns.Headers;
    public IReadOnlyDictionary<string, GalaxyMapCellType> DefaultCellTypes => _defaultCellTypes;
    public GalaxyMapTableSourceIdentity? SourceIdentity { get; }

    public GalaxyMapCellType DefaultCellType(string columnName)
        => _defaultCellTypes.GetValueOrDefault(columnName, GalaxyMapCellType.Name);
}
