// The original translucent corona pass samples DeviceZ from a single-sample
// surface. DeviceZ is non-linear, so choose the nearest covered sample rather
// than averaging across the limb. The game shader reconstructs view-space Z.
Texture2DMS<float> SceneDepth : register(t0);

float PSMain(float4 position : SV_Position) : SV_Target
{
    uint width, height, samples;
    SceneDepth.GetDimensions(width, height, samples);
    float depth = 1;
    for (uint sampleIndex = 0; sampleIndex < samples; ++sampleIndex)
        depth = min(depth, SceneDepth.Load(int2(position.xy), sampleIndex));
    return depth;
}
