using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace LE1GalaxyMapEditor.Rendering;

public sealed record MapTexture(byte[] Bgra, int Width, int Height, bool Srgb, bool GenerateMipMaps = true);
public enum MapProjection { Sky, Galaxy, Cluster, System, Twinkle, SolarSystem, Sun, SunFlare, GalaxyStars, Satellite, ClusterStars }

/// <summary>Cooked LE1 pixel program and a detached material instance. The host supplies time-dependent uniforms.</summary>
public sealed record MapMaterialPass(
    MapProjection Projection, byte[] PixelProgram, MapTexture[] Textures, Action<float, float[]> WriteUniforms)
{
    public MapPostProcess? Grade { get; init; }
    public Vector4 Placement { get; init; }
    public float Exposure { get; init; } = 1;
}

/// <summary>
/// Composites the map's cooked additive materials and opaque sky in linear space. The vertex
/// adapter preserves the input registers expected by LE1's local and particle vertex factories.
/// Markers, routes and input coordinates stay in the WPF overlay.
/// </summary>
public sealed partial class MapSceneRenderer : IDisposable
{
    private const int ParticleCount = 320;
    private readonly Stack<IDisposable> _resources = new();
    private readonly Device _device;
    private readonly DeviceContext _context;
    private readonly Buffer _projection;
    private readonly Buffer _constants;
    private readonly BlendState _add;
    private readonly BlendState _particles;
    private readonly BlendState _translucent;
    private readonly SamplerState _sampler;
    private readonly SamplerState _clusterSampler;
    private Texture2D _output = null!;
    private Texture2D _staging = null!;
    private int _viewportSide;
    private readonly GalaxyGrade? _grade;
    private readonly Vector4[] _view = new Vector4[2];
    public bool HasGalaxyGrade => _grade is not null;
    private readonly float[] _values = new float[52 * 4];
    private readonly List<Pass> _passes = [];
    private sealed record Pass(MapMaterialPass Source, VertexShader Vertex, PixelShader Pixel, ShaderResourceView[] Images);

    public int Size { get; private set; }
    public bool HasSun { get; }

