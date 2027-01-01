using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Matrix = SharpDX.Matrix;

namespace LE1GalaxyMapEditor.Rendering;

public sealed partial class PlanetPreviewRenderer
{
    private CookedPasses? GetCookedPasses()
    {
        if (_checkedGame) return _game;
        _checkedGame = true;
        var previousCount = _resources.Count;
        try
        {
            if (_scene is { } scene)
                _game = new CookedPasses(this, scene);
        }
        catch (Exception error)
        {
            while (_resources.Count > previousCount) _resources.Pop().Dispose();
            Trace.TraceWarning("Falling back to the portable planet preview. {0}", error);
        }
        return _game;
    }

    /// <summary>
    /// Executes LE1's own VS/PS pairs. Register numbers are the shader's float4
    /// slots, not byte offsets. PlanetGameSceneLoader verifies every pair before
    /// these layouts are used. All resources belong to the parent D3D device.
    /// </summary>
    private sealed class CookedPasses
    {
        private readonly record struct Pass(VertexShader Vertex, PixelShader Pixel);

        // The portable scene is in metres and Y-up. The imported vertex factory,
        // depth fade and sky illumination expect centimetres and Z-up.
        private static readonly Matrix Swap = new(
            1, 0, 0, 0,
            0, 0, 1, 0,
            0, 1, 0, 0,
            0, 0, 0, 1);

        private readonly PlanetGameScene _scene;
        private readonly DeviceContext _context;
        private readonly InputLayout _factoryLayout, _screenLayout;
        private readonly Mesh _planet, _corona, _sky;
        private readonly VertexBufferBinding _triangle;
        private readonly Pass _surface, _point, _atmosphere, _space, _gather, _grade;
        private readonly Buffer _vertex, _pixel, _camera, _screen;
        private readonly BlendState _rgbOnly;
        private readonly Vector4[] _vs = new Vector4[72];
        private readonly Vector4[] _ps = new Vector4[73];
        private readonly Vector4[] _cameraValues = new Vector4[5];
        private readonly ShaderResourceView[] _pointViews = new ShaderResourceView[7];
        private readonly ShaderResourceView[] _skyViews = new ShaderResourceView[3];

        public CookedPasses(PlanetPreviewRenderer owner, PlanetGameScene scene)
        {
            _scene = scene;
            _context = owner._context;
            var device = owner._device;
            Pass Program(GameShaderPair shaders) =>
                new(owner.Own(new VertexShader(device, shaders.Vertex)),
                    owner.Own(new PixelShader(device, shaders.Pixel)));
            Buffer Constants(Vector4[] values) => owner.Own(Buffer.Create(device, BindFlags.ConstantBuffer, values));
            _vertex = Constants(_vs);
            _pixel = Constants(_ps);
            _camera = Constants(_cameraValues);
            _screen = owner.Own(SceneScreen.Constants(device));
            _surface = Program(scene.BasePass);
            _point = Program(scene.PointLight);
            _atmosphere = Program(scene.AdditiveCorona);
            _space = Program(scene.Background);
            _gather = Program(scene.BloomGather);
            _grade = Program(scene.Composite);
            _factoryLayout = owner.MeshLayout(scene.BasePass.Vertex);
            _planet = owner._planetMesh;
            _corona = owner._coronaMesh;
            _sky = owner.Geometry(scene.Sky);

            _screenLayout = owner.Own(SceneScreen.Layout(device, scene.Composite.Vertex));
            _triangle = new(owner.Own(SceneScreen.Triangle(device)), 24, 0);

            // SFX's uber shader writes zero alpha (and a separate luminance MRT).
            // WPF Bgra32 needs opaque alpha, including areas of black sky.
            var rgb = BlendStateDescription.Default();
            rgb.RenderTarget[0].RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue;
            _rgbOnly = owner.Own(new BlendState(device, rgb));
        }

