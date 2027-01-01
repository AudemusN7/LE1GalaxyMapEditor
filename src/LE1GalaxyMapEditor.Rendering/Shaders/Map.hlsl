// The installed game supplies the pixel programs. These adapters position
// the scene planes and particle bursts for the editor's top-down camera.
cbuffer Projection : register(b0) { float layerScale, exposure, seconds, extent; float4 placement; };
struct Sky {
    float3 tangent : TEXCOORD10; float4 normal : TEXCOORD11; float4 colour : COLOR0;
    float4 uv : TEXCOORD0; float4 eye : TEXCOORD5; float4 world : TEXCOORD6; float4 pos : SV_Position;
};
struct Plane {
    float3 tangent : TEXCOORD10; float depth : TEXCOORD7; float4 normal : TEXCOORD11;
    float4 colour : COLOR0; float4 uv : TEXCOORD0; float4 fog : TEXCOORD4;
    float4 eye : TEXCOORD5; float4 world : TEXCOORD6; float4 pos : SV_Position;
};
struct Star {
    float4 tangent : TEXCOORD10; float4 normal : TEXCOORD11; float2 uv : TEXCOORD0; float depth : TEXCOORD7;
    float4 colour : TEXCOORD1; float4 fog : TEXCOORD4; float4 eye : TEXCOORD5;
    float4 world : TEXCOORD6; float4 pos : SV_Position;
};
float2 Pixel(uint i) { return float2((i << 1) & 2, i & 2); }
float4 Project(float2 p) { return float4(p * float2(2,-2) + float2(-1,1), 0.5, 1); }
float2 Quad(uint i) {
    uint corner = i % 3;
    float2 p = float2(corner == 1, corner == 2);
    return i % 6 < 3 ? p : 1 - p;
}
Sky SunVS(uint i : SV_VertexID) {
    // A front hemisphere in the orthographic camera, 64 sectors by 12 rings.
    Sky o = (Sky)0;
    uint cell = i / 6;
    float2 uv = (float2(cell % 64, cell / 64) + Quad(i)) / float2(64,12);
    float a = uv.x * 6.2831853;
    float r = uv.y * 1.5707963;
    o.normal = float4(float2(cos(a), sin(a)) * sin(r), cos(r), 1);
    o.tangent = float3(-sin(a),cos(a),0);
    o.uv.xy = uv * float2(1,0.5);
    o.pos = Project(0.5 + o.normal.xy * 0.020);
    return o;
}
Star FlareVS(uint i : SV_VertexID, uint instance : SV_InstanceID) {
    // Source-aligned halo, streak, bloom and hot core in the centred camera.
    Star o = (Star)0;
    o.uv = Quad(i);
    float2 diameter = instance == 0 ? float2(0.64,0.64)
        : instance == 1 ? float2(0.98,0.044)
        : instance == 2 ? float2(0.44,0.14) : float2(0.135,0.135);
    o.pos = Project(0.5 + (o.uv - 0.5) * diameter);
    o.fog.w = 1;
    o.colour = instance == 0 ? float4(0.41,0.105,0.034,1)
        : instance == 1 ? float4(0.58,0.205,0.082,1)
        : instance == 2 ? float4(1,0.39,0.16,1.28) : float4(1,0.81,0.67,2.0);
    o.colour.rgb *= placement.rgb;
    return o;
}
Sky SkyVS(uint i : SV_VertexID) {
    Sky o = (Sky)0;
    float2 uv = Pixel(i);
    o.pos = Project(uv);
    o.tangent.x = 1;
    o.normal = float4(0,0,1,1);
    // Only a small patch of the skydome is in view, not an entire UV revolution.
    o.uv.xy = (uv - 0.5) * 0.23 + 0.5;
    return o;
}
Plane LayerVS(uint i : SV_VertexID) {
    Plane o = (Plane)0;
    float2 uv = Quad(i);
    o.pos = Project((uv - 0.5) * layerScale + 0.5);
    o.uv.xy = uv;
    o.fog.w = exposure;
    return o;
}
Plane SatelliteVS(uint i : SV_VertexID) {
    Plane o = LayerVS(i);
    float sn, cs;
    sincos(placement.w, sn, cs);
    o.pos = Project(placement.xy + mul(float2x2(cs,-sn,sn,cs), o.uv.xy - 0.5) * placement.z);
    return o;
}
// Particles.galaxy: a persistent 300-particle burst plus 20 spawns/s.
// Each short-lived particle gets a new position at birth, then holds
// still while following the authored linear alpha curve (0, 1, 0).
float Noise(uint n) {
    n = (n ^ (n >> 16)) * 0x7feb352du;
    n = (n ^ (n >> 15)) * 0x846ca68bu;
    return (n ^ (n >> 16)) / 4294967296.0;
}
Star GalaxyStarVS(uint i : SV_VertexID, uint instance : SV_InstanceID) {
    Star o = (Star)0;
    bool burst = instance < 300;
    float eventTime = seconds + (instance % 20) * 0.05;
    uint n = burst ? instance : instance + 20 * (uint)floor(eventTime);
    float life = lerp(0.66, 1, Noise(5*n+1));
    float age = frac(eventTime) / life;
    float opacity = burst ? 1 : saturate(1 - abs(2*age-1));
    float theta = Noise(5*n+2)*6.2831853;
    float height = 25 + 150*(Noise(5*n+3)-0.5);
    float perspective = 270 / (270 - height);
    float2 centre = 0.5 + float2(cos(theta),sin(theta))*sqrt(Noise(5*n+4))*(400.0/598.0)*perspective;
    float diameter = lerp(0.5,0.7,Noise(5*n+5))*perspective / 598;
    o.uv = Quad(i);
    float2 q = o.uv - 0.5;
    if (burst) q = float2(q.x-q.y,q.x+q.y)*0.70710678;
    o.pos = Project(centre + q * diameter);
    // The persistent dots are subpixel at the editor's scale. Reduce
    // their coverage before HDR bloom so they stay pinpoints.
    float coverage = burst ? 0.12 : opacity;
    o.colour = float4(burst ? float3(10,20,50) : float3(5,5,5),coverage);
    o.fog.w = 1;
    return o;
}
// ClusterStars (#393): two stable 400-dot bursts in the 600-unit
// radius, 200-unit high cylinder. The game rotates each sprite 45°.
Star ClusterStarVS(uint i : SV_VertexID, uint instance : SV_InstanceID) {
    Star o = (Star)0;
    uint n = 4 * instance + 1;
    float theta = Noise(n) * 6.2831853;
    float z = 200 * (Noise(n+1) - 0.5);
    float perspective = 270 / (270 - z);
    float2 centre = 0.5 + float2(cos(theta),sin(theta)) * sqrt(Noise(n+2)) * perspective;
    o.uv = Quad(i);
    float2 q = o.uv - 0.5;
    o.pos = Project(centre + float2(q.x-q.y,q.x+q.y)*0.70710678*perspective*(2.0/600.0));
    float3 tint = instance < 400 ? float3(1,0.1,0.05) : float3(0.5,0.003,0.003);
    o.colour = float4(tint*lerp(0.8,2.5,Noise(n+3)),0.19);
    o.fog.w = 1;
    return o;
}
float Seed(float n) { return frac(sin(n * 193.49 + 1.71) * 14079.83); }
Star StarVS(uint i : SV_VertexID, uint instance : SV_InstanceID) {
    Star o = (Star)0;
    o.uv = Quad(i);
    float n = instance * 6;
    float2 centre = float2(Seed(n), Seed(n+1));
    float pulse = 0.5 + 0.5 * sin(Seed(n+2) * 6.283 + seconds * (1.2 + 2 * Seed(n+3)));
    float diameter = 3.5 + 13.5 * pow(Seed(n+4), 5);
    o.pos = Project(centre + (o.uv - 0.5) * diameter / extent);
    o.fog.w = 1;
    o.colour = float4(lerp(float3(0.38,0.7,1),float3(1,0.86,0.64),Seed(n+5)),0.06+0.7*pulse*pulse);
    return o;
}
