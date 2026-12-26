#include "PbrTransforms.hlsli"

cbuffer InstanceFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 SceneLightDirectionIntensity;
    float4 SceneDirectionalColorAmbientIntensity;
    float4 SceneAmbientColorExposure;
    float2 SceneGroundAmbientToneMapping;
    float2 FramePadding;
    float3 CameraPosition;
};

struct VertexInput
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float4 WorldRow0 : INSTANCEWORLD0;
    float4 WorldRow1 : INSTANCEWORLD1;
    float4 WorldRow2 : INSTANCEWORLD2;
    float4 WorldRow3 : INSTANCEWORLD3;
    float4 Color : INSTANCECOLOR0;
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float4 Color : COLOR0;
    float3 WorldPosition : TEXCOORD14;
    float3 WorldView : TEXCOORD15;
    float3 WorldNormal : TEXCOORD0;
    nointerpolation float4 SceneLight : TEXCOORD1;
    nointerpolation float4 SceneDirectionalAmbient : TEXCOORD2;
    nointerpolation float4 SceneAmbientExposure : TEXCOORD3;
    nointerpolation float2 SceneGroundTone : TEXCOORD4;
};

VertexOutput VSMain(VertexInput input)
{
    VertexOutput output;
    row_major float4x4 world =
        float4x4(
            input.WorldRow0,
            input.WorldRow1,
            input.WorldRow2,
            input.WorldRow3);
    float4 worldPosition =
        mul(
            float4(
                input.Position,
                1.0f),
            world);
    float3x3 worldBasis =
        (float3x3)world;

    output.WorldPosition = worldPosition.xyz;
    output.WorldView = CameraPosition - worldPosition.xyz;
    output.Position =
        mul(
            worldPosition,
            ViewProjection);
    output.Color =
        input.Color;
    float orientation;
    output.WorldNormal = PbrTransformNormal(input.Normal, worldBasis, orientation);
    output.SceneLight =
        SceneLightDirectionIntensity;
    output.SceneDirectionalAmbient =
        SceneDirectionalColorAmbientIntensity;
    output.SceneAmbientExposure =
        SceneAmbientColorExposure;
    output.SceneGroundTone =
        SceneGroundAmbientToneMapping;
    return output;
}
