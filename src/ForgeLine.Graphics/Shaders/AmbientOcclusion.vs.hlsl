#include "AmbientOcclusion.hlsli"
cbuffer Constants : register(b0) { float4 Projection; float4 Search; };
Output VSMain(uint id : SV_VertexID) {
    Output o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.Position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    o.Projection = Projection; o.Search = Search;
    return o;
}
