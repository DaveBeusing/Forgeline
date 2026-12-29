cbuffer MotionFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    row_major float4x4 EarlierViewProjection;
};
#ifdef POSED
#include "Posing.hlsli"
#endif
struct Input
{
    float3 Position : POSITION;
    float4 R0 : INSTANCEWORLD0; float4 R1 : INSTANCEWORLD1;
    float4 R2 : INSTANCEWORLD2; float4 R3 : INSTANCEWORLD3;
    float4 E0 : EARLIERWORLD0; float4 E1 : EARLIERWORLD1;
    float4 E2 : EARLIERWORLD2; float4 E3 : EARLIERWORLD3;
#ifdef POSED
    uint2 Influence : SKININFLUENCE; uint2 Pose : INSTANCEPOSE;
#endif
};
struct Output { float4 Position : SV_Position; float3 Now : TEXCOORD0; float3 Earlier : TEXCOORD1; };
Output VSMain(Input input)
{
    Output output;
    float3 earlier = input.Position;
#ifdef POSED
    earlier = mul(PoseAt(input.Pose.y, input.Influence), float4(input.Position, 1));
    input.Position = mul(PoseAt(input.Pose.x, input.Influence), float4(input.Position, 1));
#endif
    float4 position = mul(mul(float4(input.Position, 1), float4x4(input.R0, input.R1, input.R2, input.R3)), ViewProjection);
    output.Now = position.xyw;
    output.Earlier = mul(mul(float4(earlier, 1), float4x4(input.E0, input.E1, input.E2, input.E3)), EarlierViewProjection).xyw;
    // The surface is already in the depth buffer. Slightly closer, it passes the comparison with itself.
    position.z *= 1.001f;
    output.Position = position;
    return output;
}
