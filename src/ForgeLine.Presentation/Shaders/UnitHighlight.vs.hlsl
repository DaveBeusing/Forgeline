cbuffer HighlightFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 Camera;
};
#ifdef POSED
#include "Posing.hlsli"
#endif
struct Input
{
    float3 Position : POSITION;
    float4 R0 : INSTANCEWORLD0; float4 R1 : INSTANCEWORLD1;
    float4 R2 : INSTANCEWORLD2; float4 R3 : INSTANCEWORLD3;
    float4 Color : INSTANCECOLOR0;
    float4 Placement : INSTANCEMATERIAL0; // xy: offset in clip space, z: depth tolerance in meters
#ifdef POSED
    uint2 Influence : SKININFLUENCE; uint2 Pose : INSTANCEPOSE;
#endif
};
struct Output { float4 Position : SV_Position; nointerpolation float4 Color : COLOR0; };
Output VSMain(Input input)
{
    Output output;
#ifdef POSED
    input.Position = mul(PoseAt(input.Pose.x, input.Influence), float4(input.Position, 1));
#endif
    float4 world = mul(float4(input.Position, 1), float4x4(input.R0, input.R1, input.R2, input.R3));
    float4 position = mul(world, ViewProjection);
    // Compare depth as if the unit stood slightly closer. Ground under wheels and small overlaps
    // then hide nothing.
    float3 view = Camera.xyz - world.xyz;
    float viewLength = max(length(view), 0.001f);
    float pull = min(input.Placement.z, viewLength * 0.5f);
    float4 closer = mul(float4(world.xyz + view / viewLength * pull, 1), ViewProjection);
    position.z = closer.z / max(closer.w, 0.0001f) * position.w;
    position.xy += input.Placement.xy * position.w;
    output.Position = position;
    output.Color = input.Color;
    return output;
}
