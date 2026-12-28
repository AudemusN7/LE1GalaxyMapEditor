using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Rendering;

namespace LE1GalaxyMapEditor.Services;

/// <summary>
/// Read the same material instances and local shader cache used by the LE1
/// map level. Only detached pixels, shader bytecode and numeric expressions
/// survive package disposal. Never follow a module's path to find executable shaders.
/// </summary>
internal sealed class MapMaterialReader
{
    private const string MapPackage = "BIOA_NOR10_03_GM_LAY.pcc";
    private const string Galaxy = "BIOA_GalaxyMap_T.";
    private const string Fx = "bioa_galaxymap_v_fx_z.";
    private const string TextureLibrary = "BIOG_V_Z_TEXTURES_A_Z.Textures.";
    private const string StarField = Galaxy + "StarField";
    private const string Noise = TextureLibrary + "Noise_Big";
    private const string Nebula = "BIOA_V_CIN_STA_20_A_Arrival_Z.NebularTile";
    private const string Distort = TextureLibrary + "fx_Distort_02b";
    private const string Dot = TextureLibrary + "DotHiRez";
    private const string Flare = "EffectsLensFlares.fx_flare04b";
    private const string HaloTexture = "EffectsLensFlares.flare2";
    private const string Fractal = TextureLibrary + "fx_Fractal_03b";
    private const string Wake = TextureLibrary + "fx_Fractal_03_RiverWake";
    private const string Mask = Galaxy + "galaxymask";
    private const string Dust = Galaxy + "galaxy_Small";

    private readonly Instance _galaxySky, _clusterSky, _cloud1, _cloud2, _layer3, _layer4, _cluster, _twinkle;
    private readonly Lazy<SolarLayers?>? _sun;
    private readonly MapMaterialPass[] _satellites;
    private readonly Dictionary<string, MapTexture> _images = new(StringComparer.OrdinalIgnoreCase);

    internal static MapMaterialReader Load()
    {
        var root = LE1Directory.CookedPCPath;
        if (string.IsNullOrWhiteSpace(root)) throw new DirectoryNotFoundException("LE1 is not configured.");
        return new(root);
    }

