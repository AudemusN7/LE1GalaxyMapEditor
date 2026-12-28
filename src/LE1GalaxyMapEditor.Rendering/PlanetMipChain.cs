using System.IO;
using System.Numerics;

namespace LE1GalaxyMapEditor.Rendering;

public enum PlanetBlockFormat { Bc1, Bc2, Bc3, Bc5 }

/// <summary>Original, largest-first BC blocks, without the PCC/TFC transport compression.</summary>
public sealed class PlanetMipChain
{
    public int Width { get; }
    public int Height { get; }
    public PlanetBlockFormat Format { get; }
    public IReadOnlyList<byte[]> Levels { get; }
    public long ByteCount { get; }

    public PlanetMipChain(int width, int height, PlanetBlockFormat format, IReadOnlyList<byte[]> levels)
    {
        if (width is < 4 or > 16384 || height is < 4 or > 16384 || width % 4 != 0 || height % 4 != 0 ||
            levels.Count != 1 + BitOperations.Log2((uint)Math.Max(width, height)))
            throw new InvalidDataException("Incomplete BC mip chain or unsupported dimensions.");

        Width = width;
        Height = height;
        Format = format;
        Levels = Array.AsReadOnly(levels.ToArray());
        for (var i = 0; i < Levels.Count; i++)
        {
            var expected = checked(RowPitch(i) * Blocks(height >> i));
            if (Levels[i].Length != expected)
                throw new InvalidDataException($"Mip {i} has {Levels[i].Length} bytes, expected {expected}.");
            ByteCount += expected;
        }
    }

    internal int RowPitch(int level) => Blocks(Width >> level) * (Format == PlanetBlockFormat.Bc1 ? 8 : 16);

    private static int Blocks(int dimension) => Math.Max(1, (dimension + 3) / 4);
}
