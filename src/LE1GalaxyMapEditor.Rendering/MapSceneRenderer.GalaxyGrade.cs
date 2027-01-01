using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace LE1GalaxyMapEditor.Rendering;

public sealed record MapPostProcess(GameShaderPair Gather, GameShaderPair Composite);

public sealed partial class MapSceneRenderer
{
    // Additive stars can be many times brighter than white. Preserve their
    // radiance through bloom gathering and only quantise after LE1's FSFX pass.
    private sealed class GalaxyGrade : IDisposable
    {
        private readonly MapSceneRenderer _owner;
        private readonly float _bloomGain, _blackLevel;
        private readonly DeviceContext _context;
        private readonly VertexShader _gatherVs, _compositeVs;
        private readonly PixelShader _gather, _composite, _blur;
        private readonly InputLayout _layout;
        private readonly VertexBufferBinding _triangle;
        private readonly SamplerState _clamp;
        private readonly Buffer _vertex, _screen;
        private readonly Vector4[] _uv = new Vector4[2];
        private readonly Stack<IDisposable> _surfaces = new();
        private RenderTargetView _scene = null!, _bloom = null!, _scratch = null!, _final = null!;
        private ShaderResourceView _sceneView = null!, _bloomView = null!, _scratchView = null!;
        private Texture2D? _output;
        private int _size, _quarter;

        public GalaxyGrade(MapSceneRenderer owner, MapPostProcess programs, bool milkyWay)
        {
            _owner = owner;
            _bloomGain = milkyWay ? 2.05f : 1.15f;
            // Allow the fine stellar background through at the much lower
            // local-view exposure. The disc retains the level black point.
            _blackLevel = milkyWay ? 0.01f : 0.0025f;
            _context = owner._context;
            var device = owner._device;
            _gatherVs = owner.Own(new VertexShader(device, programs.Gather.Vertex));
            _gather = owner.Own(new PixelShader(device, programs.Gather.Pixel));
            _compositeVs = owner.Own(new VertexShader(device, programs.Composite.Vertex));
            _composite = owner.Own(new PixelShader(device, programs.Composite.Pixel));
            _blur = owner.Own(new PixelShader(device, PreviewShaders.Pixel("PostProcess", "MapBlurPS")));
            _layout = owner.Own(SceneScreen.Layout(device, programs.Composite.Vertex));
            _triangle = new(owner.Own(SceneScreen.Triangle(device)), 24, 0);
            _screen = owner.Own(SceneScreen.Constants(device));
            _vertex = owner.Own(Buffer.Create(device, BindFlags.ConstantBuffer, _uv));
            _clamp = owner.Own(new SamplerState(device, new SamplerStateDescription
            {
                AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp, Filter = Filter.MinMagMipLinear,
                MaximumLod = float.MaxValue, MaximumAnisotropy = 1
            }));
        }

        private T Keep<T>(T surface) where T : IDisposable
        {
            _surfaces.Push(surface);
            return surface;
        }

        private (RenderTargetView, ShaderResourceView) Target(int size)
        {
            var device = _owner._device;
            using var texture = new Texture2D(device, new Texture2DDescription
            {
                Width = size, Height = size, MipLevels = 1, ArraySize = 1, SampleDescription = new(1, 0),
                Format = Format.R16G16B16A16_Float, Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
            });
            return (Keep(new RenderTargetView(device, texture)), Keep(new ShaderResourceView(device, texture)));
        }

        public void Begin(int side, Texture2D output)
        {
            if (side != _size || output != _output)
            {
                Dispose();
                _size = side;
                _output = output;
                _quarter = Math.Max(1, side / 4);
                (_scene, _sceneView) = Target(side);
                (_bloom, _bloomView) = Target(_quarter);
                (_scratch, _scratchView) = Target(_quarter);
                _final = Keep(new RenderTargetView(_owner._device, output));
            }
            _context.OutputMerger.SetTargets(_scene);
            _context.VertexShader.SetConstantBuffer(0, _owner._projection);
            _context.InputAssembler.InputLayout = null;
            _context.PixelShader.SetSampler(0, _owner._sampler);
        }

        public void Finish(int side)
        {
            var c = _context;
            c.InputAssembler.InputLayout = _layout;
            c.InputAssembler.SetVertexBuffers(0, _triangle);
            c.VertexShader.SetConstantBuffer(0, _vertex);
            c.PixelShader.SetConstantBuffer(2, _screen);
            c.PixelShader.SetSampler(0, _clamp);
            c.PixelShader.SetSampler(4, _clamp);
            c.OutputMerger.SetBlendState(null);
            c.Rasterizer.SetViewport(0, 0, _quarter, _quarter);
            float d = 1f / side;
            _uv[0] = new(-d, -d, -d, d);
            _uv[1] = new(-d, d, d, d);
            c.UpdateSubresource(_uv, _vertex);
            c.VertexShader.Set(_gatherVs);
            var values = _owner._values;
            Array.Clear(values);
            // PostProcessVolume_0 in BIOA_NOR10_03_GM_LAY.
            values[0] = 1.5f;
            values[1] = 0.32f;
            Draw(_gather, _bloom, _sceneView);

            _uv[0] = SceneScreen.Uv;
            c.UpdateSubresource(_uv, _vertex);
            c.VertexShader.Set(_compositeVs);
            values[0] = 1f / _quarter;
            values[1] = 0;
            Draw(_blur, _scratch, _bloomView);
            values[1] = values[0];
            values[0] = 0;
            Draw(_blur, _bloom, _scratchView);

            c.Rasterizer.SetViewport(0, 0, side, side);
            Array.Clear(values);
            // Compensate for the quarter-resolution blur footprint in the
            // overhead view. Calibrated against the white centre, not game data.
            values[16] = values[17] = values[18] = _bloomGain;
            values[19] = 0.5f;
            values[20] = values[21] = values[22] = _blackLevel;
            values[23] = 1;
            Array.Fill(values, 1f / 0.9f, 24, 4);
            Array.Fill(values, 1.2f, 28, 4);
            values[36] = values[37] = values[38] = 1;
            values[39] = 1 / 2.2f;
            Draw(_composite, _final, _sceneView, _bloomView);
            c.PixelShader.SetShaderResource(4, null);
            Array.Clear(values);
        }

        private void Draw(PixelShader shader, RenderTargetView destination, ShaderResourceView source, ShaderResourceView? bloom = null)
        {
            _context.OutputMerger.SetTargets(destination);
            _context.UpdateSubresource(_owner._values, _owner._constants);
            _context.PixelShader.SetShaderResource(0, source);
            if (bloom != null) _context.PixelShader.SetShaderResource(4, bloom);
            _context.PixelShader.Set(shader);
            _context.Draw(3, 0);
            _context.PixelShader.SetShaderResource(0, null);
        }

        public void Dispose()
        {
            while (_surfaces.TryPop(out var surface)) surface.Dispose();
        }
    }
}
