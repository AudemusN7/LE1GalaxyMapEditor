using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace LE1GalaxyMapEditor.Rendering;

/// <summary>Triangle and camera constants expected by the cooked LE1 full-screen passes.</summary>
internal static class SceneScreen
{
    public static readonly Vector4 Uv = new(0.5f, -0.5f, 0.5f, 0.5f);

    public static InputLayout Layout(Device device, byte[] vertexProgram)
    {
        using var signature = ShaderSignature.GetInputSignature(vertexProgram);
        return new InputLayout(device, signature,
        [
            new InputElement("POSITION", 0, Format.R32G32B32A32_Float, 0, 0),
            new InputElement("TEXCOORD", 0, Format.R32G32_Float, 16, 0)
        ]);
    }

    public static Buffer Triangle(Device device)
    {
        float[] vertices = [-1, 1, 0, 1, 0, 0,   3, 1, 0, 1, 2, 0,   -1, -3, 0, 1, 0, 2];
        return Buffer.Create(device, BindFlags.VertexBuffer, vertices);
    }

    public static Buffer Constants(Device device)
    {
        // UE linear depth = 1 / (DeviceZ * (1/far - 1/near) + 1/near).
        Vector4[] values = [Uv, new(0, 0, 1 / 10000f - 1, -1), Vector4.One];
        return Buffer.Create(device, BindFlags.ConstantBuffer, values);
    }
}
