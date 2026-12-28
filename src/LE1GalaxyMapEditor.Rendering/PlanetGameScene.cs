using System.Numerics;
using System.Runtime.InteropServices;

namespace LE1GalaxyMapEditor.Rendering;

/// <summary>
/// Detached original LE1 assets. No package handles or GPU objects survive
/// transfer from the package reader. A scene can be shared by multiple devices.
/// </summary>
public sealed record PlanetGameScene(
    GameMesh Planet, GameMesh Corona, GameMesh Sky,
    GameShaderPair BasePass, GameShaderPair PointLight, GameShaderPair AdditiveCorona,
    GameShaderPair Background, GameShaderPair BloomGather, GameShaderPair Composite,
    PlanetPreviewTextureSource Nebula, PlanetPreviewTextureSource StarMask, PlanetPreviewTextureSource Stars);

public sealed record GameShaderPair(byte[] Vertex, byte[] Pixel);
public sealed record GameMesh(GameVertex[] Vertices, ushort[] Indices);

// FLocalVertexFactory: authored UE coordinates, tangent X, tangent Z including
// determinant sign, white vertex colour and the original half-precision UV0.
[StructLayout(LayoutKind.Sequential)]
public readonly struct GameVertex(Vector3 position, uint tangent, uint normal, Vector2 uv)
{
    public readonly Vector3 Position = position;
    public readonly uint Tangent = tangent;
    public readonly uint Normal = normal;
    public readonly uint Colour = uint.MaxValue;
    public readonly Vector2 UV = uv;
}
