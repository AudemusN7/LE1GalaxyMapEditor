using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Presentation;

/// <summary>
/// The system map consumes frozen miniatures of the effective rows. Only detached
/// materials and resource registrations cross to the rendering worker. A late
/// result can never be applied to a replacement scene, even with identical IDs.
/// </summary>
internal sealed class SystemSurfacePreview
{
    private const int Size = 160;
    private const int CacheLimit = 48;
    private readonly Dictionary<GalaxyMapRowKey, CachedSurface> _cache = [];
    private readonly SemaphoreSlim _worker = new(1);

    private sealed record Request(GalaxyMapRowKey Key, PlanetAppearance Appearance, PlanetRenderMaterial Material)
    {
        public string[] References { get; } = Material.TextureReferences();
    }

    internal sealed record CachedSurface(
        PlanetAppearance Appearance, string[] Sources, BitmapSource Marker, BitmapSource? Horizon);

    internal async Task<Dictionary<GalaxyMapRowKey, CachedSurface>?> PrepareAsync(
        MainViewModel editor, SystemViewModel? scene, CancellationToken token)
    {
        if (scene is null || editor.Workspace is null) return null;
        try
        {
            var requests = new List<Request>();
            foreach (var node in scene.Planets)
            {
                if (node.Model is not Planet planet || !PlanetAppearanceCodec.IsAppearanceCapable(planet)) continue;
                var appearance = PlanetAppearanceCodec.Decode(planet);
                requests.Add(new(planet.Key, appearance, PlanetAppearanceCodec.ToRenderMaterial(appearance)));
            }
            if (requests.Count == 0) return null;
            await _worker.WaitAsync(token);
            try
            {
                var textures = await editor.ResolvePlanetPreviewTexturesAsync(
                    requests.SelectMany(item => item.References).Append(PlanetRenderMaterial.CoronaReference));
                return await Task.Run(() => Render(requests, textures, token), token);
            }
            finally
            {
                _worker.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            // No preview device or missing game assets. Keep the map symbols usable.
            Trace.TraceWarning("System surface preview unavailable: {0}", error);
            return null;
        }
    }

    internal static void Present(SystemViewModel? previous, SystemViewModel? current,
        Dictionary<GalaxyMapRowKey, CachedSurface>? images)
    {
        if (previous is not null && !ReferenceEquals(previous.Planets, current?.Planets))
        {
            foreach (var node in previous.Planets) node.PlanetThumbnail = node.HorizonPreview = null;
        }
        if (current is null) return;
        foreach (var node in current.Planets)
        {
            var rendered = images?.GetValueOrDefault(node.Item.Key);
            node.PlanetThumbnail = rendered?.Marker;
            node.HorizonPreview = rendered?.Horizon;
        }
    }

    private Dictionary<GalaxyMapRowKey, CachedSurface> Render(
        List<Request> requests, IReadOnlyDictionary<string, PlanetPreviewTextureSource> textures,
        CancellationToken token)
    {
        var images = new Dictionary<GalaxyMapRowKey, CachedSurface>();
        var pending = new List<(Request Request, string[] Sources)>();
        var corona = textures.GetValueOrDefault(PlanetRenderMaterial.CoronaReference);
        foreach (var request in requests)
        {
            token.ThrowIfCancellationRequested();
            // No convincing but unrelated substitutes for a missing sampler.
            if (!request.References.All(textures.ContainsKey)) continue;
            var sources = request.References.Select(name => textures[name].CacheKey)
                .Append(corona?.CacheKey ?? string.Empty).ToArray();
            if (_cache.TryGetValue(request.Key, out var previous) &&
                sources.SequenceEqual(previous.Sources) &&
                PlanetAppearanceCodec.VisualsEqual(previous.Appearance, request.Appearance))
                images[request.Key] = previous;
            else
                pending.Add((request, sources));
        }
        if (pending.Count == 0) return images;

        // Render both sizes in batches. One device, one set of textures and one
        // resize per system, with no extra GPU work when clicking between rows.
        using var renderer = new PlanetPreviewRenderer(Size, Size,
            materialTextureResolver: name => textures.GetValueOrDefault(name));
        foreach (var (request, sources) in pending)
        {
            token.ThrowIfCancellationRequested();
            var marker = Freeze(renderer.RenderThumbnail(request.Material), PixelFormats.Pbgra32);
            if (marker is null) continue;
            images[request.Key] = new(request.Appearance, sources, marker, null);
        }
        if (corona is not null)
        {
            renderer.Resize(256, 144);
            foreach (var (request, _) in pending)
            {
                token.ThrowIfCancellationRequested();
                if (!images.TryGetValue(request.Key, out var image)) continue;
                var horizon = Freeze(renderer.RenderTemplate(request.Material), PixelFormats.Bgr32);
                images[request.Key] = image with { Horizon = horizon };
            }
        }
        foreach (var (request, _) in pending)
        {
            if (!images.TryGetValue(request.Key, out var image)) continue;
            if (_cache.Count == CacheLimit) _cache.Remove(_cache.Keys.First());
            _cache[request.Key] = image;
        }
        return images;
    }

    internal static BitmapSource? Freeze(PlanetPreviewFrame frame, PixelFormat format)
    {
        if (frame.MissingTextures.Count > 0) return null;
        var image = BitmapSource.Create(frame.Width, frame.Height, 96, 96,
            format, null, frame.BgraPixels, frame.Width * 4);
        image.Freeze();
        return image;
    }
}
