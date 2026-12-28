cbuffer SceneConstants : register(b0)
{
    row_major float4x4 WorldViewProjection;
    row_major float4x4 World;
    float4 CameraPosition;
    // x: ambient SkyLight, y: inspection channel, z: animation time, w: point lights
    float4 RenderOptions;
};

Texture2D NormalMap : register(t0);
Texture2D CityEmissive : register(t1);
Texture2D ContinentMask01 : register(t2);
Texture2D ContinentMask02 : register(t3);
Texture2D ContinentTexture : register(t4);
Texture2D OceanTexture : register(t5);
Texture2D AtmosphereMaster : register(t6);
SamplerState SurfaceSampler : register(s0);

cbuffer MaterialConstants : register(b1)
{
    float4 CityEmissiveMixer;
    float4 CityEmissiveColor;
    float4 LandmassMixer;
    float4 ContinentMaskMixer;
    float4 ContinentMaskMixer02;
    float4 ContinentColor;
    float4 ContinentColorAlt;
    float4 ContinentTextureMixer;
    float4 BeachColor;
    float4 OceanColor;
    float4 OceanColorAlt;
    float4 OceanTextureMixer;
    float4 SiltColor;
    float4 AtmosphereMixer;
    float4 AtmosphereColor;
    float4 HorizonAtmosphereColor;
    float4 SkyLightColor;
    float4 PointLight1PositionRadius;
    float4 PointLight2PositionRadius;
    float4 PointLight1Color;
    float4 PointLight2Color;
    // x: normal tile, y: bump, z: twinkle, w: city tile
    float4 MaterialScalars0;
    // x: atmosphere U, y: atmosphere V, z: pan, w: minimum
    float4 MaterialScalars1;
    // x: horizon intensity, y: horizon falloff
    float4 MaterialScalars2;
};

#define NormalMapTile MaterialScalars0.x
#define BumpAmount MaterialScalars0.y
#define EmissiveTwinkleMultiplier MaterialScalars0.z
#define CityEmissiveTile MaterialScalars0.w
#define AtmosphereTileU MaterialScalars1.x
#define AtmosphereTileV MaterialScalars1.y
#define AtmospherePanMultiplier MaterialScalars1.z
#define AtmosphereMin MaterialScalars1.w
#define HorizonAtmosphereIntensity MaterialScalars2.x
#define HorizonAtmosphereFalloff MaterialScalars2.y
#define Channel ((int)RenderOptions.y)

struct VertexInput
{
    float3 Position : POSITION;
    float4 Tangent : TANGENT;
    float4 Normal : NORMAL;
    float2 UV : TEXCOORD0;
};

struct PixelInput
{
    float4 Position : SV_POSITION;
    float3 WorldPosition : TEXCOORD0;
    float3 Normal : TEXCOORD1;
    float4 Tangent : TEXCOORD2;
    float2 UV : TEXCOORD3;
};

PixelInput VSMain(VertexInput input)
{
    PixelInput output;
    // Read the same LE1 vertex buffer as the cooked material. UE uses packed
    // tangent vectors, centimetres and Z-up. Normal.w stores handedness.
    float3 position = input.Position.xzy / 100;
    output.Position = mul(float4(position, 1), WorldViewProjection);
    output.WorldPosition = mul(float4(position, 1), World).xyz;
    output.Normal = normalize(mul(float4(input.Normal.xzy * 2 - 1, 0), World).xyz);
    output.Tangent = float4(
        normalize(mul(float4(input.Tangent.xzy * 2 - 1, 0), World).xyz),
        input.Normal.w * 2 - 1);
    // A tiny system marker is a colour/material swatch on a shaded sphere.
    // Show a local equatorial patch, avoiding the production mesh's UV seam
    // and polar compression. The Designer always uses the original UVs.
    output.UV = CameraPosition.w == 0
        ? float2(0.44, 0.36) + position.xy * float2(0.042, -0.058)
        : input.UV;
    return output;
}