    private MapMaterialReader(string root)
    {
        using var map = Open(MapPackage, [StarField, Nebula, Mask, Dust], mapData: true);
        var cache = Require(map, "SeekFreeShaderCache", "ShaderCache").GetBinaryData<ShaderCache>();
        // These shader permutations use the constant and interpolator layouts
        // serviced by MapSceneRenderer. Never guess the layout for an unknown build.
        var sky = Program(Galaxy + "BackDrop_Mat", "5bc8d24f-f7ef-4b86-b526-1e0e9ab6edbd");
        var plane = Program(Galaxy + "Galaxy_Mat", "5e13efe7-e752-4777-8fc7-e22d018d2b9f");
        var clouds = Program(Galaxy + "Galaxy_Clouds_Mat", "4a85b7ad-cee0-478c-bba9-482c0ae9fbd9");
        var layer = Program(Galaxy + "Galaxy_Layer01_Mat", "0f78659b-9081-4da2-baf3-612ed4597629");
        var twinkle = Program(Fx + "Materials.Star_Mat", "d3c436de-f3c6-457d-bcef-97569888ee81", "FParticleVertexFactory");

        _galaxySky = Read(sky, Galaxy + "GalaxyBG_MatInst");
        _clusterSky = Read(sky, Galaxy + "ClusterBG_MatInst");
        _cloud1 = Read(clouds, Galaxy + "Galaxy_Layer01_MatInst");
        _cloud2 = Read(clouds, Galaxy + "Galaxy_Layer02_MatInst");
        _layer3 = Read(layer, Galaxy + "Galaxy_Layer03_MatInst");
        _layer4 = Read(layer, Galaxy + "Galaxy_Layer04_MatInst");
        _cluster = Read(plane, Galaxy + "Cluster01_MatInst");
        _twinkle = Read(twinkle, Fx + "Twinkle_Mat");

        try { _satellites = ReadSatellites(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning("Skipping unavailable galaxy planes: {0}", error.Message);
            _satellites = [];
        }
        using var noisePackage = Open("BIOC_Materials.pcc", [Noise]);
        using var fxPackage = Open("SFXGame.pcc", [Distort, Flare]);

        if (fxPackage.FindExport(Dot, "Texture2D") is { } dot)
            _images[Dot] = Pixels(dot);

        // Solar material support is optional. A different build of the sun or
        // a missing fractal import must not switch off the rest of the map.
        try
        {
            var sun = Read(Program(Galaxy + "Sun_Mat", "8c6289f9-a672-46fc-9bb8-c6957e32825f"), Galaxy + "Sun_MatInst");
            _sun = SolarLayers.Defer(sun, _twinkle, root);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning("LE1 sun material unavailable: {0}", error.Message);
        }

        IMEPackage Open(string file, string[] textures, bool mapData = false)
        {
            var package = MEPackageHandler.UnsafePartialLoad(Path.Combine(root, file), export =>
                mapData && export.ClassName is "ShaderCache" or "Material" or "MaterialInstanceConstant"
                    or "StaticMeshActor" or "StaticMeshComponent" ||
                export.ClassName == "Texture2D" && (export.InstancedFullPath.Equals(Dot, StringComparison.OrdinalIgnoreCase) ||
                    mapData && export.InstancedFullPath.StartsWith(Galaxy + "galaxy0", StringComparison.OrdinalIgnoreCase)) ||
                export.ClassName == "Texture2D" && textures.Contains(export.InstancedFullPath, StringComparer.OrdinalIgnoreCase));
            try
            {
                if (package.Game != MEGame.LE1) throw new InvalidDataException($"Unexpected game for {file}.");
                foreach (var name in textures)
                    _images[name] = Pixels(Require(package, name, "Texture2D"));
                return package;
            }
            catch
            {
                package.Dispose();
                throw;
            }
        }

        MapMaterialPass[] ReadSatellites()
        {
            // Project the background planes into a straight-down camera at
            // the original camera's distance from the centre of the map.
            var actors = map.Exports.Where(e => e.ClassName == "StaticMeshActor").ToArray();
            var placed = new List<(ExportEntry Actor, int Material)>();
            foreach (var actor in actors)
            {
                if (actor.GetProperty<NameProperty>("Tag")?.Value.Name != "GalaxyPlane" ||
                    actor.GetProperty<ObjectProperty>("StaticMeshComponent") is not { Value: > 0 } component) continue;
                var material = map.GetUExport(component.Value).GetProperty<ArrayProperty<ObjectProperty>>("Materials")?.FirstOrDefault();
                if (material is { Value: > 0 }) placed.Add((actor, material.Value));
            }
            var centre = placed.FirstOrDefault(item => map.GetUExport(item.Material).InstancedFullPath
                .Equals(Galaxy + "Galaxy_Layer03_MatInst", StringComparison.OrdinalIgnoreCase)).Actor;
            if (centre is null) return [];
            static SharpDX.Vector3 Position(ExportEntry actor)
            {
                var location = actor.GetProperty<StructProperty>("Location")!;
                return new(location.GetProp<FloatProperty>("X").Value, location.GetProp<FloatProperty>("Y").Value,
                    location.GetProp<FloatProperty>("Z").Value);
            }
            var origin = Position(centre);
            var layers = new List<MapMaterialPass>();
            foreach (var (actor, index) in placed)
            {
                var path = map.GetUExport(index).InstancedFullPath;
                if (!path.StartsWith(Galaxy + "galaxy0", StringComparison.OrdinalIgnoreCase)) continue;
                var texture = map.GetUExport(index).GetProperty<ArrayProperty<StructProperty>>("TextureParameterValues")?
                    .FirstOrDefault()?.GetProp<ObjectProperty>("ParameterValue");
                if (texture is not { Value: > 0 }) continue;
                var entry = map.GetUExport(texture.Value);
                if (!_images.TryGetValue(entry.InstancedFullPath, out var pixels))
                    _images[entry.InstancedFullPath] = pixels = Pixels(entry);
                var delta = Position(actor) - origin;
                float perspective = 270f / (270f - delta.Z);
                float scale = actor.GetProperty<FloatProperty>("DrawScale")?.Value ?? 1;
                int yaw = actor.GetProperty<StructProperty>("Rotation")?.GetProp<IntProperty>("Yaw")?.Value ?? 0;
                layers.Add(Read(plane, path).Pass(MapProjection.Satellite, pixels) with
                {
                    Placement = new(0.5f + delta.X * perspective / 598, 0.5f + delta.Y * perspective / 598,
                        scale * perspective, yaw * MathF.Tau / 65536)
                });
            }
            return layers.ToArray();
        }

        MaterialProgram Program(string path, string guid, string factory = "FLocalVertexFactory")
        {
            var material = Require(map, path, "Material");
            var resource = material.GetBinaryData<Material>().SM3MaterialResource;
            var shaders = cache.MaterialShaderMaps[(StaticParameterSet)resource.ID];
            var mesh = shaders.MeshShaderMaps.Single(item => item.VertexFactoryType.Name == factory);
            var id = mesh.Shaders["TBasePassPixelShaderFNoLightMapPolicyNoSkyLight"].Id;
            if (id != Guid.Parse(guid)) throw new InvalidDataException($"Unsupported pixel shader for {path}.");
            return new(material.UIndex, cache.Shaders[id].ShaderByteCode,
                shaders.UniformPixelVectorExpressions, shaders.UniformPixelScalarExpressions);
        }

        Instance Read(MaterialProgram program, string path)
        {
            var instance = Require(map, path, "MaterialInstanceConstant");
            if (instance.GetProperty<ObjectProperty>("Parent")?.Value != program.Owner)
                throw new InvalidDataException($"Unexpected parent for {path}.");
            var scalars = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            var vectors = new Dictionary<string, LinearColor>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in instance.GetProperty<ArrayProperty<StructProperty>>("ScalarParameterValues")?.AsEnumerable() ?? [])
                scalars[item.GetProp<NameProperty>("ParameterName").Value.Instanced] = item.GetProp<FloatProperty>("ParameterValue").Value;
            foreach (var item in instance.GetProperty<ArrayProperty<StructProperty>>("VectorParameterValues")?.AsEnumerable() ?? [])
            {
                var value = item.GetProp<StructProperty>("ParameterValue");
                float Channel(string name) => value.GetProp<FloatProperty>(name).Value;
                vectors[item.GetProp<NameProperty>("ParameterName").Value.Instanced] = new(Channel("R"), Channel("G"), Channel("B"), Channel("A"));
            }
            return new(program, scalars, vectors);
        }
    }

