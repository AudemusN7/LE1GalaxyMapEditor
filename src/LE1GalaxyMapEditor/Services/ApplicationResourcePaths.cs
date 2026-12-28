using System.IO;

namespace LE1GalaxyMapEditor.Services;

/// <summary>Resource folders installed beside the executable.</summary>
public static class ApplicationResourcePaths
{
    public static string ResourceRoot { get; } =
        Path.Combine(AppContext.BaseDirectory, "resources");

    public static string DataDirectory { get; } =
        Path.Combine(ResourceRoot, "data");

    public static string TextureDirectory { get; } =
        Path.Combine(ResourceRoot, "textures");

    public static string GetDataFilePath(string fileName)
        => GetChildFilePath(DataDirectory, fileName);

    public static string GetTextureFilePath(string fileName)
        => GetChildFilePath(TextureDirectory, fileName);

    private static string GetChildFilePath(string directory, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (Path.IsPathRooted(fileName) ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            throw new ArgumentException("A resource name must be a single file name.", nameof(fileName));
        }

        return Path.Combine(directory, fileName);
    }
}
