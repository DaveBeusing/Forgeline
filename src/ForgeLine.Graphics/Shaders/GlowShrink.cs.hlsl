// Halves the glow. Thirteen samples in five overlapping groups keep moving lights from flickering.
cbuffer Constants : register(b0) { uint2 SourceSize; uint2 TargetSize; };
Texture2D<float3> Source : register(t0, space1);
RWTexture2D<float3> Target : register(u0, space1);
SamplerState Smooth : register(s0);
float3 At(float2 place, float2 offset) { return Source.SampleLevel(Smooth, place + offset / SourceSize, 0); }

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    if (any(id.xy >= TargetSize)) return;
    float2 place = (id.xy + .5) / TargetSize;
    float3 inner = At(place, float2(-1, -1)) + At(place, float2(1, -1)) + At(place, float2(-1, 1)) + At(place, float2(1, 1));
    float3 corners = At(place, float2(-2, -2)) + At(place, float2(2, -2)) + At(place, float2(-2, 2)) + At(place, float2(2, 2));
    float3 sides = At(place, float2(0, -2)) + At(place, float2(-2, 0)) + At(place, float2(2, 0)) + At(place, float2(0, 2));
    Target[id.xy] = inner * .125 + corners * .03125 + sides * .0625 + At(place, 0) * .125;
}