    private static ExportEntry Require(IMEPackage file, string path, string type) =>
        file.FindExport(path, type) ?? throw new InvalidDataException($"Missing {type} {path} in {file.FilePath}.");

    private sealed record SolarLayers(Instance Material, MapTexture FractalMap, MapTexture WakeMap, MapMaterialPass Halo)
    {
        // Only the detached instances survive until the first ordinary system visit.
        internal static Lazy<SolarLayers?> Defer(Instance sun, Instance particle, string root) => new(() =>
        {
            try
            {
                return new SolarLayers(
                    sun, Read("BIOC_Materials.pcc", Fractal), Read("SFXWorldResources.pcc", Wake),
                    particle.Pass(MapProjection.SunFlare, Read("SFXGame.pcc", HaloTexture)));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceWarning("LE1 sun imports unavailable: {0}", error.Message);
                return null;
            }

            MapTexture Read(string file, string path)
            {
                using var package = MEPackageHandler.UnsafePartialLoad(Path.Combine(root, file),
                    export => export.ClassName == "Texture2D" && path.Equals(export.InstancedFullPath, StringComparison.OrdinalIgnoreCase));
                if (package.Game != MEGame.LE1) throw new InvalidDataException($"Unexpected game for {file}.");
                return Pixels(Require(package, path, "Texture2D"));
            }
        });
    }

