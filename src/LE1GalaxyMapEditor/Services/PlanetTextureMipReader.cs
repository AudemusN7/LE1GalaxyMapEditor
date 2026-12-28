using System.Diagnostics;
using System.IO;
using LE1GalaxyMapEditor.Rendering;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.Classes;
using LecImage = LegendaryExplorerCore.Textures.Image;

namespace LE1GalaxyMapEditor.Services;

internal sealed record TexturePixels(byte[] Bgra, int Width, int Height, PlanetMipChain? Mips = null);

internal static class PlanetTextureMipReader
{
    public static TexturePixels Decode(Texture2D texture, Texture2DMipInfo fallbackMip, bool preferMips)
    {
        if (preferMips && Read(texture) is { } chain)
            return new([], 0, 0, chain);

        // LEC's ARGB buffer is BGRA in byte order. Both WPF and D3D can
        // consume it directly, retaining hidden RGB and all mask channels.
        var bytes = Texture2D.GetTextureData(fallbackMip, texture.Export.Game);
        var width = fallbackMip.width;
        var height = fallbackMip.height;
        var format = LecImage.getPixelFormatType(texture.TextureFormat);
        var pixels = LecImage.convertRawToARGB(bytes, ref width, ref height, format);
        if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
            throw new InvalidDataException("Unexpected decoded texture dimensions.");
        return new(pixels, width, height);
    }

    // Other formats, missing external levels and nonstandard mod chains
    // deliberately use LEC's single-level BGRA decoder instead.
    private static PlanetMipChain? Read(Texture2D texture)
    {
        var format = texture.TextureFormat switch
        {
            "PF_DXT1" => PlanetBlockFormat.Bc1,
            "PF_DXT3" => PlanetBlockFormat.Bc2,
            "PF_DXT5" => PlanetBlockFormat.Bc3,
            "PF_BC5" => PlanetBlockFormat.Bc5,
            _ => (PlanetBlockFormat?)null
        };
        if (format is null || texture.GetTopMip() is not { } top ||
            top.width is < 4 or > 8192 || top.height is < 4 or > 8192) return null;

        try
        {
            var mips = texture.Mips.Where(m => m.storageType != StorageTypes.empty).ToArray();
            if (mips.Length != 1 + System.Numerics.BitOperations.Log2((uint)Math.Max(top.width, top.height)))
                return null;
            var levels = new List<byte[]>(mips.Length);
            var w = top.width;
            var h = top.height;
            foreach (var mip in mips)
            {
                if (mip.width != w || mip.height != h) return null;
                levels.Add(Texture2D.GetTextureData(mip, texture.Export.Game));
                w = Math.Max(w / 2, 1);
                h = Math.Max(h / 2, 1);
            }
            return new(top.width, top.height, format.Value, levels);
        }
        catch (Exception e)
        {
            Trace.TraceWarning("Cannot use the complete mip chain for {0}. Trying BGRA: {1}",
                texture.Export.InstancedFullPath, e.Message);
            return null;
        }
    }
}
