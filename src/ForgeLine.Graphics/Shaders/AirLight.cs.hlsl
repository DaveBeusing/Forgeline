// How much light every cell of the air volume sends to the camera, and how much it takes away, both per meter.
#include "AirVolume.hlsli"
#include "LocalLightFrame.hlsli"
#include "Clouds.hlsli"
static const int CloudStart = 31;
StructuredBuffer<float4> Frame : register(t0);
#define LOCAL_LIGHT_REGISTER register(t1)
static row_major float4x4 LocalLightView;
static float4 LocalLightSlices;
#include "LocalLightLists.hlsli"
Texture2D<float> ShadowMap : register(t0, space1);
Texture2D<float4> Earlier : register(t1, space1);
RWTexture2D<float4> Air : register(u0, space1);
SamplerState Smooth : register(s0);

float Hash(float3 p) { p = frac(p * float3(.1031, .1030, .0973)); p += dot(p, p.yxz + 33.33); return frac((p.x + p.y) * p.z); }
float Noise(float3 p) {
    float3 cell = floor(p), part = frac(p); part = part * part * (3 - 2 * part);
    float4 low = float4(Hash(cell), Hash(cell + float3(1,0,0)), Hash(cell + float3(0,0,1)), Hash(cell + float3(1,0,1)));
    float4 high = float4(Hash(cell + float3(0,1,0)), Hash(cell + float3(1,1,0)), Hash(cell + float3(0,1,1)), Hash(cell + float3(1,1,1)));
    float4 level = lerp(low, high, part.y);
    float2 row = lerp(level.xy, level.zw, part.z);
    return lerp(row.x, row.y, part.x);
}
// One comparison is enough. The cells are larger than the texels, and the picture is averaged over time.
float SunReaches(float3 position) {
    float4 layout = Frame[24], parameters = Frame[23];
    float4 projected = mul(float4(position, 1), float4x4(Frame[15], Frame[16], Frame[17], Frame[18]));
    projected /= projected.w;
    if (projected.z <= 0 || projected.z >= 1) return 1;
    [loop] for (int view = 0; view < (int)layout.x; view++) {
        float2 inView = projected.xy * Frame[19 + view].z + Frame[19 + view].xy;
        if (max(abs(inView.x), abs(inView.y)) >= layout.w) continue;
        int size = (int)parameters.x;
        int2 texel = clamp(int2((inView * float2(.5, -.5) + .5) * size), 0, size - 1);
        float blocker = ShadowMap.Load(int3(texel.x + view * size, texel.y, 0));
        return (projected.z - blocker) * parameters.y > .2 ? 1 - parameters.w : 1;
    }
    return 1;
}
float3 SmallLights(float3 position) {
    float3 result = 0;
    LocalLight light;
    LocalLightWalk walk = FindLocalLights(position);
    [loop] while (NextLocalLight(walk, light)) {
        float3 offset = light.Position - position;
        float share = dot(offset, offset) / (light.Radius * light.Radius);
        if (share < 1) result += light.Color * LocalLightFade(share);
    }
    return result;
}
float4 Light(float3 fromCamera) {
    float3 position = Frame[3].xyz + fromCamera;
    float4 haze = Frame[7], low = Frame[8];
    // The last pass already draws the haze in its own color, as if all of it were in the sun. Here it gets darker where
    // houses and hills keep the sun away. The light beams between them show, and no veil lies over the picture.
    float thin = haze.x * exp(clamp((haze.y - position.y) * haze.z, -40, 5)), dense = 0;
    float above = max(0, position.y - low.y) * low.z;
    if (low.x > 0 && above < 6) {
        float3 drift = float3(Frame[3].w * 1.4, 0, Frame[3].w * .6);
        float waves = Noise((position + drift) * float3(.021, .05, .021)) * .65 + Noise((position + drift * 1.6) * float3(.057, .11, .057)) * .35;
        dense += low.x * exp(-above) * smoothstep(.2, .75, waves);
    }
    [loop] for (int i = 0; i < (int)low.w; i++) {
        float4 ball = Frame[CloudStart + i * 2];
        float3 away = position - ball.xyz;
        float inside = 1 - dot(away, away) * ball.w;
        if (inside > 0) dense += inside * inside * Frame[CloudStart + i * 2 + 1].x;
    }
    float total = thin + dense;
    if (total <= 1e-7) return 0;
    // Light goes on mostly in the direction it came from, so the air is brightest towards the sun.
    const float forward = .6;
    float along = dot(normalize(fromCamera), Frame[4].xyz);
    float phase = .55 + .45 * (1 - forward * forward) / pow(1 + forward * forward - 2 * forward * along, 1.5);
    float shines = SunReaches(position) * CloudSun(position, Frame[4].xyz, Frame[30]);
    return float4(Frame[5].rgb * phase * (shines * dense + (shines - .97) * thin * Frame[5].w) + Frame[6].rgb * dense + SmallLights(position) * (total * Frame[4].w), dense);
}

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint4 size = asuint(Frame[9]);
    uint2 tile = id.xy / size.xy, cell = id.xy % size.xy;
    uint slice = tile.y * size.w + tile.x;
    if (tile.x >= size.w || slice >= size.z) return;
    LocalLightView = float4x4(Frame[25], Frame[26], Frame[27], Frame[28]); LocalLightSlices = Frame[29];
    float nearest = Frame[0].w, perDoubling = Frame[1].w;
    int samples = (int)Frame[2].w;
    float start = Hash(float3(cell, 7));
    float4 light = 0;
    [loop] for (int i = 0; i < samples; i++) {
        float3 shift = float3(Frame[14].xy, frac(start + Frame[14].z + i / (float)samples));
        float distance = nearest * exp2((slice + shift.z) / perDoubling);
        float2 place = (cell + shift.xy) / size.xy;
        light += Light((Frame[0].xyz + Frame[1].xyz * place.x + Frame[2].xyz * place.y) * distance);
    }
    light /= samples;
    if (Frame[6].w > 0) {
        float middle = nearest * exp2((slice + .5) / perDoubling);
        float2 place = (cell + .5) / size.xy;
        float3 before = (Frame[0].xyz + Frame[1].xyz * place.x + Frame[2].xyz * place.y) * middle + Frame[13].xyz;
        float3 seen = float3(dot(before, Frame[10].xyz), dot(before, Frame[11].xyz), dot(before, Frame[12].xyz));
        float2 there = seen.xy / max(seen.z, 1e-3) * float2(.5, -.5) + .5;
        float there3 = AirSlice(seen.z, Frame[10].w, Frame[11].w);
        if (seen.z > 0 && all(there >= 0) && all(there <= 1) && there3 >= 0 && there3 <= size.z)
            light = lerp(light, ReadAir(Earlier, Smooth, there, there3 - .5, size), Frame[6].w);
    }
    Air[id.xy] = light;
}
