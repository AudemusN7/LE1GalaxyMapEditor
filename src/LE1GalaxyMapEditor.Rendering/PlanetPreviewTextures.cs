using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;

namespace LE1GalaxyMapEditor.Rendering;

/// <summary>
/// A versioned preview image. The original BC chain takes precedence over BGRA or encoded data.
/// Encoded inputs are still supported for linked images and third-party callers.
/// </summary>
public sealed record PlanetPreviewTextureSource(
    string CacheKey, byte[] Contents, int BgraWidth = 0, int BgraHeight = 0, PlanetMipChain? NativeMips = null);

/// <summary>
/// GPU images belong to a renderer, not a material. Keep recently inspected planets
/// resident while limiting stale images when cycling through many custom resources.
/// </summary>
internal sealed class PlanetPreviewTextures : IDisposable
{
    private const long Budget = 192L * 1024 * 1024;
    private static readonly PlanetPreviewTextureSource Black = new("fallback:black", [0, 0, 0, 255], 1, 1);
    private static readonly PlanetPreviewTextureSource Flat = new("fallback:normal", [255, 128, 128, 255], 1, 1);
    private readonly Device _device;
    private readonly Func<string, PlanetPreviewTextureSource?>? _resolve;
    private readonly Dictionary<(string Key, bool Srgb), Image> _images = [];
    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private long _frame;

    public int UploadCount { get; private set; }
    public long ByteCount { get; private set; }
    public ShaderResourceView[] MaterialViews { get; } = new ShaderResourceView[7];

    public PlanetPreviewTextures(Device device, Func<string, PlanetPreviewTextureSource?>? resolve)
    {
        _device = device;
        _resolve = resolve;
    }

    public void BeginFrame(PlanetRenderMaterial material)
    {
        _frame++;
        _missing.Clear();
        MaterialViews[0] = Get(material.NormalMap, "BIOA_GXM10_T.GXM_PlanetNormal01", srgb: false);
        MaterialViews[1] = Get(material.CityEmissive, "BIOA_GXM10_T.GXM_ContinentMask02");
        MaterialViews[2] = Get(material.ContinentMask01, "BIOA_GXM10_T.GXM_ContinentMask01");
        MaterialViews[3] = Get(material.ContinentMask02, "BIOA_GXM10_T.GXM_DiffuseMask01");
        MaterialViews[4] = Get(material.ContinentTexture, "BIOA_GXM10_T.GXM_DiffuseMask01");
        MaterialViews[5] = Get(material.OceanTexture, "BIOA_GXM10_T.GXM_DiffuseMask01");
        MaterialViews[6] = Get(material.AtmosphereMaster, "BIOA_GXM10_T.GXM_Atmosphere01");
    }

    internal ShaderResourceView SkyTexture(PlanetPreviewTextureSource source) => FromSource(source, true);
    internal ShaderResourceView Unshadowed => FromSource(White, false);
    private static readonly PlanetPreviewTextureSource White = new("unshadowed", [255, 255, 255, 255], 1, 1);

    public ShaderResourceView Corona => Get(PlanetRenderMaterial.CoronaReference, PlanetRenderMaterial.CoronaReference);

    public IReadOnlyList<string> EndFrame()
    {
        while (ByteCount > Budget)
        {
            KeyValuePair<(string Key, bool Srgb), Image>? oldest = null;
            foreach (var pair in _images)
            {
                if (pair.Value.Frame < _frame &&
                    (oldest is null || pair.Value.Frame < oldest.Value.Value.Frame))
                    oldest = pair;
            }
            if (oldest is not { } stale) break;
            _images.Remove(stale.Key);
            ByteCount -= stale.Value.Bytes;
            stale.Value.Dispose();
        }
        if (_missing.Count == 0) return Array.Empty<string>();
        var names = _missing.ToArray();
        Array.Sort(names, StringComparer.OrdinalIgnoreCase);
        return names;
    }

    private ShaderResourceView Get(string name, string fallback, bool srgb = true)
    {
        if (Find(name, srgb) is { } exact) return exact;
        _missing.Add(name);
        if (name != fallback && Find(fallback, srgb) is { } resolved) return resolved;
        // Preserve unresolved references and show a neutral surface.
        return FromSource(srgb ? Black : Flat, srgb);
    }

