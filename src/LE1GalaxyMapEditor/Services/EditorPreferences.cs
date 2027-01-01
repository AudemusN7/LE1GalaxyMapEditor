using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Services;

/// <summary>Presentation preferences, separate from module profiles and edit history.</summary>
internal sealed record EditorPreferences
{
    public bool Relays { get; init; } = true;
    public bool Surfaces { get; init; } = true;
    public bool Grid { get; init; }
    public bool Animate { get; init; } = SystemParameters.ClientAreaAnimation;
    public bool TargetingLines { get; init; } = true;
    public bool Names { get; init; } = true;
    public DesignerPreferences Designer { get; init; } = new();
}

internal sealed record DesignerPreferences
{
    public bool Lighting { get; init; } = true;
    public bool PostProcessing { get; init; } = true;
    public bool Corona { get; init; } = true;
    public bool Stars { get; init; } = true;
    public bool SmoothAnimation { get; init; } = true;
    public bool Paused { get; init; }
    public double CloudSpeed { get; init; } = 1;
    public bool KeepTextures { get; init; }
    public int Strength { get; init; } = 100;

    public void Apply(PlanetDesignerViewModel model)
    {
        model.ShowLighting = Lighting;
        model.ShowPostProcessing = PostProcessing;
        model.ShowCorona = Corona;
        model.ShowStars = Stars;
        model.PerformanceMode = SmoothAnimation;
        model.CloudSpeed = double.IsFinite(CloudSpeed) ? Math.Clamp(CloudSpeed, 0, 20) : 1;
        model.PreserveTextures = KeepTextures;
        model.RandomisationStrength = Strength;
    }

    public static DesignerPreferences Capture(PlanetDesignerViewModel model, bool paused) => new()
    {
        Lighting = model.ShowLighting, PostProcessing = model.ShowPostProcessing,
        Stars = model.ShowStars, Corona = model.ShowCorona, SmoothAnimation = model.PerformanceMode,
        Paused = paused, CloudSpeed = model.CloudSpeed,
        KeepTextures = model.PreserveTextures, Strength = model.RandomisationStrength
    };
}

internal sealed class EditorPreferencesStore(string? path = null)
{
    private readonly string _path = path ?? EditorStorage.PathFor("preferences.json");

    internal EditorPreferences Load()
    {
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<EditorPreferences>(File.ReadAllText(_path), EditorStorage.Settings) is { } value)
                return value.Designer is null ? value with { Designer = new() } : value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning("Using the default editor preferences: {0}", error.Message);
        }
        return new();
    }

    internal void Save(EditorPreferences value)
    {
        try { AtomicFileWriter.Write(_path, JsonSerializer.SerializeToUtf8Bytes(value, EditorStorage.Settings)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not save editor preferences: {0}", error.Message);
        }
    }
}
