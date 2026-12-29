cbuffer ShadowCaster : register(b0) { row_major float4x4 ViewProjection; };
#ifdef VIEWS
#include "ViewCard.hlsli"
#endif
#ifdef POSED
#include "Posing.hlsli"
#endif
struct Input
{
    float3 Position : POSITION;
#ifdef VIEWS
    float3 Normal : NORMAL;
    float4 Tangent : TANGENT;
#endif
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
    Output output;
#ifdef VIEWS
    // The card turns to the light and shows what the light sees. It stands a little behind the middle, so that the side in the
    // light does not shade itself.
    float3 light = cross(float3(ViewProjection[0][0], ViewProjection[1][0], ViewProjection[2][0]), float3(ViewProjection[0][1], ViewProjection[1][1], ViewProjection[2][1]));
    if (dot(light, float3(ViewProjection[0][2], ViewProjection[1][2], ViewProjection[2][2])) > 0) light = -light;
    ViewCard card = TurnCard(input.Position, input.Normal, input.Tangent, float3x3(input.R0.xyz, input.R1.xyz, input.R2.xyz), input.R3.xyz, normalize(light), true);
    output.Position = mul(float4(card.Place - card.Toward * .3, 1), ViewProjection);
    output.Uv = input.Uv + (PickView(card.View, card.Count, .5) + card.Local) * card.Picture;
#else
    float4 position = float4(input.Position, 1);
#ifdef POSED
    position.xyz = mul(PoseAt(input.Pose.x, input.Influence), position);
#endif
#if INSTANCED
    position = mul(position, float4x4(input.R0, input.R1, input.R2, input.R3));
#endif
    output.Position = mul(position, ViewProjection);
#ifdef FOLIAGE
    output.Uv = input.Uv;
#endif
#endif
    return output;
}