    private static MapTexture Pixels(ExportEntry export)
    {
        var texture = new Texture2D(export);
        var mip = texture.GetTopMip() ?? throw new InvalidDataException($"No pixels for {export.InstancedFullPath}.");
        var pixels = PlanetTextureMipReader.Decode(texture, mip, preferMips: false);
        return new(pixels.Bgra, pixels.Width, pixels.Height, export.GetProperty<BoolProperty>("SRGB")?.Value ?? true);
    }

    internal MapMaterialPass[] Layers(BitmapSource source, MapProjection projection, ClusterBackdrop? cluster, SystemLight? light = null)
    {
        var surface = source.Format == PixelFormats.Bgr32 || source.Format == PixelFormats.Bgra32
            ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = checked(surface.PixelWidth * 4);
        var data = GC.AllocateUninitializedArray<byte>(checked(stride * surface.PixelHeight));
        surface.CopyPixels(data, stride, 0);
        // A mip chain averages pinpoints into broad discs of light. Sample
        // the installed star fields bilinearly at their original resolution,
        // retaining mip filtering on clouds, custom images and the rotating galaxy.
        var image = new MapTexture(data, surface.PixelWidth, surface.PixelHeight, true,
            GenerateMipMaps: projection != MapProjection.SolarSystem);
        // Ordinary systems use the denser local star field without a cluster nebula.
        var background = projection == MapProjection.SolarSystem
            ? _clusterSky.With(new ClusterBackdrop(null, null, null, Density: 0))
            : cluster is null ? _galaxySky : _clusterSky.With(cluster);
        var field = _images[StarField] with { GenerateMipMaps = projection == MapProjection.Galaxy };
        var sky = background.Pass(MapProjection.Sky, field, _images[Noise], _images[Nebula]);
        if (projection != MapProjection.Galaxy)
        {
            // The local views share the level grade, without the additional
            // exposure and bloom compensation used for the Milky Way disc.
            var localGrade = PlanetGameSceneLoader.MapGrade;
            var layers = new List<MapMaterialPass>
            {
                sky with { Grade = localGrade },
                _cluster.Pass(projection, image) with { Exposure = localGrade is null ? 1 : 1.25f }
            };
            if (projection != MapProjection.SolarSystem && _images.TryGetValue(Dot, out var dot))
                layers.Add(_twinkle.Pass(MapProjection.ClusterStars, dot));
            layers.Add(_twinkle.Pass(MapProjection.Twinkle, _images[Flare]));
            if (projection == MapProjection.SolarSystem && _sun?.Value is { } sun)
            {
                var colour = SystemLight.Rgb(light?.Colour ?? -1);
                var material = sun.Material with
                {
                    Vectors = new(sun.Material.Vectors, StringComparer.OrdinalIgnoreCase)
                    {
                        ["Colour"] = new(colour.X, colour.Y, colour.Z, 1)
                    }
                };
                layers.Add(material.Pass(MapProjection.Sun, sun.FractalMap, sun.WakeMap));
                layers.Add(sun.Halo with { Placement = SystemLight.Rgb(light?.FlareTint ?? -1) });
            }
            return layers.ToArray();
        }

        // Five principal planes, in depth order. Layer01 is instanced both
        // behind the disc and in front of it. The level uses Star_Mat directly
        // for the galaxy emitter, with the dot texture instead of Twinkle_Mat.
        var grade = PlanetGameSceneLoader.MapGrade;
        // The top-down camera has no runtime auto-exposure. Match the core
        // and arms of the LE1 capture before bloom, in linear light.
        MapMaterialPass Disc(Instance material, MapTexture first, MapTexture second) =>
            material.Pass(projection, first, second) with { Exposure = grade is null ? 1 : 1.75f };
        var cloud = Disc(_cloud1, _images[Distort], _images[Dust]);
        return
        [
            sky with { Grade = grade },
            .. _satellites,
            cloud,
            Disc(_layer3, _images[Mask], image),
            Disc(_cloud2, _images[Distort], _images[Dust]),
            Disc(_layer4, _images[Mask], image),
            cloud,
            _twinkle.Pass(MapProjection.GalaxyStars, _images.GetValueOrDefault(Dot, _images[Flare]))
        ];
    }

