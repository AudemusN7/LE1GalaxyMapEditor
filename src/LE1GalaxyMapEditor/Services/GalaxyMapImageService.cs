using System.Text.Json;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Models;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;

namespace LE1GalaxyMapEditor.Services;

internal sealed record DescriptionImage(BitmapSource Bitmap, string Resource, string Package);

internal sealed record MapImageChoice(int Index, string Resource, string Source, IReadOnlyList<string> Packages);

/// <summary>The inspector and browser resolve the same winning UI row for each ImageIndex.</summary>
internal sealed class GalaxyMapImageService
{
    private const string Table = "Images_GalaxyMapImages";
    private readonly SemaphoreSlim _reader = new(1);
    private readonly Dictionary<string, (Stamp Stamp, Dictionary<int, string> Rows)> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(Stamp, string), DescriptionImage> _images = new();
    private readonly Dictionary<(Stamp, string), DescriptionImage> _thumbnails = new();
    private GalaxyMapModule[] _modules = [];
    private SortedDictionary<int, MapImageChoice>? _catalog;

    private readonly record struct Stamp(string Path, long Length, DateTime Modified)
    {
        public static Stamp Read(string path)
        {
            var file = new FileInfo(path);
            return new(file.FullName, file.Length, file.LastWriteTimeUtc);
        }
    }

