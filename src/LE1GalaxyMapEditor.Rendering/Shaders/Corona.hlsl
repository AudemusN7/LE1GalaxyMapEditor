Texture2D CoronaGradient : register(t0);
SamplerState SurfaceSampler : register(s0);

cbuffer CoronaMaterialConstants : register(b1)
{
    float4 CoronaColor;
    // x: Fringe_Bloom, y: Opacity
    float4 CoronaScalars;
};

#define FringeBloom CoronaScalars.x
#define Opacity CoronaScalars.y

// Same vertex program and geometry layout as PreviewSurface.
float4 PSMain(float2 uv : TEXCOORD3) : SV_TARGET
{
    float gradient = CoronaGradient.Sample(SurfaceSampler, uv).r;
    float fringe = FringeBloom * floor(gradient + 0.35);
    // Stay linear/HDR. The corona is accumulated into the same scene target as
    // the planet and stars before the single full-screen postprocess pass.
    float3 linearCorona = max((gradient * CoronaColor + fringe) * Opacity, 0);
    return float4(linearCorona * 0.64, 0);
}