    private sealed record MaterialProgram(int Owner, byte[] ByteCode, MaterialUniformExpression[] Vectors, MaterialUniformExpression[] Scalars);

    private sealed record Instance(MaterialProgram Program, Dictionary<string, float> Scalars, Dictionary<string, LinearColor> Vectors)
    {
        internal Instance With(ClusterBackdrop values)
        {
            var parameters = new Dictionary<string, float>(Scalars, StringComparer.OrdinalIgnoreCase);
            if (values.Size is { } size) parameters["Size"] = size;
            // BackDrop_Mat's Intensity affects only the stellar layer. Scale
            // its linear exposure for the top-down view, keeping row ratios.
            parameters["Intensity"] = 0.12f * (values.Intensity ?? Scalars.GetValueOrDefault("Intensity", 1));
            if (values.Tile is { } tile) parameters["CloudTile"] = tile;
            if (values.Density is { } density) parameters["NebularDensity"] = density * Scalars.GetValueOrDefault("NebularDensity", 1);
            return this with { Scalars = parameters };
        }

        internal MapMaterialPass Pass(MapProjection projection, params MapTexture[] textures) =>
            new(projection, Program.ByteCode, textures, (time, values) =>
            {
                var context = new UniformExpressionRenderContext(Scalars, Vectors, time, time, static (_, _) => default);
                // The particle factory has an extra OcclusionPercentage register.
                var offset = (projection is MapProjection.Twinkle or MapProjection.SunFlare or MapProjection.GalaxyStars or MapProjection.ClusterStars ? 25 : 24) * 4;
                foreach (var expression in Program.Vectors)
                {
                    LinearColor colour = default;
                    expression.GetNumberValue(context, ref colour);
                    values[offset++] = colour.R;
                    values[offset++] = colour.G;
                    values[offset++] = colour.B;
                    values[offset++] = colour.A;
                }
                foreach (var expression in Program.Scalars)
                {
                    LinearColor number = default;
                    expression.GetNumberValue(context, ref number);
                    values[offset++] = number.R;
                }
            });
    }
}

internal sealed record ClusterBackdrop(float? Size, float? Intensity, float? Tile, float? Density)
{
    internal static ClusterBackdrop From(Cluster cluster)
    {
        float? Read(string name) => float.TryParse(cluster.ExtraFields.GetValueOrDefault(name),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : null;
        return new(double.IsFinite(cluster.SphereSize) && cluster.SphereSize > 0 ? (float)cluster.SphereSize : null,
            Read("SphereIntensity"), Read("CloudTile"), Read("NebularDensity"));
    }
}

internal sealed record SystemLight(int Colour, int FlareTint)
{
    public static SystemLight From(GalaxySystem system)
    {
        int Read(string field) => long.TryParse(system.ExtraFields.GetValueOrDefault(field), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var value) ? unchecked((int)value) : -1;
        return new(Read("Colour"), Read("FlareTint"));
    }

    // These 2DA values pack RGB into the low 24 bits, including rows with a non-opaque high byte.
    public static SharpDX.Vector4 Rgb(int value) => new(((value >> 16) & 255) / 255f,
        ((value >> 8) & 255) / 255f, (value & 255) / 255f, 1);
}