        private static void MatrixRows(Vector4[] registers, int first, in Matrix value)
        {
            registers[first] = value.Row1;
            registers[first + 1] = value.Row2;
            registers[first + 2] = value.Row3;
            registers[first + 3] = value.Row4;
        }

        private static Vector4 UnrealPosition(in Vector3 value) =>
            new(value.X * 100, value.Z * 100, value.Y * 100, 1);

        private void SetCamera(in Matrix viewProjection, in Vector3 camera)
        {
            var projection = Matrix.Scaling(0.01f) * Swap * viewProjection;
            MatrixRows(_cameraValues, 0, projection * 100);
            _cameraValues[4] = UnrealPosition(camera);
            _context.UpdateSubresource(_cameraValues, _camera);
            _context.VertexShader.SetConstantBuffer(1, _camera);
        }

        private void SetObject(in Matrix model, int first)
        {
            var world = Swap * model * Swap;
            world.TranslationVector *= 100;
            MatrixRows(_vs, first, world);
            _vs[first + 8] = new(1, 0, 0, 0);
            MatrixRows(_vs, first + 9, Matrix.Invert(world));
        }

        private void Bind(Pass pass)
        {
            _context.UpdateSubresource(_vs, _vertex);
            _context.UpdateSubresource(_ps, _pixel);
            _context.VertexShader.Set(pass.Vertex);
            _context.VertexShader.SetConstantBuffer(0, _vertex);
            _context.PixelShader.Set(pass.Pixel);
            _context.PixelShader.SetConstantBuffer(0, _pixel);
            _context.PixelShader.SetConstantBuffer(2, _screen);
        }

        private void Draw(Pass pass, Mesh mesh)
        {
            Bind(pass);
            _context.InputAssembler.InputLayout = _factoryLayout;
            _context.InputAssembler.SetVertexBuffers(0, mesh.Binding);
            _context.InputAssembler.SetIndexBuffer(mesh.Indices, Format.R16_UInt, 0);
            _context.DrawIndexed(mesh.Count, 0, 0);
        }

        private static void Rotate(Vector4[] registers, int slot, float angle)
        {
            var (s, c) = MathF.SinCos(angle);
            registers[slot] = new(c, -s, 0, 0);
            registers[slot + 1] = new(s, c, 0, 0);
        }

        private void Material(in MaterialConstants m, float time, int first)
        {
            // Ordered expression arrays of GXM10_PlanetMaster01. The point
            // permutation strips unused registers before the expression block.
            _ps[first] = new(0, 0, 0, 1);
            Rotate(_ps, first + 1, time * 0.001f);
            _ps[first + 3] = m.CityEmissiveMixer;
            _ps[first + 4] = m.CityEmissiveColor;
            _ps[first + 5] = m.LandmassMixer;
            _ps[first + 6] = m.ContinentMaskMixer;
            _ps[first + 7] = m.ContinentMaskMixer02;
            _ps[first + 8] = m.ContinentColor;
            _ps[first + 9] = m.ContinentColorAlt;
            _ps[first + 10] = m.ContinentTextureMixer;
            _ps[first + 11] = m.BeachColor;
            _ps[first + 12] = m.OceanColor;
            _ps[first + 13] = m.OceanColorAlt;
            _ps[first + 14] = m.OceanTextureMixer;
            _ps[first + 15] = m.SiltColor;
            _ps[first + 16] = m.AtmosphereMixer;
            _ps[first + 17] = m.MaterialScalars1;
            var pan = time * (m.MaterialScalars1.Z - 1);
            static float Frac(float value) => value - MathF.Floor(value);
            _ps[first + 18] = new(Frac(pan * 0.004f), Frac(pan * 0.016f), 0, 0);
            _ps[first + 19] = m.AtmosphereColor;
            _ps[first + 20] = m.HorizonAtmosphereColor;
            _ps[first + 21] = new(m.MaterialScalars0.X, m.MaterialScalars0.Y, 0, 0);
            _ps[first + 22] = new(0, 0, 0, m.MaterialScalars0.Z);
            _ps[first + 23] = new(m.MaterialScalars0.W, 0, 0, 0);
            _ps[first + 25] = new(0, 0, m.MaterialScalars1.W, m.MaterialScalars2.X);
            _ps[first + 26] = new(m.MaterialScalars2.Y, 0, 0, 0);
        }

