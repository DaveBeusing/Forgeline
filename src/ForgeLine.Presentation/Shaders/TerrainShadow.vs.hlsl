#include "MaterialTable.hlsli"
#include "TerrainPatch.hlsli"

cbuffer TerrainShadow : register(b0)
{
    row_major float4x4 ViewProjection;
    float2 HeightScale;
    float2 MapEnd;
    float4 Levels;
};

float4 VSMain(TerrainPatch patch) : SV_Position
{
    return mul(float4(TerrainPoint(patch, HeightScale, MapEnd, Levels), 1), ViewProjection);
}
