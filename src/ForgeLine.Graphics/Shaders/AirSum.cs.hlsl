// Adds the cells up along the view. Every cell then holds the light of the air before its far side and what still shows behind it.
#include "AirVolume.hlsli"
StructuredBuffer<float4> Frame : register(t0);
Texture2D<float4> Air : register(t0, space1);
RWTexture2D<float4> Sum : register(u0, space1);

static const float mostDimmed = .3;

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint4 size = asuint(Frame[9]);
    if (any(id.xy >= size.xy)) return;
    float2 place = (id.xy + .5) / size.xy;
    float stretch = length(Frame[0].xyz + Frame[1].xyz * place.x + Frame[2].xyz * place.y);
    float strongest = Frame[13].w, mostCover = Frame[12].w, edge = Frame[0].w * stretch, growth = exp2(1 / Frame[1].w);
    float3 light = 0;
    float shows = 1;
    [loop] for (uint slice = 0; slice < size.z; slice++) {
        uint2 texel = uint2(AirTile(slice, size.w)) * size.xy + id.xy;
        float4 air = Air.Load(uint3(texel, 0));
        float next = edge * growth, depth = (next - edge) * air.a, left = exp(-depth);
        light += shows * air.rgb * (next - edge) * (depth > 1e-4 ? (1 - left) / depth : 1);
        shows *= left; edge = next;
        // However dense the air, units behind it stay readable.
        float cover = mostCover * (1 - exp(-(1 - shows) / mostCover));
        float bright = dot(light, float3(.2126, .7152, .0722));
        // Air in the shadow dims everything behind it by the same share, so dark units lose none of their contrast.
        float dimmed = mostDimmed * (1 - exp(min(bright, 0) / (mostDimmed * strongest)));
        Sum[texel] = float4(max(light, 0) * (strongest / (strongest + max(bright, 0))), (1 - cover) * (1 - dimmed));
    }
}
