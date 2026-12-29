// First step of the glow: half the size of the scene, and bright places count far more than dim ones.
cbuffer Constants : register(b0) { uint2 SourceSize; uint2 TargetSize; float Exposure; float Knee; float Brightest; };
Texture2D<float4> Scene : register(t0, space1);
RWTexture2D<float3> Target : register(u0, space1);

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    if (any(id.xy >= TargetSize)) return;
    float3 sum = 0; float total = 0;
    for (uint i = 0; i < 4; i++) {
        float4 scene = Scene.Load(uint3(min(id.xy * 2 + uint2(i & 1, i >> 1), SourceSize - 1), 0));
        // A single glaring pixel would flicker as soon as it moves, so it counts less within its group.
        float3 color = scene.a < 0 || any(!isfinite(scene.rgb)) ? 0 : max(scene.rgb, 0) * Exposure;
        float luma = dot(color, float3(.2126, .7152, .0722));
        color *= min(1, Brightest / max(luma, 1e-4));
        luma = min(luma, Brightest);
        float share = 1 / (1 + luma);
        // Grows smoothly from nothing. A fixed limit would switch glow on and off with every small change of light.
        sum += color * (luma * luma / (luma * luma + Knee * Knee)) * share; total += share;
    }
    Target[id.xy] = sum / total;
}
