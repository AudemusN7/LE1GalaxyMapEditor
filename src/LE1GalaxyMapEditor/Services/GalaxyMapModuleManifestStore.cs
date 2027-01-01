using System.IO;
using System.Text.Json;
using LE1GalaxyMapEditor.Models;

namespace LE1GalaxyMapEditor.Services;

/// <summary>
/// Reads and atomically writes editor-only module metadata. The game-facing CSV
/// files remain ordinary Legendary Explorer partial-table exports.
/// </summary>
public sealed class GalaxyMapModuleManifestStore
{
    public const string FileName = "module.json";
    public const int CurrentSchemaVersion = 3;

    public GalaxyMapModule Load(string folderPath)
    {
        var fullFolderPath = RequireFolder(folderPath);
        var manifestPath = Path.Combine(fullFolderPath, FileName);
        if (!File.Exists(manifestPath))
        {
            throw new GalaxyMapLoadException($"The module folder has no {FileName}: {fullFolderPath}");
        }

        ModuleManifestDto manifest;
        try
        {
            using var stream = File.OpenRead(manifestPath);
            manifest = JsonSerializer.Deserialize<ModuleManifestDto>(stream, EditorStorage.Modules)
                ?? throw new GalaxyMapLoadException($"{FileName} contains no module metadata.");
        }
        catch (GalaxyMapLoadException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new GalaxyMapLoadException($"Could not read {manifestPath}: {exception.Message}", exception);
        }

        if (manifest.SchemaVersion is < 1 or > CurrentSchemaVersion)
        {
            throw new GalaxyMapLoadException(
                $"{manifestPath} uses unsupported schema version {manifest.SchemaVersion}; expected {CurrentSchemaVersion}.");
        }

        try
        {
            return new GalaxyMapModule(
                manifest.Name ?? string.Empty,
                manifest.Tag ?? string.Empty,
                manifest.Color,
                fullFolderPath,
                manifest.IsReadOnly,
                manifest.LoadOrder,
                manifest.Reservations?.ToModel() ?? ModuleIdReservations.Empty,
                manifest.ClusterTextures,
                manifest.PlanetTextures?.Select(texture => new PlanetTextureLink(
                    texture.Id ?? string.Empty,
                    texture.InMemoryPath ?? string.Empty,
                    texture.RelativePath ?? string.Empty,
                    texture.Categories)).ToArray());
        }
        catch (ArgumentException exception)
        {
            throw new GalaxyMapLoadException($"Invalid module metadata in {manifestPath}: {exception.Message}", exception);
        }
    }

    public void Save(GalaxyMapModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (module.IsBaseGame || module.FolderPath is null)
        {
            throw new InvalidOperationException("BASEGAME and modules without a folder cannot have a writable manifest.");
        }

        Save(module.FolderPath, module);
    }

    public void Save(string folderPath, GalaxyMapModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (module.IsBaseGame)
        {
            throw new InvalidOperationException("BASEGAME metadata is built into the application and cannot be written.");
        }

        var fullFolderPath = Path.GetFullPath(folderPath);
        if (module.FolderPath is not null &&
            !string.Equals(fullFolderPath, module.FolderPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("A module manifest can only be written to that module's own folder.");
        }

        var dto = new ModuleManifestDto
        {
            SchemaVersion = CurrentSchemaVersion,
            Name = module.Name,
            Tag = module.Tag,
            Color = module.Color,
            IsReadOnly = module.IsReadOnly,
            LoadOrder = module.LoadOrder,
            ClusterTextures = module.ClusterTextureLinks.ToDictionary(pair => pair.Key, pair => pair.Value),
            PlanetTextures = module.PlanetTextureLinks.Select(texture => new PlanetTextureDto
            {
                Id = texture.Id,
                InMemoryPath = texture.InMemoryPath,
                RelativePath = texture.RelativePath,
                Categories = texture.Categories
            }).ToList(),
            Reservations = ReservationDto.From(module.Reservations)
        };

        EditorStorage.Save(Path.Combine(fullFolderPath, FileName), dto, EditorStorage.Modules);
    }

    private static string RequireFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            throw new GalaxyMapLoadException($"The module folder does not exist: {folderPath}");
        }

        return Path.GetFullPath(folderPath);
    }

    private sealed class ModuleManifestDto
    {
        public int SchemaVersion { get; set; }
        public string? Name { get; set; }
        public string? Tag { get; set; }
        public ModuleColor Color { get; set; }
        public bool IsReadOnly { get; set; }
        public int LoadOrder { get; set; }
        public Dictionary<int, string>? ClusterTextures { get; set; }
        public List<PlanetTextureDto>? PlanetTextures { get; set; }
        public ReservationDto? Reservations { get; set; }
    }

    private sealed class PlanetTextureDto
    {
        public string? Id { get; set; }
        public string? InMemoryPath { get; set; }
        public string? RelativePath { get; set; }
        public PlanetTextureCategory Categories { get; set; }
    }
}
