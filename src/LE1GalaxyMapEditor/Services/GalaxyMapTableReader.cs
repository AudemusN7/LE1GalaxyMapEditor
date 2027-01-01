using System.Globalization;
using System.IO;
using LE1GalaxyMapEditor.Models;

namespace LE1GalaxyMapEditor.Services;

/// <summary>
/// Shared row materialiser. CSV and PCC supply their own snapshots. Only named
/// model fields are parsed, all other columns remain in physical source order.
/// </summary>
internal sealed class GalaxyMapTableReader
{
    private static readonly IReadOnlyDictionary<GalaxyMapTable, IReadOnlySet<string>> KnownColumnsByTable =
        new Dictionary<GalaxyMapTable, IReadOnlySet<string>>
        {
            [GalaxyMapTable.Cluster] = Fields("Label", "X", "Y", "Name", "NameText", "SphereSize", "Background"),
            [GalaxyMapTable.System] = Fields("Label", "Cluster", "X", "Y", "Name", "NameText", "Scale", "ShowNebula"),
            [GalaxyMapTable.Planet] = Fields("Label", "System", "X", "Y", "Name", "NameText", "ActiveWorld",
                "Description", "ButtonLabel", "Map", "Scale", "RingColor", "OrbitRing", "SystemLevelType",
                "PlanetLevelType", "Event", "ImageIndex"),
            [GalaxyMapTable.PlotPlanet] = Fields("Code", "Name", "NameText"),
            [GalaxyMapTable.Map] = Fields("Map", "StartPoint"),
            [GalaxyMapTable.Relay] = Fields("StartCluster", "EndCluster")
        };

    private readonly int[] _extraFields;
    private readonly HashSet<int> _rowIds = [];
    private readonly GalaxyMapLayer _layer;

