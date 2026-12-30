// Turns the scene into display colors: ambient occlusion, haze, lit air, exposure, glow and the color table, in this order.
#include "Depth.hlsli"
#include "SceneColor.hlsli"
#include "LookTable.hlsli"
#include "WideRange.hlsli"
#if AIR
#include "AirVolume.hlsli"
#endif
cbuffer Constants : register(b0) {
    float4 Settings; float4 R0; float4 R1; float4 R2; float4 R3;
    float4 Camera; float4 ColorDensity; float4 Fog;
    float GlowStrength; float GlowLimit; float Adapts; float Shifted;
    uint2 Size;
    // Brightest light of the display, where ordinary white is one.
    float WidePeak; float Unused;
#if AIR
    // Nearest distance, slices per doubling of the distance, and one if this frame has lit air.
    float4 AirRange; uint4 AirSize;
#endif
};
StructuredBuffer<float> Eye : register(t0);
Texture2D<float4> Scene : register(t0, space1);
Texture2D<float3> Glow : register(t1, space1);
Texture2D<float4> Colors : register(t2, space1);
#if ATMOSPHERE
Texture2D<float> Depth : register(t3, space1);
#endif
#if OCCLUSION
#include "SceneShade.hlsli"
#if ATMOSPHERE
Texture2D<float2> Occlusion : register(t4, space1);
#else
Texture2D<float2> Occlusion : register(t3, space1);
#endif
#if AIR
Texture2D<float4> Air : register(t5, space1);
#endif
// Alpha holds the share of sky light. Particles may move an authored value towards zero.
bool Authored(float alpha) { return alpha <= -1; }
#else
#if AIR
Texture2D<float4> Air : register(t4, space1);
#endif
bool Authored(float alpha) { return alpha < 0; }
#endif
#if WIDE
RWTexture2D<float4> Target : register(u0, space1);
#else
RWTexture2D<unorm float4> Target : register(u0, space1);
#endif
SamplerState Smooth : register(s0);

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    if (any(id.xy >= Size)) return;
    float4 scene = Scene.Load(uint3(id.xy, 0));
    // Colors that already fit the display stay exact. Alpha zero tells the last pass.
    if (Authored(scene.a)) { Target[id.xy] = float4(scene.rgb, 0); return; }
    float3 value = scene.rgb;
#if OCCLUSION
    value = ShadeScene(scene, Occlusion.Load(uint3(id.xy, 0)));
#endif
    float2 place = (id.xy + .5) / Size;
#if ATMOSPHERE
    float depth = Shifted > 0 ? DepthInside(Depth, int2(id.xy), int2(Size)) : Depth.Load(uint3(id.xy, 0));
    if (Settings.z > .5) {
        float4 world = mul(float4(place * float2(2, -2) + float2(-1, 1), depth, 1), float4x4(R0, R1, R2, R3));
        if (!ShowsNothing(depth) && abs(world.w) > 0.000001)
            value = lerp(value, ColorDensity.rgb, HazeOpacity(world.xyz / world.w, Settings.w, Camera.xyz, ColorDensity.w, Fog));
#if AIR
        // The sky lies behind all of it.
        if (AirRange.z > .5) {
            float slice = AirSlice(1 / max(world.w, 1e-6), AirRange.x, AirRange.y) - 1;
            float4 air = lerp(float4(0, 0, 0, 1), ReadAir(Air, Smooth, place, slice, AirSize), saturate(slice + 1));
            value = value * air.a + air.rgb;
        }
#endif
    }
#endif
    value *= Settings.x * (Adapts > 0 ? exp2(Eye[0]) : 1);
    if (GlowStrength > 0) {
        // However many fires burn, the glow adds no more light than this limit.
        float3 glow = Glow.SampleLevel(Smooth, place, 0);
        value += glow * (GlowStrength * GlowLimit / (GlowLimit + Luma(glow)));
    }
#if WIDE
    // Alpha holds how much brighter than the ordinary picture this place gets.
    Target[id.xy] = float4(LookUp(Colors, Smooth, value), WideGain(value, Settings.y, WidePeak));
#else
    Target[id.xy] = float4(LookUp(Colors, Smooth, value), 1);
#endif
}
