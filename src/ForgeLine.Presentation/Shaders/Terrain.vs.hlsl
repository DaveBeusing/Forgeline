#include "PbrTransforms.hlsli"

cbuffer TerrainFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    uint DebugFlags;
    float CameraX;
    uint PackedPaletteSlots;
    float CameraY;
    float4 LayerUvScale01;
    float4 LayerUvScale23;
    uint4 LayerBaseColorPacked;
    uint4 LayerSurfacePacked;
    float4 SceneLightDirectionIntensity;
    float4 SceneDirectionalColorAmbientIntensity;
    float4 SceneAmbientColorExposure;
    float2 SceneGroundAmbientToneMapping;
    float CameraZ;
};

struct VertexInput
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float2 LocalUv : TEXCOORD0;
    float4 MacroTint : COLOR0;
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float3 WorldPosition : TEXCOORD0;
    float3 WorldView : TEXCOORD14;
    float3 Normal : TEXCOORD1;
    float2 LocalUv : TEXCOORD2;
    float DebugChunks : TEXCOORD3;
    float4 MacroTint : COLOR0;
    nointerpolation float DebugMode : TEXCOORD4;
    nointerpolation float4 LayerUvScale01 : TEXCOORD5;
    nointerpolation float4 LayerUvScale23 : TEXCOORD6;
    nointerpolation uint4 LayerBaseColorPacked : TEXCOORD7;
    nointerpolation uint4 LayerSurfacePacked : TEXCOORD8;
    nointerpolation uint PackedPaletteSlots : TEXCOORD9;
    nointerpolation float4 SceneLight : TEXCOORD10;
    nointerpolation float4 SceneDirectionalAmbient : TEXCOORD11;
    nointerpolation float4 SceneAmbientExposure : TEXCOORD12;
    nointerpolation float2 SceneGroundTone : TEXCOORD13;
};

VertexOutput VSMain(VertexInput input)
{
    VertexOutput output;
    output.Position =
        mul(
            float4(
                input.Position,
                1.0f),
            ViewProjection);
    output.WorldPosition =
        input.Position;
    output.WorldView = float3(CameraX, CameraY, CameraZ) - input.Position;
    output.Normal =
        input.Normal;
    output.LocalUv =
        input.LocalUv;
    output.DebugChunks =
        (DebugFlags & 1) != 0 ? 1.0f : 0.0f;
    output.MacroTint =
        input.MacroTint;
    output.DebugMode =
        // The fraction carries the overview muting; the mode checks round it away.
        float((DebugFlags >> 1) & 0x7fu) +
        float((DebugFlags >> 8) & 0xffu) / 1024.0f;
    output.LayerUvScale01 =
        LayerUvScale01;
    output.LayerUvScale23 =
        LayerUvScale23;
    output.LayerBaseColorPacked =
        LayerBaseColorPacked;
    output.LayerSurfacePacked =
        LayerSurfacePacked;
    output.PackedPaletteSlots =
        PackedPaletteSlots;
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
