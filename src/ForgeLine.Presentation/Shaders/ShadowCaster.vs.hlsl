cbuffer ShadowCaster : register(b0) { row_major float4x4 ViewProjection; };
#ifdef POSED
#include "Posing.hlsli"
#endif
struct Input
{
    float3 Position : POSITION;
#ifdef FOLIAGE
    float2 Uv : TEXCOORD0;
#endif
#if INSTANCED
    float4 R0 : INSTANCEWORLD0; float4 R1 : INSTANCEWORLD1; float4 R2 : INSTANCEWORLD2; float4 R3 : INSTANCEWORLD3;
#endif
#ifdef POSED
    uint2 Influence : SKININFLUENCE; uint2 Pose : INSTANCEPOSE;
#endif
};
struct Output
{
    float4 Position : SV_Position;
#ifdef FOLIAGE
    float2 Uv : TEXCOORD0;
#endif
};
Output VSMain(Input input)
{
    float4 position = float4(input.Position, 1);
#ifdef POSED
    position.xyz = mul(PoseAt(input.Pose.x, input.Influence), position);
#endif
#if INSTANCED
    position = mul(position, float4x4(input.R0, input.R1, input.R2, input.R3));
#endif
    Output output;
    output.Position = mul(position, ViewProjection);
#ifdef FOLIAGE
    output.Uv = input.Uv;
#endif
    return output;
}