    private ShaderResourceView? Find(string name, bool srgb) =>
        _resolve?.Invoke(name) is { } source ? FromSource(source, srgb) : null;

    private ShaderResourceView FromSource(PlanetPreviewTextureSource source, bool srgb)
    {
        if (_images.TryGetValue((source.CacheKey, srgb), out var cached))
            return cached.Use(_frame);
        if (source.NativeMips is { } mips)
            return UploadBlocks(source.CacheKey, mips, srgb);
        if (source.BgraWidth != 0 || source.BgraHeight != 0)
            return Upload(source.CacheKey, source.Contents, source.BgraWidth, source.BgraHeight, srgb);

        using var stream = new MemoryStream(source.Contents, writable: false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        var converted = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        var stride = checked(converted.PixelWidth * 4);
        var pixels = GC.AllocateUninitializedArray<byte>(checked(stride * converted.PixelHeight));
        converted.CopyPixels(pixels, stride, 0);
        return Upload(source.CacheKey, pixels, converted.PixelWidth, converted.PixelHeight, srgb);
    }

    private ShaderResourceView UploadBlocks(string key, PlanetMipChain chain, bool srgb)
    {
        var format = chain.Format switch
        {
            PlanetBlockFormat.Bc1 => srgb ? Format.BC1_UNorm_SRgb : Format.BC1_UNorm,
            PlanetBlockFormat.Bc2 => srgb ? Format.BC2_UNorm_SRgb : Format.BC2_UNorm,
            PlanetBlockFormat.Bc3 => srgb ? Format.BC3_UNorm_SRgb : Format.BC3_UNorm,
            PlanetBlockFormat.Bc5 => Format.BC5_UNorm,
            _ => throw new InvalidDataException("Unsupported planet texture format.")
        };

        // D3D copies all subresources at construction. Keep their backing
        // arrays pinned only for that call, without decoding BC5 or generating
        // replacement mips from a downscaled intermediate image.
        var pins = new GCHandle[chain.Levels.Count];
        var init = new DataRectangle[pins.Length];
        try
        {
            for (var i = 0; i < pins.Length; i++)
            {
                pins[i] = GCHandle.Alloc(chain.Levels[i], GCHandleType.Pinned);
                init[i] = new(pins[i].AddrOfPinnedObject(), chain.RowPitch(i));
            }
            using var texture = new Texture2D(_device, new Texture2DDescription
            {
                Width = chain.Width, Height = chain.Height, Format = format,
                MipLevels = init.Length, ArraySize = 1, SampleDescription = new(1, 0),
                BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable
            }, init);
            return Remember(key, srgb, new ShaderResourceView(_device, texture), chain.ByteCount);
        }
        finally
        {
            foreach (var pin in pins)
                if (pin.IsAllocated) pin.Free();
        }
    }

    private ShaderResourceView Upload(string key, byte[] pixels, int width, int height, bool srgb)
    {
        var view = TextureUpload.Bgra(_device, pixels, width, height, srgb);
        long bytes = 0;
        while (true)
        {
            bytes += (long)width * height * 4;
            if (width == 1 && height == 1) break;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
        return Remember(key, srgb, view, bytes);
    }

    private ShaderResourceView Remember(string key, bool srgb, ShaderResourceView view, long bytes)
    {
        _images.Add((key, srgb), new Image(view, bytes, _frame));
        ByteCount += bytes;
        UploadCount++;
        return view;
    }

    public void Dispose()
    {
        foreach (var image in _images.Values) image.Dispose();
        _images.Clear();
        ByteCount = 0;
    }

    private sealed class Image(ShaderResourceView view, long bytes, long frame) : IDisposable
    {
        public long Bytes { get; } = bytes;
        public long Frame { get; private set; } = frame;

        public ShaderResourceView Use(long currentFrame)
        {
            Frame = currentFrame;
            return view;
        }

        public void Dispose() => view.Dispose();
    }
}