    public MapSceneRenderer(int side, IReadOnlyList<MapMaterialPass> materials)
    {
        HasSun = materials.Any(pass => pass.Projection == MapProjection.Sun);
        try
        {
            // An unavailable GPU leaves the static map in place. Do not run an
            // animated full-screen WARP renderer alongside the editor on the CPU.
            _device = Own(new Device(DriverType.Hardware, DeviceCreationFlags.BgraSupport, FeatureLevel.Level_11_0));
            _context = Own(_device.ImmediateContext);
            _projection = Own(new Buffer(_device, 32, ResourceUsage.Default, BindFlags.ConstantBuffer,
                CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            _constants = Own(new Buffer(_device, _values.Length * sizeof(float), ResourceUsage.Default, BindFlags.ConstantBuffer,
                CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            _add = CreateBlend(BlendOption.One);
            _particles = CreateBlend(BlendOption.SourceAlpha);
            _translucent = CreateBlend(BlendOption.SourceAlpha, BlendOption.InverseSourceAlpha);

            var vertices = new Dictionary<string, VertexShader>();
            var programs = new Dictionary<byte[], PixelShader>();
            var uploaded = new Dictionary<MapTexture, ShaderResourceView>();
            foreach (var material in materials)
            {
                if (!programs.TryGetValue(material.PixelProgram, out var pixel))
                    programs[material.PixelProgram] = pixel = Own(new PixelShader(_device, material.PixelProgram));
                var images = new ShaderResourceView[material.Textures.Length];
                for (var i = 0; i < images.Length; i++)
                {
                    var texture = material.Textures[i];
                    if (!uploaded.TryGetValue(texture, out var image))
                        uploaded.Add(texture, image = Own(TextureUpload.Bgra(_device, texture.Bgra, texture.Width,
                            texture.Height, texture.Srgb, texture.GenerateMipMaps)));
                    images[i] = image;
                }
                var entry = material.Projection switch
                {
                    MapProjection.Sky => "SkyVS",
                    MapProjection.GalaxyStars => "GalaxyStarVS",
                    MapProjection.Satellite => "SatelliteVS",
                    MapProjection.Twinkle => "StarVS",
                    MapProjection.ClusterStars => "ClusterStarVS",
                    MapProjection.Sun => "SunVS",
                    MapProjection.SunFlare => "FlareVS",
                    _ => "LayerVS"
                };
                if (!vertices.TryGetValue(entry, out var vertex))
                    vertices[entry] = vertex = Own(new VertexShader(_device, PreviewShaders.Vertex("Map", entry)));
                _passes.Add(new(material, vertex, pixel, images));
            }

            _context.Rasterizer.State = Own(new RasterizerState(_device, new RasterizerStateDescription
                { FillMode = FillMode.Solid, CullMode = CullMode.None, IsDepthClipEnabled = true }));
            _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            if (materials.FirstOrDefault()?.Grade is { } grade)
                _grade = new GalaxyGrade(this, grade, materials.Any(m => m.Projection == MapProjection.Galaxy));
            Reserve(side);
            _context.VertexShader.SetConstantBuffer(0, _projection);
            _context.PixelShader.SetConstantBuffer(0, _constants);
            var sampling = new SamplerStateDescription
            {
                AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Wrap,
                Filter = Filter.MinMagMipLinear, MaximumLod = float.MaxValue, MaximumAnisotropy = 1
            };
            _sampler = Own(new SamplerState(_device, sampling));
            // Retain the detail of the large cluster artwork at small pane sizes.
            sampling.MipLodBias = -0.75f;
            _clusterSampler = Own(new SamplerState(_device, sampling));
            _context.PixelShader.SetSamplers(0, _sampler, _sampler, _sampler);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Grow only the render and readback surfaces. The immediate context
    // retains the bound view, so the previous targets can be released on swap.
    public void Reserve(int side)
    {
        ObjectDisposedException.ThrowIf(_resources.Count == 0, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(side, 1);
        if (side <= Size) return;
        var output = new Texture2D(_device, Surface(side, false, HasGalaxyGrade));
        Texture2D? staging = null;
        try
        {
            staging = new Texture2D(_device, Surface(side, true, HasGalaxyGrade));
            using var target = new RenderTargetView(_device, output);
            _context.OutputMerger.SetTargets(target);
        }
        catch
        {
            staging?.Dispose();
            output.Dispose();
            throw;
        }

        _output?.Dispose();
        _staging?.Dispose();
        _output = output;
        _staging = staging;
        Size = side;
    }

    public void Draw(float seconds, Action<IntPtr, int> present) => Draw(seconds, Size, present);

    // Reuse the allocated surfaces and scene resources as the map pane changes
    // size. Only paint and copy the requested physical pixels in the top left.
    public void Draw(float seconds, int side, Action<IntPtr, int> present)
    {
        ObjectDisposedException.ThrowIf(_resources.Count == 0, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(side, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(side, Size);
        if (_viewportSide != side)
        {
            _context.Rasterizer.SetViewport(0, 0, side, side);
            _viewportSide = side;
        }
        _grade?.Begin(side, _output);
        foreach (var pass in _passes)
        {
            var projection = pass.Source.Projection;
            // The level planes are static. LE1's material expressions rotate
            // the two cloud flows and pan the tiled star masks independently.
            float scale = projection == MapProjection.System ? 2f : 1f;
            _view[0] = new Vector4(scale, pass.Source.Exposure, seconds, side);
            _view[1] = pass.Source.Placement;
            _context.UpdateSubresource(_view, _projection);
            pass.Source.WriteUniforms(seconds, _values);
            _context.UpdateSubresource(_values, _constants);
            _context.OutputMerger.SetBlendState(projection switch
            {
                MapProjection.Sky => null,
                MapProjection.Twinkle or MapProjection.SunFlare => _particles,
                MapProjection.GalaxyStars or MapProjection.ClusterStars => _translucent,
                _ => _add
            });
            _context.VertexShader.Set(pass.Vertex);
            _context.PixelShader.Set(pass.Pixel);
            var detail = projection is MapProjection.Cluster or MapProjection.System;
            if (detail) _context.PixelShader.SetSampler(0, _clusterSampler);
            _context.PixelShader.SetShaderResources(0, pass.Images);
            if (projection == MapProjection.Twinkle) _context.DrawInstanced(6, ParticleCount, 0, 0);
            else if (projection == MapProjection.ClusterStars) _context.DrawInstanced(6, 2 * 400, 0, 0);
            else if (projection == MapProjection.GalaxyStars) _context.DrawInstanced(6, 300 + 20, 0, 0);
            else if (projection == MapProjection.SunFlare) _context.DrawInstanced(6, 4, 0, 0);
            else if (projection == MapProjection.Sun) _context.Draw(64 * 12 * 6, 0);
            else _context.Draw(projection == MapProjection.Sky ? 3 : 6, 0);
            if (detail) _context.PixelShader.SetSampler(0, _sampler);
        }

        _grade?.Finish(side);
        _context.CopySubresourceRegion(_output, 0, new ResourceRegion(0, 0, 0, side, side, 1), _staging, 0);
        var memory = _context.MapSubresource(_staging, 0, MapMode.Read, MapFlags.None);
        try { present(memory.DataPointer, memory.RowPitch); }
        finally { _context.UnmapSubresource(_staging, 0); }
    }

    private T Own<T>(T resource) where T : IDisposable
    {
        _resources.Push(resource);
        return resource;
    }

    public void Dispose()
    {
        if (_resources.Count == 0) return;
        _grade?.Dispose();
        _staging?.Dispose();
        _output?.Dispose();
        while (_resources.TryPop(out var resource)) resource.Dispose();
    }

    private static Texture2DDescription Surface(int side, bool staging, bool graded) => new()
    {
        Width = side, Height = side, MipLevels = 1, ArraySize = 1, SampleDescription = new(1, 0),
        Format = graded ? Format.B8G8R8A8_UNorm : Format.B8G8R8A8_UNorm_SRgb,
        Usage = staging ? ResourceUsage.Staging : ResourceUsage.Default,
        BindFlags = staging ? BindFlags.None : BindFlags.RenderTarget,
        CpuAccessFlags = staging ? CpuAccessFlags.Read : CpuAccessFlags.None
    };

    private BlendState CreateBlend(BlendOption source, BlendOption destination = BlendOption.One)
    {
        var description = new BlendStateDescription();
        description.RenderTarget[0] = new()
        {
            IsBlendEnabled = true, SourceBlend = source, DestinationBlend = destination,
            BlendOperation = BlendOperation.Add, SourceAlphaBlend = BlendOption.One,
            DestinationAlphaBlend = BlendOption.Zero, AlphaBlendOperation = BlendOperation.Add,
            RenderTargetWriteMask = ColorWriteMaskFlags.All
        };
        return Own(new BlendState(_device, description));
    }
}
