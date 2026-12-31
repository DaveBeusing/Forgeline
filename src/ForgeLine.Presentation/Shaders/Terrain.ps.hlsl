// The ground has its own materials for snow.
#define GROUND_SURFACE 1
#include "SceneShadow.hlsli"
#include "PbrLighting.hlsli"
#include "MaterialTable.hlsli"
#include "SurfaceMarks.hlsli"

struct PixelInput
{
    float4 Position : SV_Position;
    float3 WorldPosition : TEXCOORD0;
    float3 WorldView : TEXCOORD14;
    nointerpolation float4 Tile : TEXCOORD1;
    nointerpolation uint4 TileTextures : TEXCOORD2;
    nointerpolation uint4 Detail : COLOR0;
    nointerpolation float2 Debug : TEXCOORD3;
    nointerpolation float3 Blend : TEXCOORD4;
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

float4 NormalizeWeights(float4 weights)
{
    weights =
        max(
            weights,
            0.0f);
    float total =
        dot(
            weights,
            1.0f);

    return total > 0.00001f
        ? weights /
          total
        : float4(
            1.0f,
            0.0f,
            0.0f,
            0.0f);
}

float3 DecodeNormal(float3 encoded)
{
    return normalize(
        encoded *
        2.0f -
        1.0f);
}

float3 PaletteColor(float slot)
{
    float3 seed =
        float3(
            0.19f,
            0.47f,
            0.73f) *
        (slot +
         1.0f);

    return 0.28f +
        0.72f *
        frac(
            seed);
}

float3 UnpackRgb10(uint packed)
{
    return float3(
        packed & 0x3ffu,
        (packed >> 10) & 0x3ffu,
        (packed >> 20) & 0x3ffu) /
        1023.0f;
}

#include "TerrainSurface.hlsli"
#include "TerrainGround.hlsli"

#if WET_REFLECTION
#include "WetGround.hlsli"
#else
float4 PSMain(PixelInput input) : SV_Target0
{
    float2 share = saturate((input.WorldPosition.xz - input.Tile.xy) / input.Tile.z);
    float cells = input.Tile.w;
    uint flags = input.Detail.x;
    bool coarse = (flags & 8) != 0;
    float2 worldXZ = input.WorldPosition.xz;
    float3 dx = ddx(input.WorldPosition);
    float3 dy = ddy(input.WorldPosition);
    float footprint = max(length(dx.xz), length(dy.xz));

    // The share of the next level grows with the distance, and near tiles that are still missing.
    float distance = sqrt(dot(input.WorldView.xz, input.WorldView.xz) + input.Blend.z);
    float next = smoothstep(input.Blend.x, input.Blend.y, distance);
    if (!coarse && input.Detail.y != 0)
    {
        float4 corners = float4(input.Detail.y & 255, (input.Detail.y >> 8) & 255, (input.Detail.y >> 16) & 255, input.Detail.y >> 24) / 255;
        next = max(next, lerp(lerp(corners.x, corners.y, share.x), lerp(corners.z, corners.w, share.x), share.y));
    }
    float2 nextShare = (flags & 4) != 0 ? share : (share + float2(flags & 1, (flags >> 1) & 1)) * .5;
    uint mode = (uint)(input.Debug.y + .5);
    if (mode != 0 && !coarse) next = 0;

    TerrainGround ground = (TerrainGround)0;
    if (next < 1)
    {
        float3 normal = TerrainNormal(input.TileTextures.x, share, cells);
        if (coarse) ground = DistantGround(input.TileTextures.z, share, cells, worldXZ, normal);
        else
        {
            uint paletteSlots = input.PaletteSlots;
            float4 weights = NormalizeWeights(VARYING_TEXTURE(input.Detail.z).SampleGrad(ClampSampler, TerrainTexel(share, 32), dx.xz / input.Tile.z, dy.xz / input.Tile.z));
            if (mode >= 1 && mode <= 4) return float4(weights[mode - 1].xxx, DEBUG_ALPHA);
            if (mode >= 5)
                return float4(PaletteColor(paletteSlots & 0xffu) * weights.x + PaletteColor((paletteSlots >> 8) & 0xffu) * weights.y +
                    PaletteColor((paletteSlots >> 16) & 0xffu) * weights.z + PaletteColor((paletteSlots >> 24) & 0xffu) * weights.w, DEBUG_ALPHA);
            ground = NearGround(input, share, worldXZ, dx, dy, footprint, normal, weights, paletteSlots);
        }
    }
    if (next > 0)
    {
        TerrainGround distant = DistantGround(input.TileTextures.w, nextShare, cells, worldXZ, TerrainNormal(input.TileTextures.y, nextShare, cells));
        ground.Color = lerp(ground.Color, distant.Color, next);
        ground.Normal = lerp(ground.Normal, distant.Normal, next);
        ground.Geometric = lerp(ground.Geometric, distant.Geometric, next);
        ground.Occlusion = lerp(ground.Occlusion, distant.Occlusion, next);
        ground.Roughness = lerp(ground.Roughness, distant.Roughness, next);
    }

    uint traces = input.Detail.x >> 12;
    [branch] if (traces != 0) ApplyTraces(traces - 1, share, worldXZ, dx.xz / input.Tile.z, dy.xz / input.Tile.z, footprint, ground);

#if SURFACE_MARKS
    [branch] if (LocalLightSlices.w > 0)
    {
        MarkedSurface marked = { ground.Color, normalize(ground.Normal), ground.Roughness, ground.Occlusion };
        ApplySurfaceMarks(input.WorldPosition, input.WorldView, dx, dy, normalize(ground.Geometric), 1, marked);
        ground.Color = marked.Color; ground.Normal = marked.Normal; ground.Roughness = marked.Roughness; ground.Occlusion = marked.Occlusion;
    }
#endif

    // No ground is metal. The third channel of its textures holds the height instead.
    float3 color = ApplySceneLighting(ground.Color, normalize(ground.Normal), normalize(ground.Geometric), ground.Occlusion, ground.Roughness, 0, 0,
        input.SceneLight, input.SceneDirectionalAmbient, input.SceneAmbientExposure, input.SceneGroundTone, input.WorldPosition, input.WorldView);

    // Quieter ground behind the overview symbols; markings and lines keep their color.
    color = lerp(color, dot(color, float3(0.2126f, 0.7152f, 0.0722f)) * float3(0.62f, 0.68f, 0.72f), 0.65f * saturate(frac(input.Debug.y) * 1024.0f / 255.0f));

#ifdef LANDSCAPE
    // The metal shares are free, because no ground is metal. They bring the color of the haze.
    color = lerp(color, float3(Materials[input.LayerMaterials.x].Metallic, Materials[input.LayerMaterials.y].Metallic, Materials[input.LayerMaterials.z].Metallic), ground.Haze);
#endif

    if (input.Debug.x > 0.5f && min(min(share.x, 1 - share.x), min(share.y, 1 - share.y)) < 0.0125f)
        return float4(1.0f, 0.55f, 0.08f, DEBUG_ALPHA);

    return float4(color, SURFACE_ALPHA(1.0f));
}
#endif