float PositiveRamp(float numerator, float denominator)
{
    return denominator > 0 ? saturate(numerator / denominator) : 0;
}

float3 CalculateSurface(float2 uv, out float coastalCityMask, out float landCoverage)
{
    float2 maskUV = uv * 10;
    float3 mask1 = ContinentMask01.Sample(SurfaceSampler, maskUV).rgb;
    float3 mask2 = ContinentMask02.Sample(SurfaceSampler, maskUV).rgb;
    float rawLand = dot(mask1, ContinentMaskMixer) + dot(mask2, ContinentMaskMixer02);
    float landMask = step(LandmassMixer.y, rawLand);

    float upperBlend = landMask * PositiveRamp(
        LandmassMixer.y - rawLand + LandmassMixer.x,
        LandmassMixer.x);
    coastalCityMask = upperBlend;
    float lowerBlend = (1 - landMask) * PositiveRamp(
        rawLand - LandmassMixer.y + LandmassMixer.z,
        LandmassMixer.z);

    // Keep the beach/silt widths visible on either side of the land cut-off.
    landCoverage = landMask > 0 ? 1 - 0.45 * upperBlend : 0.45 * lowerBlend;

    float continentTexture = saturate(dot(
        ContinentTexture.Sample(SurfaceSampler, uv * 15).rgb,
        ContinentTextureMixer));
    float oceanTexture = dot(
        OceanTexture.Sample(SurfaceSampler, uv * 22).rgb,
        OceanTextureMixer);

    float3 land = lerp(ContinentColor, ContinentColorAlt, continentTexture);
    land = lerp(land, BeachColor, upperBlend);

    float3 ocean = lerp(OceanColor, OceanColorAlt, oceanTexture);
    ocean = lerp(ocean, SiltColor, lowerBlend);
    return lerp(ocean, land, landMask);
}

float3 ApplyAtmosphere(float3 surface, float2 uv, float3 viewDirection,
    float3 tangent, float3 bitangent, out float directMask)
{
    float2 viewOffset = float2(dot(viewDirection, tangent), dot(viewDirection, bitangent)) * -0.026;

    float atmosphereSpeed = RenderOptions.z * (AtmospherePanMultiplier - 1);
    float2 atmospherePan = frac(atmosphereSpeed * float2(0.004, 0.016));
    float2 atmosphereUV =
        uv * float2(AtmosphereTileU, AtmosphereTileV) * 30 + atmospherePan;
    float3 directSample = AtmosphereMaster.Sample(SurfaceSampler, atmosphereUV).rgb;
    float3 offsetSample = AtmosphereMaster.Sample(SurfaceSampler, atmosphereUV + viewOffset).rgb;
    directMask = max(dot(directSample, AtmosphereMixer), AtmosphereMin);
    float edgeMask = pow(max(abs(1 - dot(offsetSample, AtmosphereMixer)), 0.0001), 10);

    return surface * edgeMask + directMask * (AtmosphereColor - surface * edgeMask);
}

float3 CalculateCityEmission(float2 uv, float coastalCityMask)
{
    float sine, cosine;
    sincos(RenderOptions.z * 0.001, sine, cosine);
    float2 centre = float2(0.3, 0.6);
    float2 first = mul(float2x2(cosine, -sine, sine, cosine), uv * 9 - centre) + centre;
    float cityA = dot(CityEmissive.Sample(SurfaceSampler, first).rgb, CityEmissiveMixer);
    float cityB = dot(CityEmissive.Sample(SurfaceSampler, uv * CityEmissiveTile * 50).rgb, CityEmissiveMixer);
    return (cityA * EmissiveTwinkleMultiplier + cityB) * CityEmissiveColor * coastalCityMask;
}

