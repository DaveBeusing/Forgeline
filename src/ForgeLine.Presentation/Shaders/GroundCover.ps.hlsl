#include "SceneShadow.hlsli"
#include "PbrLighting.hlsli"

struct PixelInput
{
    float4 Position : SV_Position;
    float3 Color : COLOR0;
    float3 WorldPosition : TEXCOORD0;
    float3 WorldView : TEXCOORD1;
    float3 Normal : TEXCOORD2;
    float Open : TEXCOORD3;
    nointerpolation float4 SceneLight : TEXCOORD4;
    nointerpolation float4 SceneDirectionalAmbient : TEXCOORD5;
    nointerpolation float4 SceneAmbientExposure : TEXCOORD6;
    nointerpolation float2 SceneGroundTone : TEXCOORD7;
};

float4 PSMain(PixelInput input) : SV_Target0
{
    // Stalks look out of the snow. Only a little of it stays on them.
    SnowShare = .25;
    // Sunlight is blocked between the blades like sky light, because the cover casts no shadow map.
    float3 color = ApplySceneLighting(input.Color * input.Open, input.Normal, 1, .95, 0, 0,
        input.SceneLight, input.SceneDirectionalAmbient, input.SceneAmbientExposure, input.SceneGroundTone,
        input.WorldPosition, input.WorldView);
    return float4(color, SURFACE_ALPHA(1));
}
