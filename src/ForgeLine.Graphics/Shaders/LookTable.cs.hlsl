#include "SceneColor.hlsli"
#include "LookTable.hlsli"
cbuffer Constants : register(b0) { float4 Settings; float4 Balance; float4 ShadowLook; float4 HighlightLook; };
RWTexture2D<float4> Target : register(u0, space1);

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint size = uint(TableSize);
    float3 value = TableValue(float3(id.x % size, id.y, id.x / size) / (TableSize - 1));
    Target[id.xy] = float4(Encode(Grade(value, Settings, Balance, ShadowLook, HighlightLook)), 1);
}
