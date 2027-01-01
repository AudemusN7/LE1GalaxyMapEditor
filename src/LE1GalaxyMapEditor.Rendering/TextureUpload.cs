using System.IO;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;

namespace LE1GalaxyMapEditor.Rendering;

internal static class TextureUpload
{
    // Normal maps and sRGB surfaces with the same source pixels still need independent mip chains.
    public static unsafe ShaderResourceView Bgra(Device device, byte[] pixels, int width, int height,
        bool srgb, bool generateMips = true)
    {
        if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
            throw new InvalidDataException("Invalid BGRA preview texture dimensions.");

        using var texture = new Texture2D(device, new Texture2DDescription
        {
            Width = width, Height = height, MipLevels = generateMips ? 0 : 1, ArraySize = 1,
            Format = srgb ? Format.B8G8R8A8_UNorm_SRgb : Format.B8G8R8A8_UNorm,
            SampleDescription = new(1, 0), Usage = ResourceUsage.Default,
            BindFlags = generateMips ? BindFlags.ShaderResource | BindFlags.RenderTarget : BindFlags.ShaderResource,
            OptionFlags = generateMips ? ResourceOptionFlags.GenerateMipMaps : ResourceOptionFlags.None
        });
        var context = device.ImmediateContext;
        fixed (byte* data = pixels)
            context.UpdateSubresource(new DataBox((IntPtr)data, width * 4, 0), texture);
        var view = new ShaderResourceView(device, texture);
        try
        {
            if (generateMips) context.GenerateMips(view);
            return view;
        }
        catch
        {
            view.Dispose();
            throw;
        }
    }
}
