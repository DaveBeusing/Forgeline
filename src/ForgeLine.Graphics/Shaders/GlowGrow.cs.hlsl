// Joins the glow of one size with the wider glow of all smaller sizes.
cbuffer Constants : register(b0) { uint2 WiderSize; uint2 TargetSize; float WiderShare; };
Texture2D<float3> Narrow : register(t0, space1);
Texture2D<float3> Wider : register(t1, space1);
RWTexture2D<float3> Target : register(u0, space1);
SamplerState Smooth : register(s0);

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    if (any(id.xy >= TargetSize)) return;
    float2 place = (id.xy + .5) / TargetSize;
    float3 wide = 0;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
            wide += Wider.SampleLevel(Smooth, place + float2(x, y) / WiderSize, 0) * ((2 - abs(x)) * (2 - abs(y)));
    Target[id.xy] = lerp(Narrow.Load(uint3(id.xy, 0)), wide / 16, WiderShare);
}
