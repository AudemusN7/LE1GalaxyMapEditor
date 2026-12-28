using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LE1GalaxyMapEditor.Services;

internal static class EditorStorage
{
    internal static string PathFor(string name, string? customPath = null) =>
        string.IsNullOrWhiteSpace(customPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LE1GalaxyMapEditor", name)
            : Path.GetFullPath(customPath);

    internal static readonly JsonSerializerOptions Settings = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    // Existing module documents use enum names, while basegame.json stores a numeric locale.
    internal static readonly JsonSerializerOptions Modules = new(Settings)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    internal static void Save<T>(string path, T data, JsonSerializerOptions options, bool skipUnchanged = false)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data, options) + "\r\n");
        if (skipUnchanged && File.Exists(path) && bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path))) return;
        AtomicFileWriter.Write(path, bytes);
    }
}
