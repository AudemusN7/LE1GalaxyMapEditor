using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using LE1GalaxyMapEditor.Models;
using Microsoft.VisualBasic.FileIO;

namespace LE1GalaxyMapEditor.Services;

public sealed class CsvGalaxyMapLoader
{
    public const string BuiltInSourceName = "Built-in LE1 galaxy map (read-only)";
    public const string BuiltInResourcePrefix = "LE1GalaxyMapEditor.Resources.Data.";

    private static readonly string[] TableNames = Enum.GetNames<GalaxyMapTable>();
    private static readonly Lazy<IReadOnlyDictionary<GalaxyMapTable, CsvTableSchema>> CanonicalSchemas =
        new(LoadCanonicalSchemas);

    public GalaxyMapDocument LoadBuiltIn() => LoadSources(BuiltInSources(), BuiltInSourceName);

    public GalaxyMapLayer LoadBuiltInLayer()
        => LoadLayerSources(BuiltInSources(), GalaxyMapModule.BaseGame, requireCanonicalHeaders: true);

    public GalaxyMapDocument LoadFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            throw new GalaxyMapLoadException($"The CSV folder does not exist: {folderPath}");
        }

        var fullFolderPath = Path.GetFullPath(folderPath);
        var csvFiles = Directory.EnumerateFiles(
            fullFolderPath,
            "*.csv",
            System.IO.SearchOption.TopDirectoryOnly).ToArray();
        var files = TableNames.ToDictionary(
            name => name,
            name => FindTableFile(fullFolderPath, name, csvFiles));
        var sources = files.ToDictionary(pair => pair.Key, pair => CsvTableSource.FromFile(pair.Value));
        return LoadSources(sources, fullFolderPath);
    }

    /// <summary>
    /// Loads the optional Legendary Explorer partial tables supplied by one
    /// module. A module may contain any subset of the six canonical files.
    /// </summary>
    public GalaxyMapLayer LoadPartFolder(string folderPath, GalaxyMapModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            throw new GalaxyMapLoadException($"The module folder does not exist: {folderPath}");
        }

        var fullFolderPath = Path.GetFullPath(folderPath);
        if (module.FolderPath is not null &&
            !string.Equals(fullFolderPath, module.FolderPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new GalaxyMapLoadException("A module can only be loaded from its declared folder.");
        }

        var files = Directory.EnumerateFiles(fullFolderPath, "*.csv", System.IO.SearchOption.TopDirectoryOnly).ToArray();
        var sources = new Dictionary<string, CsvTableSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var tableName in TableNames)
        {
            var canonicalName = $"GalaxyMap_{tableName}_part.csv";
            var matches = files.Where(path =>
                string.Equals(Path.GetFileName(path), canonicalName, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 1)
            {
                throw new GalaxyMapLoadException(
                    $"More than one partial CSV matches the {tableName} table in {fullFolderPath}.");
            }

            if (matches.Length == 1)
            {
                sources[tableName] = CsvTableSource.FromFile(matches[0]);
            }
        }

        return LoadLayerSources(sources, module, requireCanonicalHeaders: true);
    }

    public static CsvTableSchema GetCanonicalSchema(GalaxyMapTable table) => CanonicalSchemas.Value[table];

    // A PCC may extend or reorder the canonical columns. Keep its actual
    // physical schema and cell types, without serialising through CSV text.
    internal void LoadTypedTable(
        GalaxyMapLayer layer,
        GalaxyMapTable table,
        GalaxyMapTableSourceIdentity identity,
        string[] headers,
        IEnumerable<GalaxyMapSourceCell[]> rows)
    {
        var names = headers.Skip(1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count != headers.Length - 1 || names.Any(string.IsNullOrWhiteSpace) ||
            names.Contains(CsvRowSnapshot.RowIdColumnName))
            throw new GalaxyMapLoadException(
                $"Export '{identity.ExportObjectName}' in '{identity.PackagePath}' has a blank or duplicate column name.");
        var missing = GetCanonicalSchema(table).Headers.Skip(1).Where(column => !names.Contains(column)).ToArray();
        if (missing.Length > 0)
            throw new GalaxyMapLoadException(
                $"Export '{identity.ExportObjectName}' in '{identity.PackagePath}' is missing canonical {table} " +
                $"column(s): {string.Join(", ", missing)}.");

        var schema = new CsvTableSchema(table, headers, GalaxyMapPccSchema.DefaultCellTypes(table, headers), identity);
        var reader = new GalaxyMapTableReader(layer, schema, identity.ExportObjectName);
        var index = 0;
        foreach (var cells in rows)
            reader.Add(CsvRowSnapshot.FromTypedRow(identity.ExportObjectName, ++index, schema, cells));
        reader.Finish();
    }

    private static GalaxyMapDocument LoadSources(
        IReadOnlyDictionary<string, CsvTableSource> sources,
        string sourceName)
    {
        var layer = LoadLayerSources(sources, GalaxyMapModule.BaseGame, requireCanonicalHeaders: false);
        var document = new GalaxyMapDocument { SourceFolder = sourceName };
        foreach (var row in layer.Clusters) document.Clusters.Add(row);
        foreach (var row in layer.Systems) document.Systems.Add(row);
        foreach (var row in layer.Planets) document.Planets.Add(row);
        foreach (var row in layer.PlotPlanets) document.PlotPlanets.Add(row);
        foreach (var row in layer.Maps) document.Maps.Add(row);
        foreach (var row in layer.Relays) document.Relays.Add(row);
        document.RebuildRelationships();
        return document;
    }

    private static GalaxyMapLayer LoadLayerSources(
        IReadOnlyDictionary<string, CsvTableSource> sources,
        GalaxyMapModule module,
        bool requireCanonicalHeaders)
    {
        var layer = new GalaxyMapLayer(module);
        foreach (var table in Enum.GetValues<GalaxyMapTable>())
        {
            if (sources.TryGetValue(table.ToString(), out var source))
                ReadTable(layer, source, table, requireCanonicalHeaders);
        }

        return layer;
    }

    private static IReadOnlyDictionary<string, CsvTableSource> BuiltInSources()
    {
        return TableNames.ToDictionary(
            tableName => tableName,
            tableName =>
            {
                var fileName = $"GalaxyMap_{tableName}.csv";
                var resourceName = BuiltInResourcePrefix + fileName;
                var assembly = typeof(CsvGalaxyMapLoader).Assembly;
                if (assembly.GetManifestResourceInfo(resourceName) is null)
                {
                    throw new GalaxyMapLoadException(
                        $"The required built-in {tableName} CSV resource '{resourceName}' is missing. " +
                        "Reinstall the editor.");
                }

                return new CsvTableSource(
                    $"embedded:{fileName}",
                    () => assembly.GetManifestResourceStream(resourceName)
                          ?? throw new GalaxyMapLoadException(
                              $"The built-in CSV resource '{resourceName}' could not be opened."),
                    Embedded: true);
            });
    }

    private static string FindTableFile(
        string folderPath,
        string tableName,
        IReadOnlyList<string> files)
    {
        var preferredNames = new[] { $"GalaxyMap_{tableName}", tableName };

        foreach (var preferredName in preferredNames)
        {
            var matches = files.Where(path =>
                string.Equals(Path.GetFileNameWithoutExtension(path), preferredName, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 1)
            {
                return matches[0];
            }

            if (matches.Length > 1)
            {
                throw new GalaxyMapLoadException($"More than one CSV matches the {tableName} table.");
            }
        }

        var suffixPattern = new Regex($"(^|[_\\-.]){Regex.Escape(tableName)}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var suffixMatches = files.Where(path => suffixPattern.IsMatch(Path.GetFileNameWithoutExtension(path))).ToArray();
        return suffixMatches.Length switch
        {
            1 => suffixMatches[0],
            0 => throw new GalaxyMapLoadException(
                $"Missing {tableName} CSV. Expected 'GalaxyMap_{tableName}.csv' in {folderPath}."),
            _ => throw new GalaxyMapLoadException($"More than one CSV could be the {tableName} table.")
        };
    }

    private static IReadOnlyDictionary<GalaxyMapTable, CsvTableSchema> LoadCanonicalSchemas()
    {
        // These are assembly resources. Only their headers are needed when
        // loading a custom module independently of the read-only base layer.
        var sources = BuiltInSources();
        var schemas = new Dictionary<GalaxyMapTable, CsvTableSchema>();
        foreach (var table in Enum.GetValues<GalaxyMapTable>())
        {
            var source = sources[table.ToString()];
            using var stream = source.OpenStream();
            using var parser = OpenParser(stream);
            var headers = parser.ReadFields() ?? throw new GalaxyMapLoadException($"{source.DisplayName} is empty.");
            schemas[table] = new CsvTableSchema(table, headers, GalaxyMapPccSchema.DefaultCellTypes(table, headers));
        }
        return schemas;
    }

    private static TextFieldParser OpenParser(Stream stream)
    {
        var parser = new TextFieldParser(stream, Encoding.UTF8, detectEncoding: true, leaveOpen: true)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(",");
        return parser;
    }

    private static void ReadTable(
        GalaxyMapLayer layer,
        CsvTableSource source,
        GalaxyMapTable table,
        bool requireCanonicalHeaders)
    {
        try
        {
            using var stream = source.OpenStream();
            // The embedded tables are small, unquoted and overwhelmingly numeric.
            // Only split on commas when the entire resource is free of quotes.
            // All user files and any quoted resource use the full CSV grammar.
            if (source.Embedded)
            {
                using var input = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                var text = input.ReadToEnd();
                if (!text.Contains('"'))
                {
                    using var lines = new StringReader(text);
                    var reader = CreateReader(lines.ReadLine()?.Split(','));
                    var lineNumber = 1;
                    while (lines.ReadLine() is { } line)
                    {
                        lineNumber++;
                        if (!string.IsNullOrWhiteSpace(line))
                            AddRow(reader, lineNumber, line.Split(','));
                    }
                    reader.Finish();
                    return;
                }
                stream.Position = 0;
            }

            using var parser = OpenParser(stream);
            var csv = CreateReader(parser.ReadFields());
            while (!parser.EndOfData)
            {
                var line = checked((int)parser.LineNumber);
                AddRow(csv, line, parser.ReadFields() ?? []);
            }
            csv.Finish();
        }
        catch (MalformedLineException exception)
        {
            throw new GalaxyMapLoadException(
                $"Malformed CSV in {source.DisplayName} near line {exception.LineNumber}: {exception.Message}", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new GalaxyMapLoadException($"Could not read {source.DisplayName}: {exception.Message}", exception);
        }

        GalaxyMapTableReader CreateReader(string[]? headers)
        {
            if (headers is null || headers.Length == 0)
                throw new GalaxyMapLoadException($"{source.DisplayName} is empty.");
            if (requireCanonicalHeaders)
                ValidateCanonicalHeaders(source.DisplayName, table, headers);
            return new GalaxyMapTableReader(layer, new CsvTableSchema(table, headers), source.DisplayName);
        }

        void AddRow(GalaxyMapTableReader reader, int csvLine, string[] fields)
        {
            if (fields.All(string.IsNullOrEmpty))
                return;

            var count = reader.Schema.Headers.Count;
            if (fields.Length > count)
                throw new GalaxyMapLoadException(
                    $"{source.DisplayName}, CSV row {csvLine} has {fields.Length} values but only {count} columns.");

            if (fields.Length < count)
            {
                var supplied = fields.Length;
                Array.Resize(ref fields, count);
                Array.Fill(fields, string.Empty, supplied, count - supplied);
            }

            reader.Add(CsvRowSnapshot.FromParsedRow(source.DisplayName, csvLine, reader.Schema, fields));
        }
    }

    private static void ValidateCanonicalHeaders(
        string sourceName,
        GalaxyMapTable table,
        IReadOnlyList<string> actualHeaders)
    {
        var expectedHeaders = GetCanonicalSchema(table).Headers;
        if (actualHeaders.Count != expectedHeaders.Count)
        {
            throw new GalaxyMapLoadException(
                $"{sourceName} has {actualHeaders.Count} {table} columns; " +
                $"Legendary Explorer requires exactly {expectedHeaders.Count} canonical columns.");
        }

        for (var index = 0; index < expectedHeaders.Count; index++)
        {
            if (string.Equals(actualHeaders[index], expectedHeaders[index], StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var expected = index == 0 ? "an unnamed Row ID column" : $"'{expectedHeaders[index]}'";
            var actual = string.IsNullOrEmpty(actualHeaders[index])
                ? "an unnamed column"
                : $"'{actualHeaders[index]}'";
            throw new GalaxyMapLoadException(
                $"{sourceName} has {actual} at {table} column {index + 1}; expected {expected}. " +
                "Column names and order must match the canonical 2DA schema (letter casing is ignored).");
        }
    }

    private sealed record CsvTableSource(string DisplayName, Func<Stream> OpenStream, bool Embedded = false)
    {
        public static CsvTableSource FromFile(string path, bool displayFullPath = false)
        {
            var fullPath = Path.GetFullPath(path);
            return new CsvTableSource(displayFullPath ? fullPath : Path.GetFileName(fullPath), () => File.OpenRead(fullPath));
        }
    }
}