        public void DrawScene(PlanetPreviewRenderer owner, in PreviewSceneSettings stage,
            PlanetRenderMaterial material, PlanetPreviewOptions options, float time)
        {
            var target = owner._targets;
            var textures = owner._textures;
            var output = _context.OutputMerger;
            output.SetDepthStencilState(null);
            output.SetBlendState(null);
            _context.ClearRenderTargetView(target.Scene, new Color4(0.003f, 0.005f, 0.012f, 1));
            for (int i = 0; i < 7; i++) _context.PixelShader.SetSampler(i, owner._sampler);
            if (options.Stars)
            {
                SetCamera(options.Globe ? PreviewSceneSettings.SkyViewProjection : stage.ViewProjection,
                    PreviewSceneSettings.SkyCamera);
                SetObject(PreviewSceneSettings.Sky, 32);
                Array.Clear(_ps);
                _ps[25] = new(0.329729f, 0.523443f, 0.632043f, 1);
                _ps[26] = new(1, 1, 0, 1);
                Rotate(_ps, 27, 3.9f * 0.25f);
                _ps[29] = new(0.75f, 0, 0.1f, 1);
                _ps[31] = new(0, 1, 1, 0);
                _skyViews[0] = textures.SkyTexture(_scene.Nebula);
                _skyViews[1] = textures.SkyTexture(_scene.StarMask);
                _skyViews[2] = textures.SkyTexture(_scene.Stars);
                _context.PixelShader.SetShaderResources(0, _skyViews);
                Draw(_space, _sky);
                // Globe inspection moves the camera beyond the sky mesh.
                if (options.Globe) _context.ClearDepthStencilView(target.Depth, DepthStencilClearFlags.Depth, 1, 0);
            }

            SetCamera(stage.ViewProjection, stage.Camera);
            SetObject(stage.Planet, 51);
            var m = MaterialConstants.From(material);
            Material(m, time, 24);
            _ps[70] = options.Lit ? m.SkyLightColor : Vector4.Zero;
            _ps[71] = Vector4.Zero;
            _ps[72] = options.Lit || options.PointLights ? new(0, 0, 0, 1) : new(1, 1, 1, 0);
            _context.PixelShader.SetShaderResources(0, textures.MaterialViews);
            Draw(_surface, _planet);

            if (options.PointLights)
            {
                // The additive light pass replaces the city texture slot with
                // the normal map and consumes an unshadowed attenuation mask.
                _pointViews[0] = textures.Unshadowed;
                _pointViews[1] = textures.MaterialViews[0];
                Array.Copy(textures.MaterialViews, 2, _pointViews, 2, 5);
                _context.PixelShader.SetShaderResources(0, _pointViews);
                SetObject(stage.Planet, 42);
                Material(m, time, 15);
                output.SetBlendState(owner._coronaBlendState);
                output.SetDepthStencilState(owner._coronaDepthState);
                Light(m.PointLight1PositionRadius, m.PointLight1Color);
                Light(m.PointLight2PositionRadius, m.PointLight2Color);
                output.SetBlendState(null);
                output.SetDepthStencilState(null);
            }
            _context.PixelShader.SetShaderResources(0, EmptyMaterial);
            if (options.Corona) Corona(owner, stage, material);
        }

        private void Light(Vector4 position, Vector4 colour)
        {
            _vs[56] = new(position.X * 100, position.Z * 100, position.Y * 100, 0.01f / position.W);
            _ps[56] = new(colour.X, colour.Y, colour.Z, 2);
            Draw(_point, _planet);
        }

