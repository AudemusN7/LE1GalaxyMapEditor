using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using Matrix = SharpDX.Matrix;

namespace LE1GalaxyMapEditor.Rendering;

/// <summary>One reusable D3D11 device for the LE1 scene, inspection passes and readback.</summary>
public sealed partial class PlanetPreviewRenderer : IDisposable
{
    /// <summary>Installed once by the application. Resolves audited assets on the preview worker.</summary>
    public static Func<PlanetGameScene?>? GameSceneProvider { get; set; }

    private readonly Stack<IDisposable> _resources = new();
    private readonly Device _device;
    private readonly DeviceContext _context;
    private readonly bool _hardware;
    private readonly PlanetPreviewTextures _textures;
    private PlanetPreviewTargets _targets;
    private CookedPasses? _game;
    private bool _checkedGame;

    public bool UsesGameShaders => _game is not null;

    private bool _disposed;
    private bool _rendering;
    private static readonly ShaderResourceView?[] EmptyMaterial = new ShaderResourceView?[7];
    private static readonly ShaderResourceView?[] EmptyComposite = new ShaderResourceView?[2];

    private readonly VertexShader _planetVertexShader;
    private PixelShader? _planetPixelShader;
    private PixelShader? _coronaPixelShader;
    private PixelShader? _backgroundPixelShader;
    private readonly VertexShader _postProcessVertexShader;
    private PixelShader? _bloomExtractPixelShader;
    private PixelShader? _bloomBlurPixelShader;
    private PixelShader? _compositePixelShader;
    private PixelShader? _depthResolve;
    private readonly InputLayout _inputLayout;
    private readonly PlanetGameScene? _scene;
    private readonly Mesh _planetMesh;
    private readonly Mesh _coronaMesh;
    private readonly Buffer _sceneBuffer;
    private readonly Buffer _materialBuffer;
    private readonly Buffer _coronaMaterialBuffer;
    private readonly Buffer _postProcessBuffer;
    private readonly RasterizerState _rasterizer;
    private readonly SamplerState _sampler;
    private readonly SamplerState _postProcessSampler;
    private readonly BlendState _coronaBlendState;
    private readonly DepthStencilState _coronaDepthState;
    private readonly DepthStencilState _backgroundDepthState;

    public int TextureUploadCount => _textures.UploadCount;
    public long GpuTextureBytes => _textures.ByteCount;
    public int MultisampleCount => _targets.SampleCount;

