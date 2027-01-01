using System.IO;
using LE1GalaxyMapEditor.Models;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;

namespace LE1GalaxyMapEditor.Services;

/// <summary>Loads module-owned galaxy-map partial 2DAs directly from an LE1 PCC.</summary>
public sealed class PccGalaxyMapLoader
{
    private const string ExportClassName = "Bio2DANumberedRows";

    private static readonly IReadOnlyDictionary<GalaxyMapTable, string> ExportNames
        = new Dictionary<GalaxyMapTable, string>
        {
            [GalaxyMapTable.Cluster] = "GalaxyMap_Cluster_part",
            [GalaxyMapTable.System] = "GalaxyMap_System_part",
            [GalaxyMapTable.Planet] = "GalaxyMap_Planet_part",
            [GalaxyMapTable.PlotPlanet] = "GalaxyMap_PlotPlanet_part",
            [GalaxyMapTable.Map] = "GalaxyMap_Map_part",
            [GalaxyMapTable.Relay] = "GalaxyMap_Relay_part"
        };

    private readonly CsvGalaxyMapLoader _modelLoader;

    public PccGalaxyMapLoader(CsvGalaxyMapLoader? modelLoader = null)
    {
        _modelLoader = modelLoader ?? new CsvGalaxyMapLoader();
    }

    public GalaxyMapLayer Load(
        string packagePath,
        GalaxyMapModule module,
        bool allowEmpty = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentNullException.ThrowIfNull(module);
        var fullPath = Path.GetFullPath(packagePath);
        if (!File.Exists(fullPath))
        {
            throw new GalaxyMapLoadException($"The galaxy-map PCC does not exist: {fullPath}");
        }

        var initialFingerprint = GalaxyMapPackageFingerprint.Capture(fullPath);
        var layer = new GalaxyMapLayer(module);

        try
        {
            // Only the supported tables are read. Unrelated assets in large DLC
            // packages remain on disk. The writer always opens a full package.
            using var package = MEPackageHandler.UnsafePartialLoad(fullPath, static export =>
                !export.IsDefaultObject &&
                string.Equals(export.ClassName, ExportClassName, StringComparison.Ordinal) &&
                ExportNames.Values.Contains(export.ObjectName.Name, StringComparer.OrdinalIgnoreCase));
            if (package.Game != MEGame.LE1)
                throw new GalaxyMapLoadException($"'{fullPath}' is not an LE1 package.");
            foreach (var pair in ExportNames)
            {
                var matches = TableExports(package, pair.Value);
                if (matches.Length > 1)
                {
                    throw new GalaxyMapLoadException(
                        $"'{fullPath}' contains more than one {ExportClassName} export named '{pair.Value}'.");
                }

                if (matches.Length == 1)
                {
                    ReadTable(layer, fullPath, pair.Key, matches[0]);
                }
            }
        }
        catch (GalaxyMapLoadException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new GalaxyMapLoadException(
                $"Could not open the LE1 galaxy-map PCC '{fullPath}': {exception.Message}",
                exception);
        }

        if (layer.Schemas.Count == 0 && !allowEmpty)
        {
            throw new GalaxyMapLoadException(
                $"'{fullPath}' does not contain a supported galaxy-map partial 2DA export.");
        }

        var finalFingerprint = GalaxyMapPackageFingerprint.Capture(fullPath);
        if (initialFingerprint != finalFingerprint)
        {
            throw new GalaxyMapLoadException(
                $"'{fullPath}' changed while it was being loaded. Refresh and try again.");
        }

        layer.SetPackageSource(fullPath, finalFingerprint);
        return layer;
    }

    public static IReadOnlyDictionary<GalaxyMapTable, string> SupportedExports => ExportNames;

    internal static ExportEntry[] TableExports(IMEPackage package, string name, string className = ExportClassName) =>
        package.Exports.Where(export => !export.IsDefaultObject && export.ClassName == className &&
            export.ObjectName.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();

    private void ReadTable(
        GalaxyMapLayer layer,
        string packagePath,
        GalaxyMapTable table,
        ExportEntry export)
    {
        // Read the binary's FNames directly. The pinned Bio2DA UI wrapper
        // discards the instance number of column names such as "Extra_4".
        var binary = export.GetBinaryData<Bio2DABinary>();
        var numbers = export.GetProperty<ArrayProperty<IntProperty>>("m_lstRowNumbers");
        var identity = new GalaxyMapTableSourceIdentity(packagePath, export.ObjectName.Name, export.ClassName);
        string[] headers = [string.Empty, .. binary.ColumnNames.Select(name => name.Instanced)];
        var count = binary.ColumnNames.Count;
        var rows = new GalaxyMapSourceCell[numbers?.Count ?? 0][];
        for (var index = 0; index < rows.Length; index++)
        {
            var cells = new GalaxyMapSourceCell[headers.Length];
            cells[0] = GalaxyMapSourceCell.Int(numbers![index].Value);
            Array.Fill(cells, GalaxyMapSourceCell.Null(), 1, count);
            rows[index] = cells;
        }

        foreach (var (index, value) in binary.Cells)
        {
            if (index < 0 || index >= (long)rows.Length * count)
                throw new GalaxyMapLoadException($"Export '{export.ObjectName.Instanced}' contains out-of-range cell {index}.");

            ref var cell = ref rows[index / count][index % count + 1];
            if (cell.Type != GalaxyMapCellType.Null)
                throw new GalaxyMapLoadException($"Export '{export.ObjectName.Instanced}' contains duplicate cell {index}.");
            cell = SourceCell(value);
        }

        _modelLoader.LoadTypedTable(layer, table, identity, headers, rows);
    }

    private static GalaxyMapSourceCell SourceCell(Bio2DACell cell)
        => cell.Type switch
        {
            Bio2DACell.Bio2DADataType.TYPE_INT => GalaxyMapSourceCell.Int(cell.IntValue),
            Bio2DACell.Bio2DADataType.TYPE_FLOAT => GalaxyMapSourceCell.Float(cell.FloatValue),
            Bio2DACell.Bio2DADataType.TYPE_NAME => GalaxyMapSourceCell.Name(cell.NameValue.Name, cell.NameValue.Number),
            Bio2DACell.Bio2DADataType.TYPE_NULL => GalaxyMapSourceCell.Null(),
            _ => throw new GalaxyMapLoadException($"Unsupported Bio2DA cell type '{cell.Type}'.")
        };
}
