using System.IO;
using System.Text.Json;

namespace LE1GalaxyMapEditor.Services;

public sealed record ProfileWorkspaceState(
    IReadOnlyList<string> ProfileIds,
    string? ActiveProfileId)
{
    public static ProfileWorkspaceState Empty { get; } = new([], null);
}

/// <summary>Persists only linked profile identities and the active profile.</summary>
public sealed class GalaxyMapProfileWorkspaceStore
{
    public const string FileName = "workspace.json";
    private const int CurrentSchemaVersion = 1;

    public GalaxyMapProfileWorkspaceStore(string? settingsPath = null)
    {
        SettingsPath = EditorStorage.PathFor(FileName, settingsPath);
    }

    public string SettingsPath { get; }

    public ProfileWorkspaceState Load()
    {
        if (!File.Exists(SettingsPath))
        {
            return ProfileWorkspaceState.Empty;
        }
        try
        {
            using var stream = File.OpenRead(SettingsPath);
            var dto = JsonSerializer.Deserialize<WorkspaceDto>(stream, EditorStorage.Settings)
                ?? throw new GalaxyMapLoadException("The remembered workspace file is empty.");
            if (dto.SchemaVersion != CurrentSchemaVersion)
            {
                throw new GalaxyMapLoadException(
                    $"The remembered workspace uses unsupported schema version {dto.SchemaVersion}. " +
                    "Legacy folder-based workspace entries are not migrated.");
            }
            return new ProfileWorkspaceState(NormalizeIds(dto.ProfileIds ?? []), dto.ActiveProfileId);
        }
        catch (GalaxyMapLoadException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new GalaxyMapLoadException($"Could not read remembered module profiles: {exception.Message}", exception);
        }
    }

    public void Save(IEnumerable<string> profileIds, string? activeProfileId)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        var dto = new WorkspaceDto
        {
            SchemaVersion = CurrentSchemaVersion,
            ProfileIds = NormalizeIds(profileIds),
            ActiveProfileId = string.IsNullOrWhiteSpace(activeProfileId) ? null : activeProfileId.Trim()
        };
        EditorStorage.Save(SettingsPath, dto, EditorStorage.Settings, skipUnchanged: true);
    }

    private static List<string> NormalizeIds(IEnumerable<string> ids) => ids
        .Where(id => !string.IsNullOrWhiteSpace(id))
        .Select(id => id.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private sealed class WorkspaceDto
    {
        public int SchemaVersion { get; set; }
        public List<string>? ProfileIds { get; set; }
        public string? ActiveProfileId { get; set; }
    }
}
