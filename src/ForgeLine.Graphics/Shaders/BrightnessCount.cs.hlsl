#include "Brightness.hlsli"
cbuffer Constants : register(b0) { uint2 SceneSize; uint2 Samples; };
Texture2D<float4> Scene : register(t0, space1);
RWStructuredBuffer<uint> Bins : register(u0);

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    float4 scene = Scene.Load(uint3((id.xy * 2 + 1) * SceneSize / (Samples * 2), 0));
    // Colors of the interface and the empty background say nothing about the light.
    if (scene.a < 0 || any(!isfinite(scene.rgb))) return;
    float stops = log2(max(dot(scene.rgb, float3(.2126, .7152, .0722)), 1e-6));
    float place = clamp((stops - DarkestStop) / StopsPerBin, 0, BinCount - 1.001);
    uint bin = uint(place), upper = uint(round(frac(place) * SampleWeight)), before;
    InterlockedAdd(Bins[bin], SampleWeight - upper, before);
    InterlockedAdd(Bins[bin + 1], upper, before);
}