    public PlanetPreviewRenderer(
        int width,
        int height,
        Func<string, PlanetPreviewTextureSource?>? materialTextureResolver = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        try
        {
            try
            {
                _device = Own(new Device(DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                    FeatureLevel.Level_11_0));
                _hardware = true;
            }
            catch (SharpDXException)
            {
                _device = Own(new Device(DriverType.Warp, DeviceCreationFlags.BgraSupport,
                    FeatureLevel.Level_11_0));
            }
            _context = Own(_device.ImmediateContext);
            _textures = Own(new PlanetPreviewTextures(_device, materialTextureResolver));
            var planetVs = PreviewShaders.Vertex("PreviewSurface");
            _planetVertexShader = Own(new VertexShader(_device, planetVs));
            _postProcessVertexShader = Own(new VertexShader(_device, PreviewShaders.Vertex("PostProcess")));

            try { _scene = GameSceneProvider?.Invoke(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Trace.TraceWarning("LE1 stage unavailable. {0}", error);
            }
            _inputLayout = MeshLayout(planetVs);
            _planetMesh = Geometry(_scene?.Planet ?? SphereMesh.Planet());
            _coronaMesh = Geometry(_scene?.Corona ?? SphereMesh.Corona());

            _sceneBuffer = CreateConstantBuffer<SceneConstants>();
            _materialBuffer = CreateConstantBuffer<MaterialConstants>();
            _coronaMaterialBuffer = CreateConstantBuffer<CoronaMaterialConstants>();
            _postProcessBuffer = CreateConstantBuffer<PostProcessConstants>();

            _rasterizer = Own(new RasterizerState(_device, new RasterizerStateDescription
            {
                FillMode = FillMode.Solid,
                CullMode = CullMode.None,
                IsDepthClipEnabled = true,
                IsMultisampleEnabled = true
            }));
            _sampler = Own(new SamplerState(_device, new SamplerStateDescription
            {
                Filter = _hardware ? Filter.Anisotropic : Filter.MinMagMipLinear,
                MaximumAnisotropy = _hardware ? 8 : 1,
                AddressU = TextureAddressMode.Wrap,
                AddressV = TextureAddressMode.Wrap,
                AddressW = TextureAddressMode.Wrap,
                MaximumLod = float.MaxValue
            }));
            _postProcessSampler = Own(new SamplerState(_device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Clamp,
                AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp,
                MaximumLod = float.MaxValue
            }));

            var blendDescription = new BlendStateDescription();
            blendDescription.RenderTarget[0] = new RenderTargetBlendDescription
            {
                IsBlendEnabled = true,
                SourceBlend = BlendOption.One,
                DestinationBlend = BlendOption.One,
                BlendOperation = BlendOperation.Add,
                SourceAlphaBlend = BlendOption.One,
                DestinationAlphaBlend = BlendOption.One,
                AlphaBlendOperation = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteMaskFlags.All
            };
            _coronaBlendState = Own(new BlendState(_device, blendDescription));
            _coronaDepthState = Own(new DepthStencilState(_device, new DepthStencilStateDescription
            {
                IsDepthEnabled = true,
                DepthWriteMask = DepthWriteMask.Zero,
                DepthComparison = Comparison.LessEqual,
                IsStencilEnabled = false
            }));
            _backgroundDepthState = Own(new DepthStencilState(_device, new DepthStencilStateDescription
            {
                IsDepthEnabled = false,
                DepthWriteMask = DepthWriteMask.Zero,
                DepthComparison = Comparison.Always,
                IsStencilEnabled = false
            }));

            _targets = new PlanetPreviewTargets(_device, width, height, _hardware);
        }
        catch
        {
            // No renderer instance is returned on failure. Unwind all completed uploads
            // and shader/device objects, even if a later asset could not be decoded.
            while (_resources.TryPop(out var item)) item.Dispose();
            throw;
        }
    }

    // A normal Beauty frame needs none of the inspection or offline pixel shaders.
    private PixelShader Pixel(string file, string entry = "PSMain") =>
        Own(new PixelShader(_device, PreviewShaders.Pixel(file, entry)));

    private T Own<T>(T item) where T : IDisposable
    {
        _resources.Push(item);
        return item;
    }

    private Buffer CreateConstantBuffer<T>() where T : struct =>
        Own(new Buffer(_device, Utilities.SizeOf<T>(), ResourceUsage.Default,
            BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));

    // The preview surface, markers and LE1 Beauty passes all use the same buffers.
    private readonly record struct Mesh(VertexBufferBinding Binding, Buffer Indices, int Count);

    private Mesh Geometry(GameMesh mesh) =>
        new(new VertexBufferBinding(Own(Buffer.Create(_device, BindFlags.VertexBuffer, mesh.Vertices)),
                Marshal.SizeOf<GameVertex>(), 0),
            Own(Buffer.Create(_device, BindFlags.IndexBuffer, mesh.Indices)), mesh.Indices.Length);

    private InputLayout MeshLayout(byte[] shader)
    {
        using var signature = ShaderSignature.GetInputSignature(shader);
        return Own(new InputLayout(_device, signature,
        [
            new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            new InputElement("TANGENT", 0, Format.R8G8B8A8_UNorm, 12, 0),
            new InputElement("NORMAL", 0, Format.R8G8B8A8_UNorm, 16, 0),
            new InputElement("COLOR", 1, Format.R8G8B8A8_UNorm, 20, 0),
            new InputElement("TEXCOORD", 0, Format.R32G32_Float, 24, 0)
        ]));
    }

    public void Resize(int width, int height)
    {
        EnsureIdle();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (width == _targets.Width && height == _targets.Height) return;

        _context.ClearState();
        var replacement = new PlanetPreviewTargets(_device, width, height, _hardware);
        _targets.Dispose();
        _targets = replacement;
    }

    public PlanetPreviewFrame Render(PlanetRenderMaterial material, PlanetPreviewOptions options, float timeSeconds = 0)
    {
        EnsureIdle();
        return Render(material, options,
            GC.AllocateUninitializedArray<byte>(checked(_targets.Width * _targets.Height * 4)), timeSeconds);
    }

