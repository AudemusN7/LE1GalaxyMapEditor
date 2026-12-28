using System.IO;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Rendering;

namespace LE1GalaxyMapEditor.Services;

/// <summary>
/// Resolves the texture names used by the galaxy-map CSV and decodes the game
/// textures without applying any source alpha channel.
/// </summary>
public sealed class GalaxyMapTextureService
{
    public const string GalaxyTextureReference = "BIOA_GalaxyMap_T.galaxy";
    public const string SystemTextureReference = "BIOA_GLO_00_A_Opening_FlyBy_T.stars01";
    private const int MaximumCachedTextures = 6;
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"];
    internal static string ImageFilter { get; } = CreateImageFilter();

    private static string CreateImageFilter()
    {
        var patterns = string.Join(";", ImageExtensions.Select(ext => "*" + ext));
        return $"Image files ({patterns})|{patterns}|All files (*.*)|*.*";
    }

    private readonly Action<string, TimeSpan>? _decodeObserver;
    private readonly Dictionary<string, CacheEntry> _cache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _leastRecentlyUsed = [];
    private readonly object _cacheLock = new();
    private readonly PccGalaxyMapTextureService _packageTextures = new();
    private readonly PreviewTextureCache _packageDataCache = new(128 * 1024 * 1024);

    public GalaxyMapTextureService()
    {
    }

    internal GalaxyMapTextureService(Action<string, TimeSpan> decodeObserver)
    {
        _decodeObserver = decodeObserver ?? throw new ArgumentNullException(nameof(decodeObserver));
    }

    public BitmapSource? GetGalaxyTexture() => GetPackageTexture([], GalaxyTextureReference);

    public BitmapSource? GetSystemTexture() => GetPackageTexture([], SystemTextureReference);

    public BitmapSource? GetClusterTexture(string? backgroundReference)
        => GetPackageTexture([], backgroundReference);

    public BitmapSource? GetModuleClusterTexture(GalaxyMapModule module, int clusterRowId)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (module.FolderPath is null ||
            !module.ClusterTextureLinks.TryGetValue(clusterRowId, out var relativePath))
        {
            return null;
        }