        private void Corona(PlanetPreviewRenderer owner, in PreviewSceneSettings stage, PlanetRenderMaterial material)
        {
            var target = owner._targets;
            var output = _context.OutputMerger;
            owner.BindFullscreen();
            if (target.ResolvedDepth is { } depth)
            {
                output.SetTargets((DepthStencilView?)null, depth);
                _context.PixelShader.Set(owner._depthResolve ??= owner.Pixel("ResolvePlanetDepth"));
                _context.PixelShader.SetShaderResource(0, target.DepthView);
                _context.Draw(3, 0);
                _context.PixelShader.SetShaderResource(0, null);
            }

            // This is a translucent draw: the pixel shader samples scene depth
            // itself, reconstructs view distance and applies a 15 UU soft fade.
            output.SetTargets((DepthStencilView?)null, target.Scene);
            output.SetBlendState(owner._coronaBlendState);
            Array.Clear(_vs);
            Array.Clear(_ps);
            SetObject(stage.Corona, 27);
            _vs[42] = new Vector4(float.MaxValue); // fog disabled
            _ps[25] = ToDx(material.CoronaColor);
            _ps[26] = new(material.FringeBloom, material.Opacity, 0, 0);
            _context.PixelShader.SetSampler(0, owner._postProcessSampler);
            _context.PixelShader.SetSampler(1, owner._postProcessSampler);
            _context.PixelShader.SetShaderResource(0, target.CoronaDepth);
            _context.PixelShader.SetShaderResource(1, owner._textures.Corona);
            Draw(_atmosphere, _corona);
            _context.PixelShader.SetShaderResources(0, EmptyComposite);
            output.SetBlendState(null);
            output.SetDepthStencilState(null);
        }

        private void ScreenPass(Pass pass)
        {
            _context.InputAssembler.InputLayout = _screenLayout;
            _context.InputAssembler.SetVertexBuffers(0, _triangle);
            Bind(pass);
            _context.Draw(3, 0);
        }

        public void GatherBloom(PlanetPreviewRenderer owner)
        {
            var target = owner._targets;
            float x = 1f / target.Width;
            float y = 1f / target.Height;
            _vs[0] = new(-x, -y, -y, x);
            _vs[1] = new(-x, y, y, x);
            _ps[0] = new(1.5f, 0.32f, 0, 0);
            _context.OutputMerger.SetTargets((DepthStencilView?)null, target.Bloom);
            _context.PixelShader.SetShaderResource(0, target.SceneView);
            ScreenPass(_gather);
            _context.PixelShader.SetShaderResource(0, null);
        }

        public void Composite(PlanetPreviewRenderer owner)
        {
            var target = owner._targets;
            _context.Rasterizer.SetViewport(0, 0, target.Width, target.Height);
            _context.OutputMerger.SetTargets((DepthStencilView?)null, target.Output);
            _context.ClearRenderTargetView(target.Output, new Color4(0, 0, 0, 1));
            _context.OutputMerger.SetBlendState(_rgbOnly);
            // GalaxyMap, PostProcessVolume_0. Both near/far blur limits are
            // zero, filmic and grain are disabled. The FSFX shader implements
            // the game's HDR roll-off, blue tint, bloom blend and display gamma.
            Array.Clear(_ps);
            _vs[0] = SceneScreen.Uv;
            _ps[4] = new(1, 1, 1, 0.5f);
            _ps[5] = new(0.01f, 0.01f, 0.01f, 1);
            _ps[6] = new Vector4(1 / 0.9f);
            _ps[7] = new Vector4(1.2f);
            _ps[9] = new(1, 1, 1, 1 / 2.2f);
            _context.PixelShader.SetSampler(4, owner._postProcessSampler);
            _context.PixelShader.SetShaderResource(0, target.SceneView);
            _context.PixelShader.SetShaderResource(4, target.BloomView);
            ScreenPass(_grade);
            _context.PixelShader.SetShaderResource(0, null);
            _context.PixelShader.SetShaderResource(4, null);
            _context.OutputMerger.SetBlendState(null);
            _context.OutputMerger.SetDepthStencilState(null);
        }
    }
}