float3 CalculateMaterialNormal(float2 uv, float3 normal, float3 tangent, float3 bitangent)
{
    if (BumpAmount == 0) return normal;
    float2 xy = NormalMap.Sample(SurfaceSampler, uv * NormalMapTile * 60).rg * 2 - 1;
    float z = sqrt(saturate(1 - dot(xy, xy)));
    float3 mapped = lerp(float3(0, 0, 1), float3(xy, z), BumpAmount);
    return normalize(tangent * mapped.x + bitangent * mapped.y + normal * mapped.z);
}

float3 PointLight(float3 diffuse, float3 position, float3 normal, float3 reflected,
                  float3 horizon, float4 positionRadius, float3 radiance)
{
    float3 toLight = positionRadius.xyz - position;
    float distanceSquared = dot(toLight, toLight);
    float radiusSquared = positionRadius.w * positionRadius.w;
    if (distanceSquared >= radiusSquared) return 0;

    // CameraPlanet's FPointLightPolicy, with the measured falloff exponent of 2.
    float attenuation = max(1 - distanceSquared / radiusSquared, 0.0001);
    float3 lightDirection = normalize(toLight);
    float ndotl = saturate(dot(normal, lightDirection));
    float specular = 0.1 * pow(max(saturate(dot(reflected, lightDirection)), 0.0001), 5);
    float3 response = horizon * (horizon - ndotl) + ndotl;
    return (diffuse * response + specular) * (attenuation * attenuation) * radiance;
}

float4 PSMain(PixelInput input) : SV_TARGET
{
    // Channel IDs mirror PlanetPreviewChannel. Share the actual material evaluations
    // with inspection passes: masking, tiling and the current time must all match.
    float coast, landCoverage;
    float3 surface = CalculateSurface(input.UV, coast, landCoverage);
    if (Channel == 1) return float4(max(surface, 0), 1);
    if (Channel == 5) return float4(landCoverage.xxx, 1);

    float3 emission = CalculateCityEmission(input.UV, coast);
    if (Channel == 3) return float4(max(emission, 0), 1);

    float3 geometryNormal = normalize(input.Normal);
    float3 tangent = normalize(input.Tangent.xyz);
    // Swapping Y and Z requires cross(tangent, normal) for +V.
    float3 bitangent = normalize(cross(tangent, geometryNormal)) * input.Tangent.w;
    float3 normal = CalculateMaterialNormal(input.UV, geometryNormal, tangent, bitangent);
    if (Channel == 2) return float4(normal * 0.5 + 0.5, 1);

    float3 view = normalize(CameraPosition.xyz - input.WorldPosition);
    float cloudMask;
    float3 diffuse = ApplyAtmosphere(surface, input.UV, view, tangent, bitangent, cloudMask);
    if (Channel == 4) return float4(saturate(cloudMask).xxx, 1);

    // The sampled normal and horizon are shared by the base and additive passes.
    float fresnel = pow(max(1 - saturate(dot(geometryNormal, view)), 0.0001), 8);
    float3 horizon = fresnel * HorizonAtmosphereFalloff * HorizonAtmosphereColor.rgb * HorizonAtmosphereIntensity;
    float3 colour = emission;
    if (RenderOptions.x > 0.5)
    {
        // Upper hemisphere of the calibrated SkyLight. UE Z is preview Y and the lower
        // hemisphere is black. Light colours arrive in linear space with brightness.
        float weight = saturate(normal.y * 0.5 + 0.5);
        weight *= weight;
        float3 sky = weight + horizon * (horizon - weight);
        colour += diffuse * sky * SkyLightColor.rgb;
    }
    else if (RenderOptions.w <= 0.5)
    {
        colour += diffuse;
    }

    if (RenderOptions.w > 0.5)
    {
        float3 reflected = reflect(-view, normal);
        colour += PointLight(diffuse, input.WorldPosition, normal, reflected, horizon,
            PointLight1PositionRadius, PointLight1Color.rgb);
        colour += PointLight(diffuse, input.WorldPosition, normal, reflected, horizon,
            PointLight2PositionRadius, PointLight2Color.rgb);
    }

    return float4(max(colour, 0), 1);
}
