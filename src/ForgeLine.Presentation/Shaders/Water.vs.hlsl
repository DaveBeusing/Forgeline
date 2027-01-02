#include "Water.hlsli"
cbuffer WaterFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 SceneLightDirectionIntensity;
    float4 SceneDirectionalColorAmbientIntensity;
    float4 SceneAmbientColorExposure;
    float2 SceneGroundAmbientToneMapping;
    float2 DepthRange;
    float4 CameraPosition;
    // Two waves of pictures: how far each has moved along the flow in seconds, and the share of the second.
    // W runs from zero to one while a wave of the sea rolls in.
    float4 Drift;
    float4 WaterColor;
};

struct VertexInput
{
    // Place and share of sunlight that reaches it past the walls of the gorge.
    float4 Place : POSITION;
    // Speed of the water, foam, haze beyond the border of the map.
    float4 Flow : TEXCOORD0;
    // Ripples: place, age in seconds, strength.
    float4 Ripples[RIPPLES] : RIPPLE;
};

WaterVertex VSMain(VertexInput input)
{
    WaterVertex output = (WaterVertex)0;
    output.Position = mul(float4(input.Place.xyz, 1), ViewProjection);
    output.World = input.Place;
    output.Flow = input.Flow;
    output.View = CameraPosition.xyz - input.Place.xyz;
    output.Light = SceneLightDirectionIntensity;
    output.DirectionalAmbient = SceneDirectionalColorAmbientIntensity;
    output.AmbientExposure = SceneAmbientColorExposure;
    output.GroundToneRange = float4(SceneGroundAmbientToneMapping, DepthRange);
    output.Drift = Drift;
    output.Color = WaterColor;
    output.Ripples = input.Ripples;
#if SCENE_REFLECTIONS
    output.CameraX = ViewProjection._11_21_31_41;
    output.CameraY = ViewProjection._12_22_32_42;
    output.CameraW = ViewProjection._14_24_34_44;
#endif
    return output;
}
