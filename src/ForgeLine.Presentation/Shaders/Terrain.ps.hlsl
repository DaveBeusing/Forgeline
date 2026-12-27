#include "SceneShadow.hlsli"
#include "PbrLighting.hlsli"

Texture2D ControlTexture : register(t0);
Texture2D LayerBase0 : register(t1);
Texture2D LayerBase1 : register(t2);
Texture2D LayerBase2 : register(t3);
Texture2D LayerBase3 : register(t4);
Texture2D LayerNormal0 : register(t5);
Texture2D LayerNormal1 : register(t6);
Texture2D LayerNormal2 : register(t7);
Texture2D LayerNormal3 : register(t8);
Texture2D LayerOrm0 : register(t9);
Texture2D LayerOrm1 : register(t10);
Texture2D LayerOrm2 : register(t11);
Texture2D LayerOrm3 : register(t12);

SamplerState WorldMaterialSampler : register(s0);
SamplerState ClampSampler : register(s1);

struct PixelInput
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

float2 UnpackRg16(uint packed)
{
    return float2(
        packed & 0xffffu,
        (packed >> 16) & 0xffffu) /
        65535.0f;
}

#include "TerrainSurface.hlsli"

float4 PSMain(PixelInput input) : SV_Target0
{
    float4 weights =
        NormalizeWeights(
            ControlTexture.Sample(
                ClampSampler,
                saturate(
                    input.LocalUv)));

    if (input.DebugMode >= 0.5f &&
        input.DebugMode < 4.5f)
    {
        int channel =
            (int)round(
                input.DebugMode -
                1.0f);
        float value =
            channel == 0
                ? weights.x
                : channel == 1
                    ? weights.y
                    : channel == 2
                        ? weights.z
                        : weights.w;
        return float4(
            value,
            value,
            value,
            DEBUG_ALPHA);
    }

    if (input.DebugMode >= 4.5f)
    {
        float3 palette =
            PaletteColor(
                input.PackedPaletteSlots &
                0xffu) *
                weights.x +
            PaletteColor(
                (input.PackedPaletteSlots >>
                 8) &
                0xffu) *
                weights.y +
            PaletteColor(
                (input.PackedPaletteSlots >>
                 16) &
                0xffu) *
                weights.z +
            PaletteColor(
                (input.PackedPaletteSlots >>
                 24) &
                0xffu) *
                weights.w;
        return float4(
            palette,
            DEBUG_ALPHA);
    }

    float2 worldXZ =
        input.WorldPosition.xz;
    float3 geometricNormal = PbrNormalize(input.Normal, float3(0, 1, 0));
    float3 tangent = float3(1, 0, 0) - geometricNormal * geometricNormal.x;
    if (dot(tangent, tangent) < .0001) tangent = float3(0, 0, 1) - geometricNormal * geometricNormal.z;
    tangent = normalize(tangent);
    float3 bitangent = -normalize(cross(geometricNormal, tangent));
    float3 dx = ddx(input.WorldPosition);
    float3 dy = ddy(input.WorldPosition);
    weights = RoughenTerrainEdges(worldXZ, weights, input.PackedPaletteSlots);
    float3 texturePosition = BreakTerrainTiling(input.WorldPosition);
    TerrainSurface layer0 = SampleTerrainSurface(LayerBase0, LayerNormal0, LayerOrm0,
        texturePosition, geometricNormal, input.LayerUvScale01.xy,
        dx, dy, tangent, bitangent);
    TerrainSurface layer1 = SampleTerrainSurface(LayerBase1, LayerNormal1, LayerOrm1,
        texturePosition, geometricNormal, input.LayerUvScale01.zw,
        dx, dy, tangent, bitangent);
    TerrainSurface layer2 = SampleTerrainSurface(LayerBase2, LayerNormal2, LayerOrm2,
        texturePosition, geometricNormal, input.LayerUvScale23.xy,
        dx, dy, tangent, bitangent);
    TerrainSurface layer3 = SampleTerrainSurface(LayerBase3, LayerNormal3, LayerOrm3,
        texturePosition, geometricNormal, input.LayerUvScale23.zw,
        dx, dy, tangent, bitangent);
    float3 base0 = layer0.Color * UnpackRgb10(input.LayerBaseColorPacked.x);
    float3 base1 = layer1.Color * UnpackRgb10(input.LayerBaseColorPacked.y);
    float3 base2 = layer2.Color * UnpackRgb10(input.LayerBaseColorPacked.z);
    float3 base3 = layer3.Color * UnpackRgb10(input.LayerBaseColorPacked.w);
    float footprint = max(length(dx.xz), length(dy.xz));
    // The vertex color carries brightness (x), the direction of the rows (yz) and wetness or stubble (w).
    TerrainRows rows = FieldRows(worldXZ, input.MacroTint, footprint);
    weights = WorkTerrainSoil(worldXZ, weights, rows, input.MacroTint.w, input.PackedPaletteSlots);
    weights = BlendTerrainHeights(weights, float4(layer0.Orm.b, layer1.Orm.b, layer2.Orm.b, layer3.Orm.b), footprint);
    float3 blendedNormal = normalize(layer0.Normal * weights.x + layer1.Normal * weights.y
        + layer2.Normal * weights.z + layer3.Normal * weights.w);
    float3 orm = layer0.Orm * weights.x + layer1.Orm * weights.y + layer2.Orm * weights.z + layer3.Orm * weights.w;

    float2 surface0 =
        UnpackRg16(
            input.LayerSurfacePacked.x);
    float2 surface1 =
        UnpackRg16(
            input.LayerSurfacePacked.y);
    float2 surface2 =
        UnpackRg16(
            input.LayerSurfacePacked.z);
    float2 surface3 =
        UnpackRg16(
            input.LayerSurfacePacked.w);
    float roughnessFactor =
        surface0.x *
            weights.x +
        surface1.x *
            weights.y +
        surface2.x *
            weights.z +
        surface3.x *
            weights.w;
    float roughness =
        saturate(
            orm.g *
            roughnessFactor);
    // No ground is metal. The third channel of its textures holds the height instead.
    const float metallic = 0;
    float ao =
        saturate(
            orm.r);

    float3 color =
        (base0 *
            weights.x +
         base1 *
            weights.y +
         base2 *
            weights.z +
         base3 *
            weights.w) *
        input.MacroTint.x;

    ApplyTerrainVariation(worldXZ, weights, input.PackedPaletteSlots, color);
    ApplyTerrainMicroDetail(input.WorldPosition, dx, dy, color, blendedNormal);
    ApplyTerrainRows(rows, weights, input.PackedPaletteSlots, color, blendedNormal, roughness);
    ApplyTerrainWater(worldXZ, input.MacroTint.w, orm.b, rows.Ridge * rows.Strength, weights, input.PackedPaletteSlots, geometricNormal,
        color, blendedNormal, roughness);

    color =
        ApplySceneLighting(
            color,
            blendedNormal,
            geometricNormal,
            ao,
            roughness,
            metallic,
            float3(
                0.0f,
                0.0f,
                0.0f),
            input.SceneLight,
            input.SceneDirectionalAmbient,
            input.SceneAmbientExposure,
            input.SceneGroundTone,
            input.WorldPosition, input.WorldView);

    // Quieter ground behind the overview symbols; markings and lines keep their color.
    color = lerp(color, dot(color, float3(0.2126f, 0.7152f, 0.0722f)) * float3(0.62f, 0.68f, 0.72f), 0.65f * saturate(frac(input.DebugMode) * 1024.0f / 255.0f));

#ifdef LANDSCAPE
    // The metal shares are free, because no ground is metal. They bring the color of the haze.
    color = lerp(color, float3(surface0.y, surface1.y, surface2.y), saturate((-1 - input.MacroTint.w) / 8));
#endif

    if (input.DebugChunks > 0.5f)
    {
        float edgeDistance =
            min(
                min(
                    input.LocalUv.x,
                    1.0f -
                    input.LocalUv.x),
                min(
                    input.LocalUv.y,
                    1.0f -
                    input.LocalUv.y));

        if (edgeDistance < 0.0125f)
        {
            return float4(
                1.0f,
                0.55f,
                0.08f,
                DEBUG_ALPHA);
        }
    }

    return float4(
        color,
        SURFACE_ALPHA(1.0f));
}
