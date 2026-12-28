using System.Numerics;

namespace LE1GalaxyMapEditor.Rendering;

/// <summary>Only used without LE1. Match the preview stage's centimetres, Z-up axes and equatorial UV seam.</summary>
internal static class SphereMesh
{
    private const int Slices = 128;
    private const int Bands = 64;
    public const float Radius = 0.987111f;

    public static GameMesh Planet() => Grid(Bands, (u, v) =>
    {
        var (sin, cos) = MathF.SinCos(u * MathF.Tau);
        var (ring, height) = MathF.SinCos(v * MathF.PI);
        var normal = new Vector3(-cos * ring, sin * ring, height);
        return new GameVertex(normal * (100 * Radius), Pack(new(sin, cos, 0)), Pack(normal), new(u, v));
    });

    public static GameMesh Corona() => Grid(1, (u, v) =>
    {
        var (sin, cos) = MathF.SinCos(u * MathF.Tau);
        float radius = v == 0 ? 102.1053f : 99.205f;
        var position = new Vector3(v == 0 ? -0.6455f : -0.0077f, sin * radius, cos * radius);
        return new GameVertex(position, 0, 0, new(u, v == 0 ? 0.02f : 1));
    });

    private static uint Pack(Vector3 direction)
    {
        static uint Byte(float n) => (uint)MathF.Round((n + 1) * 127.5f);
        return Byte(direction.X) | Byte(direction.Y) << 8 | Byte(direction.Z) << 16 | 0xff000000;
    }

    private static GameMesh Grid(int bands, Func<float, float, GameVertex> sample)
    {
        const int stride = Slices + 1;
        var vertices = new GameVertex[(bands + 1) * stride];
        var indices = new ushort[bands * Slices * 6];
        int next = 0;
        for (int y = 0; y <= bands; y++)
        for (int x = 0; x <= Slices; x++)
        {
            int i = y * stride + x;
            vertices[i] = sample(x / (float)Slices, y / (float)bands);
            if (y == bands || x == Slices) continue;
            indices[next++] = (ushort)i;
            indices[next++] = (ushort)(i + stride);
            indices[next++] = (ushort)(i + stride + 1);
            indices[next++] = (ushort)i;
            indices[next++] = (ushort)(i + stride + 1);
            indices[next++] = (ushort)(i + 1);
        }
        return new(vertices, indices);
    }
}
