using System.IO;
using System.Text.Json;
using LE1GalaxyMapEditor.Models;
using LegendaryExplorerCore.Packages;

namespace LE1GalaxyMapEditor.Services;

/// <summary>Persists presentation-only settings for the built-in read-only layer.</summary>
public sealed class BaseGameSettingsStore
{
    public BaseGameSettingsStore(string? settingsPath = null)
    {
        SettingsPath = EditorStorage.PathFor("basegame.json", settingsPath);
    }

    public string SettingsPath { get; }

    public MELocalization LoadLocale()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return MELocalization.INT;
            }

            var settings = JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(SettingsPath), EditorStorage.Settings);
            return settings is not null && GalaxyMapModule.SupportedTlkLocales.Contains(settings.TlkLocale)
                ? settings.TlkLocale
                : MELocalization.INT;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return MELocalization.INT;
        }
    }

    public void SaveLocale(MELocalization locale)
    {
        if (!GalaxyMapModule.SupportedTlkLocales.Contains(locale))
        {
            throw new ArgumentOutOfRangeException(nameof(locale), "The BASEGAME TLK locale is not supported.");
        }

        EditorStorage.Save(SettingsPath, new SettingsDto { TlkLocale = locale }, EditorStorage.Settings);
    }

    private sealed class SettingsDto
    {
        public MELocalization TlkLocale { get; set; } = MELocalization.INT;
    }
}
