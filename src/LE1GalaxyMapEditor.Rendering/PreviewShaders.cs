using System.IO;
using SharpDX.D3DCompiler;

namespace LE1GalaxyMapEditor.Rendering;

/// <summary>Only editor shaders are embedded. Cache bytecode across windows, never device objects.</summary>
internal static class PreviewShaders
{
    private static readonly Dictionary<(string File, string Entry, string Profile), byte[]> Programs = [];

    public static byte[] Vertex(string file, string entry = "VSMain") => Compile(file, entry, "vs_5_0");
    public static byte[] Pixel(string file, string entry = "PSMain") => Compile(file, entry, "ps_5_0");

    private static byte[] Compile(string file, string entry, string profile)
    {
        lock (Programs)
        {
            var key = (file, entry, profile);
            if (Programs.TryGetValue(key, out var cached)) return cached;
            var type = typeof(PreviewShaders);
            using var stream = type.Assembly.GetManifestResourceStream(type, $"Shaders.{file}.hlsl")
                ?? throw new InvalidOperationException($"Missing embedded shader: {file}.");
            using var reader = new StreamReader(stream);
            using var result = ShaderBytecode.Compile(reader.ReadToEnd(), entry, profile,
                ShaderFlags.OptimizationLevel3 | ShaderFlags.EnableStrictness, EffectFlags.None, file);
            if (result.HasErrors) throw new InvalidOperationException(result.Message);
            return Programs[key] = result.Bytecode.Data;
        }
    }
}
