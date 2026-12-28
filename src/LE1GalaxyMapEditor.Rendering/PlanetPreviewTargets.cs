using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;

namespace LE1GalaxyMapEditor.Rendering;

/// <summary>Owns the complete viewport surface set. A resize leaves shaders and uploaded textures intact.</summary>
internal sealed class PlanetPreviewTargets : IDisposable
{
    private const Format Hdr = Format.R16G16B16A16_Float;
    private const Format Bgra = Format.B8G8R8A8_UNorm;
    private readonly Stack<IDisposable> _resources = new();
    private readonly Texture2D _scene;
    private readonly Texture2D _resolved;
    private readonly Texture2D _output;

    public int Width { get; }
    public int Height { get; }
    public int BloomWidth { get; }
    public int BloomHeight { get; }
    public int SampleCount { get; }
    public RenderTargetView Scene { get; }
    public DepthStencilView Depth { get; }
    public ShaderResourceView DepthView { get; }
    public RenderTargetView? ResolvedDepth { get; }
    public ShaderResourceView CoronaDepth { get; }
    public ShaderResourceView SceneView { get; }
    public RenderTargetView Bloom { get; }
    public ShaderResourceView BloomView { get; }
    public RenderTargetView Scratch { get; }
    public ShaderResourceView ScratchView { get; }
    public RenderTargetView Output { get; }
    public Texture2D Staging { get; }

    public PlanetPreviewTargets(Device device, int width, int height, bool hardware)
    {
        Width = width;
        Height = height;
        // The measured LE1 halo is a single sigma ~= 6.86 px Gaussian at 1080p.
        // A separable, quarter-resolution blur gives sigma ~= 6.55 px.
        BloomWidth = Math.Max(1, (width + 3) / 4);
        BloomHeight = Math.Max(1, (height + 3) / 4);
        SampleCount = ChooseSampleCount(device, width, height, hardware);

        try
        {
            var colour = BindFlags.RenderTarget | BindFlags.ShaderResource;
            _scene = Surface(Hdr, SampleCount == 1 ? colour : BindFlags.RenderTarget, SampleCount);
            Scene = Own(new RenderTargetView(device, _scene));
            var depth = Surface(Format.R32_Typeless, BindFlags.DepthStencil | BindFlags.ShaderResource, SampleCount);
            Depth = Own(new DepthStencilView(device, depth, new DepthStencilViewDescription
            {
                Format = Format.D32_Float,
                Dimension = SampleCount == 1 ? DepthStencilViewDimension.Texture2D : DepthStencilViewDimension.Texture2DMultisampled
            }));
            DepthView = Own(new ShaderResourceView(device, depth, new ShaderResourceViewDescription
            {
                Format = Format.R32_Float,
                Dimension = SampleCount == 1 ? SharpDX.Direct3D.ShaderResourceViewDimension.Texture2D :
                    SharpDX.Direct3D.ShaderResourceViewDimension.Texture2DMultisampled,
                Texture2D = new ShaderResourceViewDescription.Texture2DResource { MipLevels = 1 }
            }));
            if (SampleCount > 1)
            {
                var resolvedDepth = Surface(Format.R32_Float, colour);
                ResolvedDepth = Own(new RenderTargetView(device, resolvedDepth));
                CoronaDepth = Own(new ShaderResourceView(device, resolvedDepth));
            }
            else CoronaDepth = DepthView;
            _resolved = SampleCount == 1 ? _scene : Surface(Hdr, BindFlags.ShaderResource);
            SceneView = Own(new ShaderResourceView(device, _resolved));
            var bloom = Surface(Hdr, colour, small: true);
            Bloom = Own(new RenderTargetView(device, bloom));
            BloomView = Own(new ShaderResourceView(device, bloom));
            var scratch = Surface(Hdr, colour, small: true);
            Scratch = Own(new RenderTargetView(device, scratch));
            ScratchView = Own(new ShaderResourceView(device, scratch));
            _output = Surface(Bgra, BindFlags.RenderTarget);
            Output = Own(new RenderTargetView(device, _output));
            Staging = Surface(Bgra, BindFlags.None);
        }
        catch
        {
            Dispose();
            throw;
        }

        Texture2D Surface(Format format, BindFlags bind, int samples = 1, bool small = false) =>
            Own(new Texture2D(device, new Texture2DDescription
            {
                Width = small ? BloomWidth : Width,
                Height = small ? BloomHeight : Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = format,
                SampleDescription = new SampleDescription(samples, 0),
                BindFlags = bind,
                Usage = bind == BindFlags.None ? ResourceUsage.Staging : ResourceUsage.Default,
                CpuAccessFlags = bind == BindFlags.None ? CpuAccessFlags.Read : CpuAccessFlags.None
            }));
    }

    private T Own<T>(T item) where T : IDisposable
    {
        _resources.Push(item);
        return item;
    }

    private static int ChooseSampleCount(Device device, int width, int height, bool hardware)
    {
        if (!hardware || (device.CheckFormatSupport(Hdr) & FormatSupport.MultisampleResolve) == 0)
            return 1;

        // Avoid excessive VRAM on very large high-DPI displays. Only the multisampled
        // scene/depth pair costs 12 extra bytes per pixel per sample.
        for (var samples = 4; samples >= 2; samples /= 2)
        {
            if ((long)width * height * 12 * samples <= 128L * 1024 * 1024 &&
                device.CheckMultisampleQualityLevels(Hdr, samples) > 0 &&
                device.CheckMultisampleQualityLevels(Format.D32_Float, samples) > 0)
                return samples;
        }
        return 1;
    }

    public void Resolve(DeviceContext context)
    {
        if (SampleCount == 1) return;
        context.OutputMerger.SetTargets((DepthStencilView?)null, (RenderTargetView?)null);
        context.ResolveSubresource(_scene, 0, _resolved, 0, Hdr);
    }

    public void CopyToStaging(DeviceContext context) => context.CopyResource(_output, Staging);

    public void Dispose()
    {
        while (_resources.TryPop(out var item)) item.Dispose();
    }
}
