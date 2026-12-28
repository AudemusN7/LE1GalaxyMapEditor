using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using LE1GalaxyMapEditor.Rendering;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;

namespace LE1GalaxyMapEditor.Services;

/// <summary>
/// Loads the original PC D3D11 galaxy-map stage from the configured LE1 install.
/// Artist-created materials still supply their own parameter and texture values.
/// The preview never writes to the source files or distributes extracted shaders.
/// </summary>
public static class PlanetGameSceneLoader
{
    private const string LocalCache = "BIOA_NOR10_03_GM_LAY.pcc";
    private const string GlobalCache = "GlobalShaderCache-PC-D3D-SM5.bin";
    private static readonly Lazy<PlanetGameScene?> Installed = new(LoadInstalled);

    public static PlanetGameScene? Load() => Installed.Value;

    // The map and planet views use the same level grade. Do not load the
    // planet meshes or their sky textures just to render the Milky Way.
    private static readonly Lazy<MapPostProcess?> Grade = new(ReadGrade);
    internal static MapPostProcess? MapGrade => Grade.Value;

    // Constants and vertex layouts are specific to these cooked programs.
    // Restrict each binding to the audited bytecode, even on a modded install.
    private static byte[] Code(ShaderCache cache, string guid, string fingerprint)
    {
        var id = Guid.Parse(guid);
        var bytes = cache.Shaders.Values.Single(s => s.Guid == id).ShaderByteCode;
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(Convert.FromHexString(fingerprint)))
            throw new InvalidDataException($"The installed shader {id} has a different layout.");
        return bytes;
    }

    private static MapPostProcess? ReadGrade()
    {
        if (LE1Directory.CookedPCPath is not { Length: > 0 } cooked) return null;
        try
        {
            using var stream = File.OpenRead(Path.Combine(cooked, GlobalCache));
            var global = GlobalShaderCache.ReadGlobalShaderCache(stream, MEGame.LE1);
            var gather = new GameShaderPair(
                Code(global, "a8f63c35-13b5-43f5-8d09-ca723bfc3fc0", "04EF72A1195F25A3C5AF6EC2396CF61160C331A085DE596E80080C0C2CB15D40"),
                Code(global, "50cae20c-8ac1-4f57-821d-2023cea12d82", "3FC65F38CAA347726DE9E3238B22784FD96D020C8CD26976B49E5C002A807C3F"));
            var composite = new GameShaderPair(
                Code(global, "b41c2fc2-2a3f-4b1a-97a0-3554d46ea128", "986BEE17FCA41AB5818B0A35C8AF8CE7AAA6F220E2B3DA5190DC733E5DE1E078"),
                Code(global, "23585db6-f567-4024-a38c-c82681211087", "EDD9C4C5A2A862B4CC14CD4F42B20CB61AAF0CA8495948BEF3DAEF1436438202"));

            return new(gather, composite);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.TraceWarning("LE1 map grade unavailable: {0}", error.Message);
            return null;
        }
    }

    private static PlanetGameScene? LoadInstalled()
    {
        if (LE1Directory.CookedPCPath is not { Length: > 0 } cooked) return null;
        var path = Path.Combine(cooked, LocalCache);
        var globalPath = Path.Combine(cooked, GlobalCache);
        if (!File.Exists(path) || !File.Exists(globalPath)) return null;
        try
        {
            using var package = MEPackageHandler.UnsafePartialLoad(path,
                entry => entry.ClassName == "ShaderCache" || entry.ClassName == "StaticMesh" ||
                         entry.ClassName == "Texture2D" && entry.InstancedFullPath.StartsWith(
                             "BIOA_GLO_00_A_Opening_FlyBy_T.", StringComparison.OrdinalIgnoreCase));
            if (package.Game != MEGame.LE1) return null;
            ExportEntry Entry(string type, string name) => package.Exports.Single(e =>
                e.ClassName == type && e.InstancedFullPath.Equals(name, StringComparison.OrdinalIgnoreCase));

            var local = Entry("ShaderCache", "SeekFreeShaderCache").GetBinaryData<ShaderCache>();
            var surface = new GameShaderPair(
                Code(local, "f85b5440-35b2-4d3d-b4c8-3f6f88a77261", "404165CF468CCBFD5196C8C48B440A52470E093D890F52D4756E57868913DF16"),
                Code(local, "d70209f4-b7eb-4678-a8dd-f93d8c23463b", "3A5C6F7FCC842675F92F5A1BB8EDB10C92640D23FD167F647F8C001385A49617"));
            var point = new GameShaderPair(
                Code(local, "31909c2f-074c-4837-955c-626037c88a6d", "BE46056591D0CA35525925C7BB65BE8379C8E1BEF49C695E9107EA2CEB9E2C83"),
                Code(local, "2c30ceeb-97ca-43cc-9794-c718a44f8319", "F76A9637864F2DE0337FE765E3406BD9B5C8F44424F1CBAC20D1001731A3EA40"));
            var corona = new GameShaderPair(
                Code(local, "313f7ffa-621b-4095-b6af-cd168299ba0d", "4FA54482AE0BD7097292FABE56CAB78DD3D6034E8DE779F897A335E6A94E63A5"),
                Code(local, "db08997e-d6be-401d-ac21-6970b1044f1e", "4203F388ECB9CDAD48A2CFCFA8FF9097B020A92638E28DC5BB94136C72C78814"));
            var background = new GameShaderPair(
                Code(local, "b111af75-4448-44d1-bc6d-cbb1cfc5ba0b", "58D9F8F07281B7E17E67A883D76B50151F5993C4CA4A371F05F72B63589C68EE"),
                Code(local, "19c59f0c-bdd5-4f30-a779-23c3c07c0024", "CDB6C611C6A50B7035E793BFE59F197C270DAB84037E7B7F29BABE7E527D0B5D"));
            if (MapGrade is not { } grade) return null;

            GameMesh Mesh(string name) => ReadMesh(Entry("StaticMesh", name));
            PlanetPreviewTextureSource Texture(string name) =>
                ReadTexture(Entry("Texture2D", $"BIOA_GLO_00_A_Opening_FlyBy_T.{name}"));
            return new(Mesh("BIOA_GXM10_S.GXM10_Planet01"), Mesh("BIOA_GXM10_S.GXM10_Corona01"),
                Mesh("bioa_galaxymap_s.Sphere02"), surface, point, corona, background, grade.Gather, grade.Composite,
                Texture("Nebula_Tile"), Texture("StarMask01"), Texture("stars01"));
        }
        catch (Exception e)
        {
            // An absent or unfamiliar installation must not disable the editor.
            Trace.TraceWarning("Using the portable planet preview. LE1 scene unavailable: {0}", e);
            return null;
        }
    }

    private static GameMesh ReadMesh(ExportEntry entry)
    {
        var lod = entry.GetBinaryData<StaticMesh>().LODModels[0];
        var positions = lod.PositionVertexBuffer.VertexData;
        var buffer = lod.VertexBuffer;
        if (positions.Length != buffer.VertexData.Length || positions.Length == 0 ||
            lod.IndexBuffer.Length == 0 || lod.IndexBuffer.Length % 3 != 0 ||
            lod.IndexBuffer.Any(i => i >= positions.Length))
            throw new InvalidDataException($"Invalid LOD 0 in {entry.InstancedFullPath}.");

        static uint Pack(PackedNormal n) => (uint)(n.X | n.Y << 8 | n.Z << 16 | n.W << 24);
        var vertices = new GameVertex[positions.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            var v = buffer.VertexData[i];
            var uv = buffer.bUseFullPrecisionUVs ? v.FullPrecisionUVs[0] : (Vector2)v.HalfPrecisionUVs[0];
            vertices[i] = new(positions[i], Pack(v.TangentX), Pack(v.TangentZ), uv);
        }
        return new(vertices, lod.IndexBuffer);
    }

    private static PlanetPreviewTextureSource ReadTexture(ExportEntry entry)
    {
        var texture = new Texture2D(entry);
        var mip = texture.GetTopMip() ?? throw new InvalidDataException($"No mip in {entry.InstancedFullPath}.");
        var image = PlanetTextureMipReader.Decode(texture, mip, preferMips: true);
        return new($"LE1-sky:{entry.InstancedFullPath}", image.Bgra, image.Width, image.Height, image.Mips);
    }
}
