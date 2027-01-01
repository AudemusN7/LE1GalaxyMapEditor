using System.Globalization;
using System.IO;
using LE1GalaxyMapEditor.Models;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;

namespace LE1GalaxyMapEditor.Services;

/// <summary>Commits all requested tables in one PCC replacement transaction.</summary>
public sealed class PccGalaxyMapWriter
{
    private const string TableContainerName = "BIOG_2DA_GalaxyMap_X";
    private readonly PccGalaxyMapLoader _loader;

    public PccGalaxyMapWriter(PccGalaxyMapLoader? loader = null)
    {
        _loader = loader ?? new PccGalaxyMapLoader();
    }

    public void WriteTables(GalaxyMapLayer layer, IEnumerable<GalaxyMapTable> tables)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(tables);
        var requestedTables = tables.Distinct().ToArray();
        if (requestedTables.Length == 0)
        {
            return;
        }

        if (layer.Module.IsBaseGame || layer.Module.IsReadOnly)
        {
            throw new InvalidOperationException("PCC output is only permitted for a writable module layer.");
        }
        if (layer.SourcePackagePath is null || layer.SourcePackageFingerprint is null)
        {
            throw new InvalidOperationException("The module layer is not linked to a loaded PCC.");
        }

        var packagePath = Path.GetFullPath(layer.SourcePackagePath);
        if (layer.Module.GalaxyMapPackagePath is { } declared &&
            !string.Equals(packagePath, declared, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The loaded PCC does not match the selected module's galaxy-map package.");
        EnsureUnchanged(packagePath, layer.SourcePackageFingerprint);
        var temporaryPath = Path.Combine(
            Path.GetDirectoryName(packagePath)!,
            $".{Path.GetFileNameWithoutExtension(packagePath)}.{Guid.NewGuid():N}.commit.pcc");
        var editedExports = new HashSet<int>();
        var writtenTables = new Dictionary<GalaxyMapTable, SerializedTable>();

        try
        {
            using (var package = MEPackageHandler.OpenLE1Package(packagePath, forceLoadFromDisk: true))
            {
                foreach (var table in requestedTables)
                {
                    var schema = layer.GetSchema(table);
                    ExportEntry export;
                    GalaxyMapTableSourceIdentity identity;
                    if (schema?.SourceIdentity is { } existingIdentity)
                    {
                        identity = existingIdentity;
                        export = ResolveExport(package, identity);
                    }
                    else
                    {
                        export = ResolveSupportedExport(package, table) ?? ImportTemplateExport(package, table);
                        identity = new GalaxyMapTableSourceIdentity(
                            packagePath,
                            export.ObjectName.Name,
                            export.ClassName);
                        var fallback = schema ?? CsvGalaxyMapLoader.GetCanonicalSchema(table);
                        schema = new CsvTableSchema(
                            table,
                            fallback.Headers,
                            fallback.DefaultCellTypes,
                            identity);
                    }
                    var source = export.GetBinaryData<Bio2DABinary>();
                    ValidateColumns(schema, source, identity);
                    // Refuse to rewrite a layout that LEC cannot fully round-trip.
                    // Otherwise an edit can silently drop unknown binary data.
                    if (!export.DataReadOnly[export.propsEnd()..].SequenceEqual(source.ToBytes(package)))
                        throw new InvalidOperationException(
                            $"Cannot safely rewrite {export.InstancedFullPath}. Its 2DA binary contains unsupported data.");
                    editedExports.Add(export.UIndex);
                    writtenTables[table] = WriteTable(layer, table, schema, source, export);
                }

                PccSaveGuard.SaveTemporary(package, temporaryPath);
            }

            using (var original = MEPackageHandler.OpenLE1Package(packagePath, forceLoadFromDisk: true))
            using (var candidate = MEPackageHandler.OpenLE1Package(temporaryPath, forceLoadFromDisk: true))
                PccSaveGuard.Verify(original, candidate, editedExports);

            var verifiedLayer = _loader.Load(temporaryPath, layer.Module);
            VerifyWrittenTables(verifiedLayer, writtenTables);
            EnsureUnchanged(packagePath, layer.SourcePackageFingerprint);
            File.Replace(temporaryPath, packagePath, destinationBackupFileName: null, ignoreMetadataErrors: true);

            var committedFingerprint = GalaxyMapPackageFingerprint.Capture(packagePath);
            ApplyCommittedSnapshots(layer, verifiedLayer, writtenTables.Keys, packagePath, committedFingerprint);
        }
        catch (Exception error) when (error is not (IOException or UnauthorizedAccessException or
            InvalidOperationException or GalaxyMapLoadException or OutOfMemoryException))
        {
            throw new GalaxyMapLoadException($"Could not save {Path.GetFileName(packagePath)}. {error.Message}", error);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static ExportEntry ImportTemplateExport(IMEPackage destination, GalaxyMapTable table)
    {
        var exportName = PccGalaxyMapLoader.SupportedExports[table];
        using var template = GalaxyMapTemplatePackageService.OpenTemplate();
        var source = GalaxyMapTemplatePackageService.RequireTable(template, exportName);
        var containers = destination.Exports.Where(candidate =>
            !candidate.IsDefaultObject &&
            string.Equals(candidate.ClassName, "Package", StringComparison.Ordinal) &&
            string.Equals(candidate.ObjectName.Name, TableContainerName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (containers.Length > 1)
        {
            throw new InvalidOperationException(
                $"The PCC contains multiple package exports named '{TableContainerName}'.");
        }
        var container = containers.SingleOrDefault()
            ?? destination.CreatePackageExport(new NameReference(TableContainerName));

        var relinkIssues = EntryImporter.ImportAndRelinkEntries(
            EntryImporter.PortingOption.CloneAllDependencies,
            source,
            destination,
            targetLinkEntry: container,
            shouldRelink: true,
            rop: new RelinkerOptionsPackage { ImportExportDependencies = true },
            newEntry: out var imported);
        if (relinkIssues.Count != 0)
            throw new InvalidOperationException($"Could not relink {exportName}: {relinkIssues[0].Message}");
        if (imported is not ExportEntry importedExport ||
            !string.Equals(importedExport.ClassName, "Bio2DANumberedRows", StringComparison.Ordinal) ||
            !string.Equals(importedExport.ObjectName.Name, exportName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Legendary Explorer Core did not create the expected export '{exportName}'.");
        }
        if (!ReferenceEquals(importedExport.Parent, container))
        {
            throw new InvalidOperationException(
                $"Legendary Explorer Core did not place '{exportName}' under '{TableContainerName}'.");
        }

        return importedExport;
    }

    private static ExportEntry? ResolveSupportedExport(IMEPackage package, GalaxyMapTable table)
    {
        var exportName = PccGalaxyMapLoader.SupportedExports[table];
        var matches = PccGalaxyMapLoader.TableExports(package, exportName);
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidOperationException(
                $"The PCC contains multiple Bio2DANumberedRows exports named '{exportName}'.")
        };
    }

    private static SerializedTable WriteTable(
        GalaxyMapLayer layer,
        GalaxyMapTable table,
        CsvTableSchema schema,
        Bio2DABinary source,
        ExportEntry export)
    {
        // Physical source order is diagnostic input, not an authoring constraint.
        // Every persisted table uses the same canonical numerical row order as CSV.
        var rows = layer.Rows(table).OrderBy(row => row.RowId).ToArray();
        for (var index = 1; index < rows.Length; index++)
        {
            if (rows[index - 1].RowId == rows[index].RowId)
                throw new InvalidOperationException(
                    $"The active {table} layer contains duplicate row ID {rows[index].RowId}.");
        }

        // Keep the original FNames, including literal numeric suffixes and
        // instance numbers. Keep dense tables dense unless the edit introduces a hole.
        var binary = new Bio2DABinary
        {
            Export = export,
            IsIndexed = source.IsIndexed || rows.Length == 0,
            ColumnNames = source.ColumnNames,
            Cells = []
        };
        var columnNames = source.ColumnNames.Select(name => name.Instanced).ToArray();
        var serializedRows = new Dictionary<int, GalaxyMapSourceCell[]>(rows.Length);
        var rowIds = new int[rows.Length];
        for (var rowIndex = 0; rowIndex < rows.Length; rowIndex++)
        {
            var row = rows[rowIndex];
            if (row.CsvSnapshot is { } snapshot)
            {
                foreach (var dirty in snapshot.DirtyColumns)
                    if (!schema.Columns.TryFind(dirty, out _))
                        throw new InvalidOperationException(
                            $"{table} row {row.RowId} has an edit to '{dirty}' which the destination PCC cannot store.");
            }
            rowIds[rowIndex] = row.RowId;
            var cells = new GalaxyMapSourceCell[columnNames.Length];
            for (var columnIndex = 0; columnIndex < columnNames.Length; columnIndex++)
            {
                var cell = SerializeCell(row, table, columnNames[columnIndex], schema);
                cells[columnIndex] = cell;
                if (cell.Type == GalaxyMapCellType.Null)
                {
                    binary.IsIndexed = true;
                    continue;
                }
                var index = checked(rowIndex * columnNames.Length + columnIndex);
                binary.Cells.Add(index, ToBio2DaCell(cell, export.FileRef));
            }
            serializedRows.Add(row.RowId, cells);
        }

        if (rowIds.Length == 0)
        {
            export.RemoveProperty("m_lstRowNumbers");
            export.WriteBinary(binary);
        }
        else
        {
            var numbers = new ArrayProperty<IntProperty>(rowIds.Select(id => new IntProperty(id)), "m_lstRowNumbers");
            export.WritePropertyAndBinary(numbers, binary);
        }
        return new SerializedTable(columnNames, rowIds, serializedRows);
    }

    private static GalaxyMapSourceCell SerializeCell(
        GalaxyMapRow row,
        GalaxyMapTable table,
        string column,
        CsvTableSchema schema)
    {
        var snapshot = row.CsvSnapshot;
        var original = snapshot?.GetOriginalCell(column);
        var unchanged = snapshot is not null && !snapshot.IsDirty(column);
        if (unchanged &&
            original is { } untouched && untouched.Type != GalaxyMapCellType.Text)
        {
            return untouched;
        }

        var token = unchanged && original is { } textCell
            ? textCell.Text
            : GalaxyMapRowValueAccessor.GetCsvToken(row, column);
        // Reverting a value before commit must restore the original UE name
        // instance, numeric type or null, even though the field is still dirty.
        if (original is { Type: not GalaxyMapCellType.Text } previous && token == previous.Text)
            return previous;
        if (string.IsNullOrEmpty(token))
        {
            return GalaxyMapSourceCell.Null();
        }

        var type = original is { Type: not GalaxyMapCellType.Null and not GalaxyMapCellType.Text } typed
            ? typed.Type
            : schema.DefaultCellType(column);
        return type switch
        {
            GalaxyMapCellType.Int or GalaxyMapCellType.Float =>
                SerializeNumeric(token, table, column, row.RowId),
            GalaxyMapCellType.Name => SerializeName(token),
            GalaxyMapCellType.Null => GalaxyMapSourceCell.Null(),
            _ => throw new InvalidOperationException(
                $"No PCC cell type is available for {table} row {row.RowId}, column '{column}'.")
        };
    }

    private static GalaxyMapSourceCell SerializeName(string token)
    {
        var name = NameReference.FromInstancedString(token);
        if (name.Number < 0 || !string.Equals(name.Instanced, token, StringComparison.Ordinal))
            throw new InvalidOperationException($"'{token}' cannot be represented as an instanced PCC name.");
        return GalaxyMapSourceCell.Name(name.Name, name.Number);
    }

    private static GalaxyMapSourceCell SerializeNumeric(
        string token,
        GalaxyMapTable table,
        string column,
        int rowId)
    {
        if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
        {
            return GalaxyMapSourceCell.Int(integer);
        }
        if (GalaxyMapPccSchema.IsPackedColour(table, column))
        {
            if (uint.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unsigned))
                return GalaxyMapSourceCell.Int(unchecked((int)unsigned));
            throw new InvalidOperationException(
                $"{table} row {rowId}, column '{column}' requires a signed or unsigned 32-bit packed colour.");
        }
        if (float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            float.IsFinite(number))
        {
            return GalaxyMapSourceCell.Float(number);
        }

        throw new InvalidOperationException(
            $"{table} row {rowId}, column '{column}' must be a finite PCC numeric value; found '{token}'.");
    }

    private static Bio2DACell ToBio2DaCell(GalaxyMapSourceCell cell, IMEPackage package)
        => cell.Type switch
        {
            GalaxyMapCellType.Int => new Bio2DACell(cell.IntValue) { package = package },
            GalaxyMapCellType.Float => new Bio2DACell(cell.FloatValue) { package = package },
            GalaxyMapCellType.Name => new Bio2DACell(
                new NameReference(cell.NameValue ?? cell.Text, cell.NameNumber), package) { package = package },
            GalaxyMapCellType.Null => new Bio2DACell { package = package },
            _ => throw new InvalidOperationException("CSV text must be converted before PCC serialization.")
        };

    private static ExportEntry ResolveExport(IMEPackage package, GalaxyMapTableSourceIdentity identity)
    {
        var matches = PccGalaxyMapLoader.TableExports(package, identity.ExportObjectName, identity.ExportClassName);
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new InvalidOperationException(
                $"The PCC no longer contains export '{identity.ExportObjectName}'."),
            _ => throw new InvalidOperationException(
                $"The PCC now contains multiple exports named '{identity.ExportObjectName}'.")
        };
    }

    private static void ValidateColumns(
        CsvTableSchema schema,
        Bio2DABinary source,
        GalaxyMapTableSourceIdentity identity)
    {
        var expected = schema.Headers.Skip(1).ToArray();
        if (!expected.SequenceEqual(source.ColumnNames.Select(name => name.Instanced), StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The columns in export '{identity.ExportObjectName}' changed after the module was loaded.");
        }
    }

    private static void VerifyWrittenTables(
        GalaxyMapLayer verifiedLayer,
        IReadOnlyDictionary<GalaxyMapTable, SerializedTable> expected)
    {
        foreach (var pair in expected)
        {
            if (verifiedLayer.GetSchema(pair.Key) is not { } schema ||
                !schema.Headers.Skip(1).SequenceEqual(pair.Value.Columns, StringComparer.Ordinal))
                throw new IOException($"Temporary PCC verification failed for the {pair.Key} column names or order.");

            var actualRows = verifiedLayer.Rows(pair.Key).ToDictionary(row => row.RowId);
            if (!pair.Value.RowIds.SequenceEqual(verifiedLayer.GetSourceRowOrder(pair.Key)) ||
                actualRows.Count != pair.Value.RowIds.Length)
            {
                throw new IOException($"Temporary PCC verification failed for the {pair.Key} row order.");
            }

            foreach (var rowId in pair.Value.RowIds)
            {
                if (!actualRows.TryGetValue(rowId, out var row) || row.CsvSnapshot is null)
                {
                    throw new IOException(
                        $"Temporary PCC verification could not find {pair.Key} row {rowId}.");
                }
                var expectedCells = pair.Value.Cells[rowId];
                var actualCells = row.CsvSnapshot.OriginalCells;
                if (actualCells.Count != expectedCells.Length + 1)
                    throw new IOException($"Temporary PCC verification failed for the {pair.Key} column count.");
                for (var index = 0; index < expectedCells.Length; index++)
                {
                    var actual = actualCells[index + 1];
                    if (expectedCells[index] == actual)
                    {
                        continue;
                    }

                    var column = verifiedLayer.GetSchema(pair.Key)?.Headers.ElementAtOrDefault(index + 1)
                        ?? $"column {index + 1}";
                    throw new IOException(
                        $"Temporary PCC verification found a changed cell in {pair.Key} row {rowId}, " +
                        $"column '{column}': wrote {expectedCells[index].Type} '{expectedCells[index].Text}', " +
                        $"read {actual.Type} '{actual.Text}'.");
                }
            }
        }
    }

    private static void ApplyCommittedSnapshots(
        GalaxyMapLayer layer,
        GalaxyMapLayer verifiedLayer,
        IEnumerable<GalaxyMapTable> committedTables,
        string packagePath,
        GalaxyMapPackageFingerprint fingerprint)
    {
        foreach (var table in committedTables)
        {
            var verifiedRows = verifiedLayer.Rows(table).ToDictionary(row => row.RowId);
            foreach (var row in layer.Rows(table))
            {
                row.CsvSnapshot = verifiedRows[row.RowId].CsvSnapshot?.Clone();
            }
            var verifiedSchema = verifiedLayer.GetSchema(table)!;
            var identity = verifiedSchema.SourceIdentity is null
                ? null
                : verifiedSchema.SourceIdentity with { PackagePath = packagePath };
            layer.SetSchema(new CsvTableSchema(
                table,
                verifiedSchema.Headers,
                verifiedSchema.DefaultCellTypes,
                identity));
            layer.SetSourceRowOrder(table, verifiedLayer.GetSourceRowOrder(table));
        }
        layer.SetPackageSource(packagePath, fingerprint);
    }

    private static void EnsureUnchanged(
        string packagePath,
        GalaxyMapPackageFingerprint expectedFingerprint)
    {
        var actual = GalaxyMapPackageFingerprint.Capture(packagePath);
        if (actual != expectedFingerprint)
        {
            throw new InvalidOperationException(
                $"'{packagePath}' changed outside the editor. Refresh the module before committing.");
        }
    }

    private sealed record SerializedTable(
        string[] Columns,
        int[] RowIds,
        IReadOnlyDictionary<int, GalaxyMapSourceCell[]> Cells);
}
