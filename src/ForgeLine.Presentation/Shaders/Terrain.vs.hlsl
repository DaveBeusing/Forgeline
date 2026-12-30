#include "PbrTransforms.hlsli"
#include "MaterialTable.hlsli"
#include "TerrainPatch.hlsli"

cbuffer TerrainFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    uint DebugFlags;
    float3 CameraPosition;
    float4 SceneLightDirectionIntensity;
    float4 SceneDirectionalColorAmbientIntensity;
    float4 SceneAmbientColorExposure;
    float2 SceneGroundAmbientToneMapping;
    float2 HeightScale;    // lowest height, range
    float4 Levels;         // see TerrainPoint
    float2 MapEnd;
    float2 MaterialEnd;    // from here to there the color of the next level takes the place of the materials
#if WET_REFLECTION
    float2 DepthRange;     // see ViewDistance
#endif
};

struct VertexInput
{
    TerrainPatch Patch;
    uint4 LayerMaterials : PATCH4;        // numbers in the material table
    float4 LayerUvScale01 : PATCH5;
    float4 LayerUvScale23 : PATCH6;
    uint4 LayerBaseColorPacked : PATCH7;
    uint4 Palette : PATCH8;               // slots of the palette, meters by which this level and the next one lie too high
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float3 WorldPosition : TEXCOORD0;
    float3 WorldView : TEXCOORD14;
    nointerpolation float4 Tile : TEXCOORD1;
    nointerpolation uint4 TileTextures : TEXCOORD2;
    nointerpolation uint4 Detail : COLOR0;
    nointerpolation float2 Debug : TEXCOORD3;            // border lines, mode with the overview muting in its fraction
    nointerpolation float3 Blend : TEXCOORD4;            // start, end and square of the height of the camera
    nointerpolation float4 LayerUvScale01 : TEXCOORD5;
    nointerpolation float4 LayerUvScale23 : TEXCOORD6;
    nointerpolation uint4 LayerBaseColorPacked : TEXCOORD7;
    nointerpolation uint4 LayerMaterials : TEXCOORD8;
    nointerpolation uint PaletteSlots : TEXCOORD9;
    nointerpolation float4 SceneLight : TEXCOORD10;
    nointerpolation float4 SceneDirectionalAmbient : TEXCOORD11;
    nointerpolation float4 SceneAmbientExposure : TEXCOORD12;
    nointerpolation float2 SceneGroundTone : TEXCOORD13;
#if WET_REFLECTION
    nointerpolation float4 CameraX : TEXCOORD15;
    nointerpolation float4 CameraY : TEXCOORD16;
    nointerpolation float4 CameraW : TEXCOORD17;
    nointerpolation float2 DepthRange : TEXCOORD18;
#endif
};

// Coarse ground cuts off hollows and would hide a road in them. So its depth is that of the lowest ground it may stand for.
// The picture of the ground itself does not move.
float TerrainDepth(float4 clip, float3 position, float rise)
{
    if (rise <= 0) return clip.z;
    float3 ray = normalize(position - CameraPosition);
    float4 real = mul(float4(position + ray * (rise / max(-ray.y, .2)), 1), ViewProjection);
    // Never beyond the far plane, where the ground would be cut off.
    return max(real.z / real.w * clip.w, min(clip.z, clip.w * 1e-7));
}

VertexOutput VSMain(VertexInput input)
{
    VertexOutput output;
    float3 position = TerrainPoint(input.Patch, HeightScale, MapEnd, Levels);
    output.Position = mul(float4(position, 1), ViewProjection);
    float2 rise = asfloat(input.Palette.yz);
    output.Position.z = TerrainDepth(output.Position, position, lerp(rise.x, rise.y, TerrainBlend(input.Patch, position.xz, Levels)));
    output.WorldPosition = position;
    output.WorldView = CameraPosition - position;
    output.Tile = input.Patch.Tile;
    output.TileTextures = input.Patch.Textures;
    output.Detail = input.Patch.Detail;
    // The traces take the free bits above the flags.
    output.Detail.x |= input.Palette.w << 12;
    // The fraction carries the overview muting; the mode checks round it away.
    output.Debug = float2(DebugFlags & 1, float((DebugFlags >> 1) & 0x7fu) + float((DebugFlags >> 8) & 0xffu) / 1024.0f);
    bool coarse = (input.Patch.Detail.x & TerrainCoarse) != 0;
    float end = Levels.w * input.Patch.Place.z;
    output.Blend = float3(coarse ? float2(TerrainBlendStart, TerrainBlendStart + TerrainBlendLength) * end : MaterialEnd, Levels.z);
    output.LayerUvScale01 = input.LayerUvScale01;
    output.LayerUvScale23 = input.LayerUvScale23;
    output.LayerBaseColorPacked = input.LayerBaseColorPacked;
    output.LayerMaterials = input.LayerMaterials;
    output.PaletteSlots = input.Palette.x;
    output.SceneLight = SceneLightDirectionIntensity;
    output.SceneDirectionalAmbient = SceneDirectionalColorAmbientIntensity;
    output.SceneAmbientExposure = SceneAmbientColorExposure;
    output.SceneGroundTone = SceneGroundAmbientToneMapping;
#if WET_REFLECTION
    output.CameraX = ViewProjection._11_21_31_41;
    output.CameraY = ViewProjection._12_22_32_42;
    output.CameraW = ViewProjection._14_24_34_44;
    output.DepthRange = DepthRange;
#endif
    return output;
}