    // Partial package loads and the caches share a single worker. Never keep a PCC open while browsing.
    private async Task<T> ReadAsync<T>(Func<T> read, CancellationToken token)
    {
        await _reader.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(read, token).ConfigureAwait(false); }
        finally { _reader.Release(); }
    }

    public Task<MapImageChoice[]> BrowseAsync(IReadOnlyList<GalaxyMapModule> modules, CancellationToken token) =>
        ReadAsync(() => Catalog(modules, token, refresh: true).Values.ToArray(), token);

    public Task<DescriptionImage?> LoadThumbnailAsync(MapImageChoice choice, CancellationToken token) =>
        ReadAsync(() => Load(choice, true, token), token);

    public Task<DescriptionImage?> LoadAsync(int index, IReadOnlyList<GalaxyMapModule> modules, CancellationToken token) =>
        index < 0 ? Task.FromResult<DescriptionImage?>(null) : ReadAsync(() =>
            Catalog(modules, token).TryGetValue(index, out var choice) ? Load(choice, false, token) : null, token);

    private DescriptionImage? Load(MapImageChoice choice, bool thumbnail, CancellationToken token)
    {
        var cache = thumbnail ? _thumbnails : _images;
        foreach (var candidate in choice.Packages)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(candidate)) continue;
            var stamp = Stamp.Read(candidate);
            var key = (stamp, choice.Resource);
            if (cache.TryGetValue(key, out var cached)) return cached;
            var image = ReadImage(stamp.Path, choice.Resource, thumbnail ? 256 : 768);
            if (image is null) continue;
            if (cache.Count >= (thumbnail ? 80 : 20)) cache.Remove(cache.Keys.First());
            return cache[key] = image;
        }
        return null;
    }

    private SortedDictionary<int, MapImageChoice> Catalog(IReadOnlyList<GalaxyMapModule> modules,
        CancellationToken token, bool refresh = false)
    {
        if (!refresh && _catalog is not null && modules.SequenceEqual(_modules)) return _catalog;
        var sources = modules.OrderByDescending(m => m.LoadOrder).ToArray();
        var resources = sources.SelectMany(m => m.ResourcePackagePaths.Append(m.GalaxyMapPackagePath))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        IReadOnlyDictionary<string, string> installed = new Dictionary<string, string>();
        var tables = new List<(int Priority, string Tag, string Path)>();
        foreach (var module in sources)
        {
            foreach (string path in module.ResourcePackagePaths.Append(module.GalaxyMapPackagePath).OfType<string>())
                tables.Add((module.LoadOrder, module.Tag, path));
        }

        // Include installed DLC even when its galaxy-map module isn't open. A workspace
        // module may also live outside the game, with its own AutoLoad and merge files.
        var roots = sources.Select(m => m.DlcRootPath).OfType<string>().ToList();
        if (LE1Directory.CookedPCPath is { Length: > 0 })
        {
            try
            {
                installed = MELoadedFiles.GetFilesLoadedInGame(MEGame.LE1);
                roots.AddRange(MELoadedDLC.GetEnabledDLCFolders(MEGame.LE1));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Trace.TraceWarning("Falling back to the base UI packages: {0}", error.Message);
            }
        }
        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var ini = new AutoloadIni(Path.Combine(root, "AutoLoad.ini"));
                string folder = Path.Combine(root, "CookedPCConsole");
                if (!Directory.Exists(folder)) continue;
                foreach (string name in ini.Bio2DAs.Concat(MergePackages(folder)))
                {
                    string file = name.Trim();
                    if (file.EndsWith(".pcc", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
                    if (ValidPackage(file)) tables.Add((ini.ModMount, Path.GetFileName(root), Path.Combine(folder, file + ".pcc")));
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Trace.TraceWarning("Could not read map image registrations in {0}: {1}", root, error.Message);
            }
        }

        IEnumerable<string> Packages(string file)
        {
            foreach (var source in sources)
                if (source.FolderPath is { } folder) yield return Path.Combine(folder, file);
            if (installed.TryGetValue(file, out var path)) yield return path;
            else if (LE1Directory.CookedPCPath is { Length: > 0 } root) yield return Path.Combine(root, file);
        }
        foreach (string file in new[] { "SFXGame.pcc", "BIOG_2DA_UNC_UI_X.pcc" })
            foreach (string path in Packages(file)) tables.Add((-1, "BASEGAME", path));

        var catalog = new SortedDictionary<int, MapImageChoice>();
        var candidates = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, tag, path) in tables.OrderByDescending(t => t.Priority).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path)) continue;
            Dictionary<int, string> rows;
            try { rows = ReadTable(Stamp.Read(path)); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Trace.TraceWarning("Could not read map image table in {0}: {1}", path, error.Message);
                continue;
            }
            foreach (var (index, mapped) in rows)
            {
                if (index < 0 || catalog.ContainsKey(index)) continue;
                string resource = mapped;
                // LE1 folds the original UNC artwork into the main movie package.
                if (index == 300 && resource.Equals("GUI_SF_DLC_GalaxyMap.galMap300", StringComparison.OrdinalIgnoreCase)
                    && !Packages("GUI_SF_DLC_GalaxyMap.pcc").Any(File.Exists))
                    resource = "GUI_SF_GalaxyMap.galMap300";
                int dot = resource.IndexOf('.');
                string[] paths = [];
                if (dot > 0 && ValidPackage(resource[..dot]))
                {
                    string file = resource[..dot] + ".pcc";
                    if (candidates.TryGetValue(file, out var known)) paths = known;
                    else
                        candidates[file] = paths = resources.Where(p => Path.GetFileName(p).Equals(file, StringComparison.OrdinalIgnoreCase))
                            .Concat(Packages(file)).Concat(resources).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray();
                }
                // Reserve the index even if the winning resource is missing. Never substitute older artwork.
                catalog.Add(index, new(index, resource, tag, paths));
            }
        }
        _modules = modules.ToArray();
        return _catalog = catalog;
    }

    private static bool ValidPackage(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private sealed record Merge(string? MergePackageFile, string[]? MergeTables);

    private static IEnumerable<string> MergePackages(string folder)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip
        };
        foreach (string path in Directory.EnumerateFiles(folder, "*.m3da"))
        {
            Merge[]? merges;
            try { merges = JsonSerializer.Deserialize<Merge[]>(File.ReadAllText(path), options); }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Could not read {0}: {1}", path, error.Message);
                continue;
            }
            foreach (var merge in merges ?? [])
                if (merge?.MergePackageFile is { } name && merge.MergeTables?.Any(t =>
                    t?.Split('.').Last().StartsWith(Table, StringComparison.OrdinalIgnoreCase) == true) == true)
                    yield return name;
        }
    }

    private Dictionary<int, string> ReadTable(Stamp stamp)
    {
        if (_tables.TryGetValue(stamp.Path, out var cached) && stamp == cached.Stamp) return cached.Rows;
        static bool IsTable(ExportEntry e) => e.ClassName == "Bio2DANumberedRows" &&
            (e.ObjectName.Name.Equals(Table, StringComparison.OrdinalIgnoreCase) ||
             e.ObjectName.Name.StartsWith(Table + "_part", StringComparison.OrdinalIgnoreCase));

        var rows = new Dictionary<int, string>();
        using var file = MEPackageHandler.UnsafePartialLoad(stamp.Path, IsTable);
        if (file.Game != MEGame.LE1) return rows;
        foreach (var export in file.Exports.Where(IsTable))
        {
            var binary = export.GetBinaryData<Bio2DABinary>();
            int column = binary.ColumnNames.FindIndex(n => n.Instanced.Equals("imageResource", StringComparison.OrdinalIgnoreCase));
            var ids = export.GetProperty<ArrayProperty<IntProperty>>("m_lstRowNumbers");
            if (ids is null || column < 0) continue;
            foreach (var (cell, value) in binary.Cells)
            {
                if (cell < 0 || cell % binary.ColumnNames.Count != column || value.Type != Bio2DACell.Bio2DADataType.TYPE_NAME) continue;
                int row = cell / binary.ColumnNames.Count;
                if (row < ids.Count) rows[ids[row].Value] = value.NameValue.Instanced;
            }
        }
        _tables[stamp.Path] = (stamp, rows);
        return rows;
    }

    private static DescriptionImage? ReadImage(string path, string resource, int width)
    {
        static bool Matches(ExportEntry e, string resource) =>
            e.MemoryFullPath.Equals(resource, StringComparison.OrdinalIgnoreCase) ||
            e.InstancedFullPath.Equals(resource, StringComparison.OrdinalIgnoreCase);
        int textureIndex;
        using (var file = MEPackageHandler.UnsafePartialLoad(path, e => e.ClassName == "GFxMovieInfo" && Matches(e, resource)))
        {
            if (file.Game != MEGame.LE1) return null;
            var movie = file.Exports.FirstOrDefault(e => e.ClassName == "GFxMovieInfo" && Matches(e, resource));
            var references = movie?.GetProperty<ArrayProperty<ObjectProperty>>("References");
            var textures = references?.Where(r => r.Value > 0 && file.GetUExport(r.Value).ClassName == "Texture2D")
                .Select(r => r.Value).Distinct().ToArray();
            if (textures is not { Length: 1 }) return null;
            textureIndex = textures[0];
        }
        using var package = MEPackageHandler.UnsafePartialLoad(path, e => e.UIndex == textureIndex);
        var texture = new Texture2D(package.GetUExport(textureIndex));
        var mip = texture.GetMipWithDimension(width, width) ?? texture.GetTopMip();
        if (mip is null) return null;
        var pixels = PlanetTextureMipReader.Decode(texture, mip, false);
        var bitmap = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgr32, null, pixels.Bgra, pixels.Width * 4);
        bitmap.Freeze();
        if (bitmap.PixelWidth > width)
        {
            double scale = (double)width / bitmap.PixelWidth;
            // Copy the reduced pixels to detach the cached thumbnail from the original full-size texture.
            var scaled = new TransformedBitmap(bitmap, new ScaleTransform(scale, scale));
            bitmap = new WriteableBitmap(scaled);
            bitmap.Freeze();
        }
        return new(bitmap, resource, Path.GetFileName(path));
    }
}
