#include "TemporalBlend.hlsli"
cbuffer Constants : register(b0) { float4 R0; float4 R1; float4 R2; float4 R3; float4 Size; float4 Blend; float4 Window; };
Output VSMain(uint id : SV_VertexID) {
    Output o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.Position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    o.R0 = R0; o.R1 = R1; o.R2 = R2; o.R3 = R3; o.Size = Size; o.Blend = Blend;
#if ENLARGE
    o.Window = Window;
#endif
    return o;
}
