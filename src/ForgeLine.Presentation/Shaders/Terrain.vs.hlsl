#include "PbrTransforms.hlsli"

cbuffer TerrainFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    uint DebugFlags;
    float3 CameraPosition;
    float4 SceneLightDirectionIntensity;
    float4 SceneDirectionalColorAmbientIntensity;
    float4 SceneAmbientColorExposure;
    float2 SceneGroundAmbientToneMapping;
};

struct VertexInput
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float2 LocalUv : TEXCOORD0;
    float4 MacroTint : COLOR0;
    uint4 Chunk : CHUNK0;                 // x: control texture, y: packed palette slots
    uint4 LayerMaterials : CHUNK1;        // numbers in the material table
    float4 LayerUvScale01 : CHUNK2;
    float4 LayerUvScale23 : CHUNK3;
    uint4 LayerBaseColorPacked : CHUNK4;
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
    nointerpolation uint4 LayerMaterials : TEXCOORD8;
    nointerpolation uint2 Chunk : TEXCOORD9;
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
    output.WorldView = CameraPosition - input.Position;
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
        input.LayerUvScale01;
    output.LayerUvScale23 =
        input.LayerUvScale23;
    output.LayerBaseColorPacked =
        input.LayerBaseColorPacked;
    output.LayerMaterials =
        input.LayerMaterials;
    output.Chunk =
        input.Chunk.xy;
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