    public GalaxyMapTableReader(GalaxyMapLayer layer, CsvTableSchema schema, string sourceName)
    {
        _layer = layer;
        Schema = schema;
        var headers = schema.Headers;
        if (!string.IsNullOrEmpty(headers[0]))
            throw new GalaxyMapLoadException($"{sourceName} must have an unnamed first column for its 2DA Row ID.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { CsvRowSnapshot.RowIdColumnName };
        foreach (var name in headers.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
                throw new GalaxyMapLoadException($"{sourceName} has a blank or duplicate header after its Row ID column.");
        }

        var required = KnownColumns(schema.Table);
        var missing = required.Where(name => !names.Contains(name)).ToArray();
        if (missing.Length > 0)
            throw new GalaxyMapLoadException($"{sourceName} is missing required column(s): {string.Join(", ", missing)}.");

        _extraFields = Enumerable.Range(1, headers.Count - 1).Where(index => !required.Contains(headers[index])).ToArray();
        layer.SetSchema(schema);
    }

    public CsvTableSchema Schema { get; }

    public static IReadOnlySet<string> KnownColumns(GalaxyMapTable table) => KnownColumnsByTable[table];

    private static HashSet<string> Fields(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);

    public void Add(CsvRowSnapshot snapshot)
    {
        var row = new RowValues(snapshot, Schema.SourceIdentity is not null);
        GalaxyMapRow model = Schema.Table switch
        {
            GalaxyMapTable.Cluster => new Cluster
            {
                RowId = row.RequiredInt(CsvRowSnapshot.RowIdColumnName),
                Label = row.Value("Label"),
                X = row.RequiredDouble("X"),
                Y = row.RequiredDouble("Y"),
                Name = row.RequiredInt("Name"),
                NameText = row.Value("NameText"),
                SphereSize = row.RequiredDouble("SphereSize"),
                Background = row.Value("Background")
            },
            GalaxyMapTable.System => new GalaxySystem
            {
                RowId = row.RequiredInt(CsvRowSnapshot.RowIdColumnName),
                Label = row.Value("Label"),
                ClusterRowId = row.RequiredInt("Cluster"),
                X = row.RequiredDouble("X"),
                Y = row.RequiredDouble("Y"),
                Name = row.RequiredInt("Name"),
                NameText = row.Value("NameText"),
                Scale = row.RequiredDouble("Scale"),
                ShowNebula = row.RequiredInt("ShowNebula")
            },
            GalaxyMapTable.Planet => new Planet
            {
                RowId = row.RequiredInt(CsvRowSnapshot.RowIdColumnName),
                Label = row.Value("Label"),
                SystemRowId = row.RequiredInt("System"),
                X = row.RequiredDouble("X"),
                Y = row.RequiredDouble("Y"),
                Name = row.RequiredInt("Name"),
                NameText = row.Value("NameText"),
                ActiveWorld = row.RequiredInt("ActiveWorld"),
                Description = row.NullableInt("Description"),
                ButtonLabel = row.NullableInt("ButtonLabel"),
                MapRowId = row.RequiredInt("Map"),
                Scale = row.RequiredDouble("Scale"),
                RingColor = row.RequiredPackedColor("RingColor"),
                OrbitRing = row.RequiredInt("OrbitRing"),
                SystemLevelType = row.RequiredInt("SystemLevelType"),
                PlanetLevelType = row.NullableInt("PlanetLevelType"),
                Event = row.Value("Event"),
                ImageIndex = row.NullableInt("ImageIndex")
            },
            GalaxyMapTable.PlotPlanet => new PlotPlanetEntry
            {
                RowId = row.RequiredInt(CsvRowSnapshot.RowIdColumnName),
                Code = row.RequiredInt("Code"),
                Name = row.RequiredInt("Name"),
                NameText = row.Value("NameText")
            },
            GalaxyMapTable.Map => new MapEntry
            {
                RowId = row.RequiredInt(CsvRowSnapshot.RowIdColumnName),
                MapName = row.Value("Map"),
                StartPoint = row.Value("StartPoint")
            },
            GalaxyMapTable.Relay => new RelayConnection
            {
                RowId = row.RequiredInt(CsvRowSnapshot.RowIdColumnName),
                StartClusterEncoded = row.RequiredInt("StartCluster"),
                EndClusterEncoded = row.RequiredInt("EndCluster")
            },
            _ => throw new ArgumentOutOfRangeException(nameof(Schema.Table))
        };

        if (!_rowIds.Add(model.RowId))
            throw new GalaxyMapLoadException($"{Schema.Table} contains duplicate row ID {model.RowId}.");

        model.InitialiseExtraColumns(_extraFields.Length);
        foreach (var index in _extraFields)
            model.AddExtraField(Schema.Headers[index], snapshot.OriginalValues[index]);
        model.CsvSnapshot = snapshot;
        _layer.Add(model);
    }

    public void Finish() => _layer.SetSourceRowOrder(Schema.Table, _layer.Rows(Schema.Table).Select(row => row.RowId));

    private readonly struct RowValues(CsvRowSnapshot snapshot, bool fromPcc)
    {
        public string Value(string fieldName) => snapshot.GetOriginalValue(fieldName)
            ?? throw new GalaxyMapLoadException($"{snapshot.SourceName} is missing the '{fieldName}' column.");

        public int RequiredInt(string fieldName) => ParseInt(Value(fieldName), fieldName, nullable: false)!.Value;
        public int? NullableInt(string fieldName) => ParseInt(Value(fieldName), fieldName, nullable: true);

        public long RequiredPackedColor(string fieldName)
        {
            var rawValue = Value(fieldName).Trim();
            if (decimal.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                decimal.Truncate(value) == value &&
                value >= int.MinValue &&
                value <= uint.MaxValue)
            {
                return decimal.ToInt64(value);
            }

            throw Error(fieldName, rawValue, "signed or unsigned packed 32-bit whole number");
        }

        public double RequiredDouble(string fieldName)
        {
            var rawValue = Value(fieldName).Trim();
            if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return value;
            }

            throw Error(fieldName, rawValue, "number");
        }

        private int? ParseInt(string rawValue, string fieldName, bool nullable)
        {
            var trimmed = rawValue.Trim();
            if (nullable && trimmed.Length == 0)
            {
                return null;
            }

            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                return value;
            }

            throw Error(fieldName, rawValue, nullable ? "whole number or blank" : "whole number");
        }

        private GalaxyMapLoadException Error(string fieldName, string value, string expected)
        {
            var source = fromPcc
                ? $"{snapshot.SourceName}, 2DA row {snapshot.OriginalValues[0]}"
                : $"{Path.GetFileName(snapshot.SourceName)}, CSV row {snapshot.SourceRowNumber}";
            return new GalaxyMapLoadException($"{source}, field '{fieldName}' expected a {expected} but found '{value}'.");
        }
    }
}