        var fullPath = ResolveModuleTexturePath(module, relativePath);
        return fullPath is null ? null : LoadFileTexture(fullPath);
    }

    public BitmapSource? GetPackageTexture(
        IEnumerable<GalaxyMapModule> modules,
        string? inMemoryReference)
    {
        var moduleList = modules.ToArray();
        var resolved = _packageTextures.Resolve(moduleList, inMemoryReference);
        if (resolved is null)
        {
            return null;
        }
        var cacheKey = PackageCacheKey(resolved);
        return LoadCachedBitmap(cacheKey, () =>
        {
            var started = Stopwatch.GetTimestamp();
            if (!_packageTextures.DecodePixels([resolved]).TryGetValue(resolved, out var pixels))
                return null;

            // Bgr32 ignores the alpha byte, matching the opaque galaxy map.
            var image = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96,
                PixelFormats.Bgr32, null, pixels.Bgra, checked(pixels.Width * 4));
            image.Freeze();
            _decodeObserver?.Invoke(cacheKey, Stopwatch.GetElapsedTime(started));
            return image;
        });
    }

    public PackageTextureData? GetPreviewTextureData(
        IEnumerable<GalaxyMapModule> modules,
        string? inMemoryReference)
        => string.IsNullOrWhiteSpace(inMemoryReference) ? null :
            GetPreviewTextureData(modules, [inMemoryReference]).GetValueOrDefault(inMemoryReference.Trim());

    public IReadOnlyDictionary<string, PackageTextureData> GetPreviewTextureData(
        IEnumerable<GalaxyMapModule> modules,
        IEnumerable<string> inMemoryReferences)
        => GetMaterialTextures(modules, inMemoryReferences, preferMips: false);

    public IReadOnlyDictionary<string, PackageTextureData> GetMaterialTextures(
        IEnumerable<GalaxyMapModule> modules,
        IEnumerable<string> inMemoryReferences,
        bool preferMips = true)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(inMemoryReferences);
        var moduleList = modules.ToArray();
        var references = inMemoryReferences
            .Where(reference => !string.IsNullOrWhiteSpace(reference))
            .Select(reference => reference.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var result = new Dictionary<string, PackageTextureData>(StringComparer.OrdinalIgnoreCase);
        var missing = new Dictionary<PackageTextureReference, List<string>>();
        foreach (var reference in references)
        {
            var texture = _packageTextures.Resolve(moduleList, reference);
            if (texture is null)
                continue;
            var cacheKey = GetKey(texture);
            if (_packageDataCache.Find(cacheKey) is { } cached)
            {
                result[reference] = cached;
                continue;
            }
            if (!missing.TryGetValue(texture, out var aliases))
                missing[texture] = aliases = [];
            aliases.Add(reference);
        }

        if (missing.Count == 0)
            return result;

        foreach (var (texture, pixels) in _packageTextures.DecodePixels(missing.Keys, preferMips))
        {
            var data = new PackageTextureData(GetKey(texture), pixels.Bgra, pixels.Width, pixels.Height, pixels.Mips);
            // A request can exceed the cache budget or have several aliases per export.
            _packageDataCache.Store(data);
            foreach (var reference in missing[texture])
                result[reference] = data;
        }
        return result;

        string GetKey(PackageTextureReference texture) =>
            (preferMips ? "material:" : "bgra:") + PackageCacheKey(texture);
    }

    public IReadOnlyList<PackageTextureReference> GetPlanetPackageTextureOptions(
        IEnumerable<GalaxyMapModule> modules,
        IEnumerable<string> referencedPlanetTextures)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(referencedPlanetTextures);
        var moduleList = modules.ToArray();
        var referencedPaths = referencedPlanetTextures
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var customResourcePackages = moduleList
            .Where(module => !module.IsBaseGame)
            .SelectMany(module => module.ResourcePackagePaths)
            .Select(Path.GetFullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return _packageTextures.Enumerate(moduleList)
            .Where(texture => PlanetAppearanceSchema.IsSelectablePlanetTextureObject(
                texture.BaseObjectName,
                customResourcePackages.Contains(texture.PackagePath),
                referencedPaths.Contains(texture.InMemoryPath)))
            .ToArray();
    }

    public IReadOnlyList<string> PackageTextureDiagnostics => _packageTextures.Diagnostics;

    private static string PackageCacheKey(PackageTextureReference texture)
        => $"pcc:{texture.PackagePath}:{texture.ExportUIndex}:{texture.Fingerprint.Sha256}";

    public BitmapSource? LoadTextureBytes(string cacheKey, byte[] contents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);
        ArgumentNullException.ThrowIfNull(contents);
        return LoadCached($"memory:{cacheKey}", () => new MemoryStream(contents, writable: false));
    }

    internal bool CanDecodeImageBytes(byte[] contents)
    {
        ArgumentNullException.ThrowIfNull(contents);
        return DecodeTexture(
            () => new MemoryStream(contents, writable: false),
            observerKey: null) is not null;
    }

    internal static bool IsSupportedImagePath(string path)
        => !string.IsNullOrWhiteSpace(path) &&
           ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static string? ResolveModuleTexturePath(GalaxyMapModule module, string relativePath)
    {
        if (module.FolderPath is null || string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            return null;
        }

        var root = Path.GetFullPath(module.FolderPath);
        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        return fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? fullPath
            : null;
    }

    private BitmapSource? LoadFileTexture(string fullPath)
    {
        try
        {
            var file = new FileInfo(fullPath);
            if (!file.Exists)
            {
                return null;
            }

            // The fingerprint prevents a committed replacement texture at the
            // same path from being hidden behind a stale cache entry.
            var cacheKey = $"file:{file.FullName}:{file.Length}:{file.LastWriteTimeUtc.Ticks}";
            return LoadCached(cacheKey, () => OpenSharedRead(file.FullName));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private BitmapSource? LoadCached(string cacheKey, Func<Stream?> openStream)
        => LoadCachedBitmap(cacheKey, () => DecodeTexture(openStream, cacheKey));

    private BitmapSource? LoadCachedBitmap(string cacheKey, Func<BitmapSource?> decode)
    {
        lock (_cacheLock)
        {
            if (TryGetCached(cacheKey, out var cached))
            {
                return cached;
            }
        }

        var texture = decode();
        if (texture is null)
        {
            return null;
        }

        lock (_cacheLock)
        {
            // Another caller may have completed the same decode while this one
            // was outside the lock. Prefer the established cached instance.
            if (TryGetCached(cacheKey, out var cached))
            {
                return cached;
            }

            var node = _leastRecentlyUsed.AddFirst(cacheKey);
            _cache[cacheKey] = new CacheEntry(texture, node);
            while (_cache.Count > MaximumCachedTextures && _leastRecentlyUsed.Last is { } oldest)
            {
                _leastRecentlyUsed.RemoveLast();
                _cache.Remove(oldest.Value);
            }
        }

        return texture;
    }

    private BitmapSource? DecodeTexture(Func<Stream?> openStream, string? observerKey)
    {
        var decodeClock = Stopwatch.StartNew();
        try
        {
            using var stream = openStream();
            if (stream is null)
            {
                return null;
            }

            var decoded = BitmapFrame.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            // Bgr32 deliberately has no alpha channel. WPF retains the original
            // hidden RGB bytes while treating every pixel as fully opaque.
            var texture = new FormatConvertedBitmap(decoded, PixelFormats.Bgr32, null, 0);
            texture.Freeze();
            decodeClock.Stop();
            if (observerKey is not null)
            {
                _decodeObserver?.Invoke(observerKey, decodeClock.Elapsed);
            }
            return texture;
        }
        catch (Exception exception) when (exception is IOException
                                           or UnauthorizedAccessException
                                           or FileFormatException
                                           or NotSupportedException
                                           or InvalidOperationException
                                           or ArgumentException)
        {
            return null;
        }
    }

    private bool TryGetCached(string cacheKey, out BitmapSource? texture)
    {
        if (!_cache.TryGetValue(cacheKey, out var entry))
        {
            texture = null;
            return false;
        }

        _leastRecentlyUsed.Remove(entry.Node);
        _leastRecentlyUsed.AddFirst(entry.Node);
        texture = entry.Texture;
        return true;
    }

    private static FileStream OpenSharedRead(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private sealed record CacheEntry(BitmapSource Texture, LinkedListNode<string> Node);
}

public sealed record PackageTextureData(
    string CacheKey, byte[] Contents, int BgraWidth = 0, int BgraHeight = 0, PlanetMipChain? NativeMips = null)
{
    public long ByteCount => NativeMips?.ByteCount ?? Contents.LongLength;
    public PlanetPreviewTextureSource ToPreviewSource() => new(CacheKey, Contents, BgraWidth, BgraHeight, NativeMips);
}

/// <summary>Byte-budgeted preview cache shared between warm-up and the designer.</summary>
internal sealed class PreviewTextureCache(long budget)
{
    private readonly Dictionary<string, LinkedListNode<PackageTextureData>> _entries =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<PackageTextureData> _recent = [];
    private long _bytes;

    public PackageTextureData? Find(string key)
    {
        lock (_entries)
        {
            if (!_entries.TryGetValue(key, out var node))
                return null;
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value;
        }
    }

    public void Store(PackageTextureData texture)
    {
        var length = texture.ByteCount;
        if (length > budget)
            return;
        lock (_entries)
        {
            if (_entries.ContainsKey(texture.CacheKey))
                return;
            while (_bytes + length > budget && _recent.Last is { } oldest)
            {
                _recent.RemoveLast();
                _entries.Remove(oldest.Value.CacheKey);
                _bytes -= oldest.Value.ByteCount;
            }
            _entries.Add(texture.CacheKey, _recent.AddFirst(texture));
            _bytes += length;
        }
    }
}
