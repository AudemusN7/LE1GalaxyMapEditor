using System.IO;
using LE1GalaxyMapEditor.Models;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;

namespace LE1GalaxyMapEditor.Services;

/// <summary>Creates a galaxy-map PCC containing the selected row-empty partial tables.</summary>
public sealed class GalaxyMapTemplatePackageService
{
    internal static IMEPackage OpenTemplate()
    {
        const string name = CsvGalaxyMapLoader.BuiltInResourcePrefix + "GXM_2DA_Template.pcc";
        using var stream = typeof(GalaxyMapTemplatePackageService).Assembly.GetManifestResourceStream(name)
            ?? throw new GalaxyMapLoadException("The embedded galaxy-map PCC template is missing.");
        return MEPackageHandler.OpenMEPackageFromStream(stream);
    }

    internal static ExportEntry RequireTable(IMEPackage package, string name)
    {
        var exports = PccGalaxyMapLoader.TableExports(package, name);
        return exports.Length == 1 ? exports[0] : throw new GalaxyMapLoadException(
            $"The PCC template must contain exactly one supported export named '{name}'.");
    }

    public string Create(
        string destinationPath,
        IEnumerable<GalaxyMapTable>? includedTables = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var included = includedTables is null
            ? Enum.GetValues<GalaxyMapTable>().ToHashSet()
            : includedTables.ToHashSet();
        var destination = Path.GetFullPath(destinationPath);
        if (File.Exists(destination))
        {
            throw new IOException($"A file already exists at '{destination}'.");
        }

        var destinationDirectory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("The destination must have a parent directory.", nameof(destinationPath));
        if (!Directory.Exists(destinationDirectory))
        {
            throw new DirectoryNotFoundException(
                $"The destination directory does not exist: {destinationDirectory}");
        }

        var temporaryPath = Path.Combine(
            destinationDirectory,
            $".{Path.GetFileNameWithoutExtension(destination)}.{Guid.NewGuid():N}.tmp.pcc");
        try
        {
            using (var package = OpenTemplate())
            {
                var excludedExports = new List<ExportEntry>();
                foreach (var pair in PccGalaxyMapLoader.SupportedExports)
                {
                    var export = RequireTable(package, pair.Value);
                    if (!included.Contains(pair.Key))
                    {
                        excludedExports.Add(export);
                        continue;
                    }

                    var schemaTable = new Bio2DA(export);
                    var blankTable = new Bio2DA
                    {
                        Export = export,
                        IsIndexed = schemaTable.IsIndexed
                    };
                    foreach (var column in schemaTable.ColumnNames)
                    {
                        blankTable.AddColumn(column);
                    }
                    blankTable.Write2DAToExport(export);
                }

                EntryPruner.TrashEntries(package, excludedExports);

                PccSaveGuard.SaveTemporary(package, temporaryPath);
            }

            ValidateBlankPackage(temporaryPath, included);
            File.Move(temporaryPath, destination);
            return destination;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void ValidateBlankPackage(
        string packagePath,
        IReadOnlySet<GalaxyMapTable> includedTables)
    {
        using var package = MEPackageHandler.OpenLE1Package(packagePath, forceLoadFromDisk: true);
        foreach (var pair in PccGalaxyMapLoader.SupportedExports)
        {
            var matches = PccGalaxyMapLoader.TableExports(package, pair.Value);
            var isValid = includedTables.Contains(pair.Key)
                ? matches.Length == 1 && new Bio2DA(matches[0]).RowCount == 0
                : matches.Length == 0;
            if (!isValid)
            {
                throw new GalaxyMapLoadException(
                    $"The created PCC failed validation for export '{pair.Value}'.");
            }
        }
    }
}
