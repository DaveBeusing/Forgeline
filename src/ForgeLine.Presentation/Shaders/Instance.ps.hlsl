#include "SceneShadow.hlsli"
#include "PbrLighting.hlsli"
#include "LevelFade.hlsli"

struct PixelInput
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

float4 PSMain(PixelInput input) : SV_Target0
{
    float opacity = FadeLevel(input.Color.a, input.Position.xy);
    float3 color =
        ApplySceneLighting(
            input.Color.rgb,
            input.WorldNormal,
            1.0f,
            0.82f,
            0.0f,
            0.0f,
            input.SceneLight,
            input.SceneDirectionalAmbient,
            input.SceneAmbientExposure,
            input.SceneGroundTone,
            input.WorldPosition, input.WorldView);

    return float4(
        color,
        SURFACE_ALPHA(opacity));
}