    /// <summary>Wide template previews use the same camera, surface and post effects as the game view.</summary>
    public PlanetPreviewFrame RenderTemplate(PlanetRenderMaterial material) =>
        Render(material, new PlanetPreviewOptions());

    /// <summary>
    /// Render the lit sphere tightly framed for a WPF Pbgra32 bitmap. Coverage comes
    /// from the actual mesh. There is no stars, corona or bloom pass at marker scale.
    /// Use a separate renderer on the thumbnail worker, reused between planets.
    /// </summary>
    public PlanetPreviewFrame RenderThumbnail(PlanetRenderMaterial material)
    {
        EnsureIdle();
        var pixels = GC.AllocateUninitializedArray<byte>(checked(_targets.Width * _targets.Height * 4));
        var options = new PlanetPreviewOptions(Stars: false, Corona: false) { Globe = true };
        var info = RenderCore(material, options, 0, pixels, null, thumbnail: true);
        return new PlanetPreviewFrame(pixels, info.Width, info.Height, info.RenderTime, info.MissingTextures);
    }

    /// <summary>Writes a tightly packed frame into an existing, exact-size buffer.</summary>
    public PlanetPreviewFrame Render(
        PlanetRenderMaterial material, PlanetPreviewOptions options, byte[] destination, float timeSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var expectedLength = checked(_targets.Width * _targets.Height * 4);
        if (destination.Length != expectedLength)
            throw new ArgumentException(
                $"The destination buffer must contain exactly {expectedLength} bytes for a {_targets.Width}x{_targets.Height} BGRA frame.",
                nameof(destination));

        var info = RenderCore(material, options, timeSeconds, destination, null);
        return new PlanetPreviewFrame(destination, info.Width, info.Height, info.RenderTime, info.MissingTextures);
    }

    /// <summary>
    /// Present accepts a borrowed BGRA pointer, row pitch in bytes, width and height.
    /// Consume synchronously; the mapping is released as soon as the callback returns.
    /// </summary>
    public PlanetPreviewFrameInfo RenderInto(PlanetRenderMaterial material, PlanetPreviewOptions options,
        Action<IntPtr, int, int, int> present, float timeSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(present);
        return RenderCore(material, options, timeSeconds, null, present);
    }

    private PlanetPreviewFrameInfo RenderCore(PlanetRenderMaterial material, PlanetPreviewOptions options,
        float timeSeconds, byte[]? destination, Action<IntPtr, int, int, int>? present, bool thumbnail = false)
    {
        EnsureIdle();
        ArgumentNullException.ThrowIfNull(material);
        _rendering = true;
        try
        {
            var start = Stopwatch.GetTimestamp();
            _textures.BeginFrame(material);
            var stage = PreviewSceneSettings.Create(options, _targets.Width, _targets.Height, thumbnail);
            var beauty = options.Channel == PlanetPreviewChannel.Beauty;
            var game = beauty && !thumbnail ? GetCookedPasses() : null;

            _context.OutputMerger.SetTargets(_targets.Depth, _targets.Scene);
            _context.Rasterizer.SetViewport(0, 0, _targets.Width, _targets.Height);
            _context.Rasterizer.State = _rasterizer;
            _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            _context.ClearDepthStencilView(_targets.Depth, DepthStencilClearFlags.Depth, 1, 0);
            if (game is not null)
            {
                game.DrawScene(this, stage, material, options, timeSeconds);
            }
            else
            {
                if (beauty && options.Stars)
                    DrawBackground();
                else
                    _context.ClearRenderTargetView(_targets.Scene,
                        thumbnail ? new Color4(0, 0, 0, 0) : new Color4(0.003f, 0.005f, 0.012f, 1));

                DrawPlanet(stage, material, options, timeSeconds, thumbnail);
                if (beauty && options.Corona)
                    DrawCorona(stage, material);
            }

            _targets.Resolve(_context);
            ApplyPostProcess(beauty && options.PostProcessed && !thumbnail, options.Channel, thumbnail, game);
            ReadTexture(destination, present);
            return new PlanetPreviewFrameInfo(_targets.Width, _targets.Height,
                Stopwatch.GetElapsedTime(start), _textures.EndFrame());
        }
        finally
        {
            _rendering = false;
        }
    }

    private void DrawBackground()
    {
        BindFullscreen();
        _context.PixelShader.Set(_backgroundPixelShader ??= Pixel("PostProcess", "BackgroundPS"));
        _context.Draw(3, 0);
        _context.OutputMerger.SetDepthStencilState(null);
    }

    private void BindFullscreen()
    {
        _context.InputAssembler.InputLayout = null;
        _context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(null, 0, 0));
        _context.InputAssembler.SetIndexBuffer(null, Format.Unknown, 0);
        _context.VertexShader.Set(_postProcessVertexShader);
        _context.OutputMerger.SetBlendState(null);
        _context.OutputMerger.SetDepthStencilState(_backgroundDepthState);
    }

    private void BindMesh(Mesh mesh, PixelShader ps, ref SceneConstants scene, Buffer material)
    {
        _context.InputAssembler.InputLayout = _inputLayout;
        _context.InputAssembler.SetVertexBuffers(0, mesh.Binding);
        _context.InputAssembler.SetIndexBuffer(mesh.Indices, Format.R16_UInt, 0);
        _context.VertexShader.Set(_planetVertexShader);
        _context.VertexShader.SetConstantBuffer(0, _sceneBuffer);
        _context.PixelShader.Set(ps);
        _context.PixelShader.SetConstantBuffer(0, _sceneBuffer);
        _context.PixelShader.SetConstantBuffer(1, material);
        _context.PixelShader.SetSampler(0, _sampler);
        _context.UpdateSubresource(ref scene, _sceneBuffer);
    }

    private void DrawPlanet(in PreviewSceneSettings stage, PlanetRenderMaterial material,
        PlanetPreviewOptions options, float time, bool thumbnail)
    {
        var scene = new SceneConstants
        {
            World = stage.Planet,
            WorldViewProjection = stage.Planet * stage.ViewProjection,
            CameraPosition = new Vector4(stage.Camera, thumbnail ? 0 : 1),
            RenderOptions = new Vector4(options.Lit ? 1 : 0, (float)options.Channel,
                time, options.PointLights ? 1 : 0)
        };
        var constants = MaterialConstants.From(material);
        _planetPixelShader ??= Pixel("PreviewSurface");
        BindMesh(_planetMesh, _planetPixelShader, ref scene, _materialBuffer);
        _context.UpdateSubresource(ref constants, _materialBuffer);
        _context.PixelShader.SetShaderResources(0, _textures.MaterialViews);
        _context.DrawIndexed(_planetMesh.Count, 0, 0);
        _context.PixelShader.SetShaderResources(0, EmptyMaterial);
    }

    private void DrawCorona(in PreviewSceneSettings stage, PlanetRenderMaterial material)
    {
        var scene = new SceneConstants
        {
            World = stage.Corona,
            WorldViewProjection = stage.Corona * stage.ViewProjection,
            CameraPosition = new Vector4(stage.Camera, 1)
        };
        var constants = new CoronaMaterialConstants
        {
            CoronaColor = ToDx(material.CoronaColor),
            CoronaScalars = new Vector4(material.FringeBloom, material.Opacity, 0, 0)
        };

        var gradient = _textures.Corona;
        BindMesh(_coronaMesh, _coronaPixelShader ??= Pixel("Corona"), ref scene, _coronaMaterialBuffer);
        // The gradient runs to the very edge of the recovered strip. Wrapping its
        // outer texels samples the bright inner edge, producing a dotted second ring.
        _context.PixelShader.SetSampler(0, _postProcessSampler);
        _context.UpdateSubresource(ref constants, _coronaMaterialBuffer);
        _context.PixelShader.SetShaderResource(0, gradient);
        _context.OutputMerger.SetBlendState(_coronaBlendState);
        _context.OutputMerger.SetDepthStencilState(_coronaDepthState);
        _context.DrawIndexed(_coronaMesh.Count, 0, 0);
        _context.PixelShader.SetShaderResource(0, null);
        _context.OutputMerger.SetBlendState(null);
        _context.OutputMerger.SetDepthStencilState(null);
    }

    private void ApplyPostProcess(bool enabled, PlanetPreviewChannel channel, bool thumbnail, CookedPasses? game)
    {
        var constants = new PostProcessConstants
        {
            BloomParameters = new Vector4(1.5f, 0.32f, 0.5f, enabled ? 1 : 0)
        };
        BindFullscreen();
        _context.PixelShader.SetConstantBuffer(0, _postProcessBuffer);
        _context.PixelShader.SetSampler(0, _postProcessSampler);
        if (enabled)
        {
            var width = _targets.BloomWidth;
            var height = _targets.BloomHeight;
            _context.Rasterizer.SetViewport(0, 0, width, height);
            constants.PassParameters = new Vector4(0, 0, 1f / width, 1f / height);
            if (game is null)
            {
                _bloomExtractPixelShader ??= Pixel("PostProcess", "BloomExtractPS");
                BloomPass(_targets.Bloom, _bloomExtractPixelShader, _targets.SceneView, ref constants);
            }
            else
            {
                game.GatherBloom(this);
                BindFullscreen();
                _context.PixelShader.SetConstantBuffer(0, _postProcessBuffer);
            }
            _bloomBlurPixelShader ??= Pixel("PostProcess", "BloomBlurPS");
            constants.PassParameters.X = 1;
            BloomPass(_targets.Scratch, _bloomBlurPixelShader, _targets.BloomView, ref constants);
            constants.PassParameters.X = 0;
            constants.PassParameters.Y = 1;
            BloomPass(_targets.Bloom, _bloomBlurPixelShader, _targets.ScratchView, ref constants);
            if (game is not null)
            {
                game.Composite(this);
                return;
            }
        }

        // Data channels are already in [0,1]. Do not gamma-encode their values.
        var data = channel is PlanetPreviewChannel.Normals or PlanetPreviewChannel.Clouds or PlanetPreviewChannel.LandMask;
        constants.PassParameters = new Vector4(0, 0, thumbnail ? 1 : 0, data ? 1 : 0);
        _context.Rasterizer.SetViewport(0, 0, _targets.Width, _targets.Height);
        _context.OutputMerger.SetTargets((DepthStencilView?)null, _targets.Output);
        _context.PixelShader.Set(_compositePixelShader ??= Pixel("PostProcess", "CompositePS"));
        _context.PixelShader.SetShaderResource(0, _targets.SceneView);
        _context.PixelShader.SetShaderResource(1, enabled ? _targets.BloomView : null);
        _context.UpdateSubresource(ref constants, _postProcessBuffer);
        _context.Draw(3, 0);
        _context.PixelShader.SetShaderResources(0, EmptyComposite);
        _context.OutputMerger.SetDepthStencilState(null);
    }

    private void BloomPass(RenderTargetView target, PixelShader shader,
        ShaderResourceView source, ref PostProcessConstants constants)
    {
        _context.OutputMerger.SetTargets((DepthStencilView?)null, target);
        _context.PixelShader.Set(shader);
        _context.PixelShader.SetShaderResource(0, source);
        _context.UpdateSubresource(ref constants, _postProcessBuffer);
        _context.Draw(3, 0);
        _context.PixelShader.SetShaderResource(0, null);
    }

    private void ReadTexture(byte[]? destination, Action<IntPtr, int, int, int>? present)
    {
        _targets.CopyToStaging(_context);
        var staging = _targets.Staging;
        var data = _context.MapSubresource(staging, 0, MapMode.Read, MapFlags.None);
        try
        {
            var rowBytes = _targets.Width * 4;
            if (present is not null)
                present(data.DataPointer, data.RowPitch, _targets.Width, _targets.Height);
            else if (data.RowPitch == rowBytes)
                Marshal.Copy(data.DataPointer, destination!, 0, destination!.Length);
            else
                for (var row = 0; row < _targets.Height; row++)
                    Marshal.Copy(data.DataPointer + row * data.RowPitch, destination!, row * rowBytes, rowBytes);
        }
        finally
        {
            _context.UnmapSubresource(staging, 0);
        }
    }

    private void EnsureIdle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rendering) throw new InvalidOperationException("A preview frame is still being presented.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        EnsureIdle();
        _disposed = true;
        _context.ClearState();
        _targets.Dispose();
        while (_resources.TryPop(out var item)) item.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SceneConstants
    {
        public Matrix WorldViewProjection;
        public Matrix World;
        public Vector4 CameraPosition;
        public Vector4 RenderOptions;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MaterialConstants
    {
        public Vector4 CityEmissiveMixer;
        public Vector4 CityEmissiveColor;
        public Vector4 LandmassMixer;
        public Vector4 ContinentMaskMixer;
        public Vector4 ContinentMaskMixer02;
        public Vector4 ContinentColor;
        public Vector4 ContinentColorAlt;
        public Vector4 ContinentTextureMixer;
        public Vector4 BeachColor;
        public Vector4 OceanColor;
        public Vector4 OceanColorAlt;
        public Vector4 OceanTextureMixer;
        public Vector4 SiltColor;
        public Vector4 AtmosphereMixer;
        public Vector4 AtmosphereColor;
        public Vector4 HorizonAtmosphereColor;
        public Vector4 SkyLightColor;
        public Vector4 PointLight1PositionRadius;
        public Vector4 PointLight2PositionRadius;
        public Vector4 PointLight1Color;
        public Vector4 PointLight2Color;
        public Vector4 MaterialScalars0;
        public Vector4 MaterialScalars1;
        public Vector4 MaterialScalars2;

        public static MaterialConstants From(PlanetRenderMaterial material) => new()
        {
            CityEmissiveMixer = ToDx(material.CityEmissiveMixer),
            CityEmissiveColor = ToDx(material.CityEmissiveColor),
            LandmassMixer = ToDx(material.LandmassMixer),
            ContinentMaskMixer = ToDx(material.ContinentMaskMixer),
            ContinentMaskMixer02 = ToDx(material.ContinentMaskMixer02),
            ContinentColor = ToDx(material.ContinentColor),
            ContinentColorAlt = ToDx(material.ContinentColorAlt),
            ContinentTextureMixer = ToDx(material.ContinentTextureMixer),
            BeachColor = ToDx(material.BeachColor),
            OceanColor = ToDx(material.OceanColor),
            OceanColorAlt = ToDx(material.OceanColorAlt),
            OceanTextureMixer = ToDx(material.OceanTextureMixer),
            SiltColor = ToDx(material.SiltColor),
            AtmosphereMixer = ToDx(material.AtmosphereMixer),
            AtmosphereColor = ToDx(material.AtmosphereColor),
            HorizonAtmosphereColor = ToDx(material.HorizonAtmosphereColor),
            // Calibrated ambient fill. The stage has no local SkyLight export.
            SkyLightColor = LinearLight(0xABBDC5, 0.25f),
            PointLight1PositionRadius = PreviewSceneSettings.Light1,
            PointLight2PositionRadius = PreviewSceneSettings.Light2,
            PointLight1Color = LinearLight(material.SunColor1, material.Brightness1),
            PointLight2Color = LinearLight(material.SunColor2, material.Brightness2),
            MaterialScalars0 = new Vector4(
                material.NormalMapTile,
                material.BumpAmount,
                material.EmissiveTwinkleMultiplier,
                material.CityEmissiveTile),
            MaterialScalars1 = new Vector4(
                material.AtmosphereTileU,
                material.AtmosphereTileV,
                material.AtmospherePanMultiplier,
                material.AtmosphereMin),
            MaterialScalars2 = new Vector4(
                material.HorizonAtmosphereIntensity,
                material.HorizonAtmosphereFalloff,
                0, 0)
        };

        // Slot 0 remains in the material but has no matching light in the stage.
        private static Vector4 LinearLight(uint packed, float brightness)
        {
            static float Linear(uint value)
            {
                var c = (value & 255) / 255f;
                return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
            }

            return new Vector4(Linear(packed >> 16), Linear(packed >> 8), Linear(packed), 0)
                * Math.Max(0, brightness);
        }
    }

    private static Vector4 ToDx(System.Numerics.Vector4 value) =>
        new(value.X, value.Y, value.Z, value.W);

    [StructLayout(LayoutKind.Sequential)]
    private struct CoronaMaterialConstants
    {
        public Vector4 CoronaColor;
        public Vector4 CoronaScalars;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PostProcessConstants
    {
        public Vector4 BloomParameters;
        public Vector4 PassParameters;
    }
}
