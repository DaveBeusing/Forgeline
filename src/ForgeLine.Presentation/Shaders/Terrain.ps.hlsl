#include "SceneShadow.hlsli"
#include "PbrLighting.hlsli"
#include "MaterialTable.hlsli"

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
    nointerpolation uint4 LayerMaterials : TEXCOORD8;
    nointerpolation uint2 Chunk : TEXCOORD9;  // control texture, packed palette slots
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

#include "TerrainSurface.hlsli"

float4 PSMain(PixelInput input) : SV_Target0
{
    // One draw is one chunk, so these numbers are the same for all its pixels.
    uint paletteSlots = input.Chunk.y;
    float4 weights =
        NormalizeWeights(
            Textures[input.Chunk.x].Sample(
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
                paletteSlots &
                0xffu) *
                weights.x +
            PaletteColor(
                (paletteSlots >>
                 8) &
                0xffu) *
                weights.y +
            PaletteColor(
                (paletteSlots >>
                 16) &
                0xffu) *
                weights.z +
            PaletteColor(
                (paletteSlots >>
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
    weights = RoughenTerrainEdges(worldXZ, weights, paletteSlots);
    float3 texturePosition = BreakTerrainTiling(input.WorldPosition);
    Material material0 = Materials[input.LayerMaterials.x];
    Material material1 = Materials[input.LayerMaterials.y];
    Material material2 = Materials[input.LayerMaterials.z];
    Material material3 = Materials[input.LayerMaterials.w];
    TerrainSurface layer0 = SampleTerrainSurface(material0,
        texturePosition, geometricNormal, input.LayerUvScale01.xy, paletteSlots & 255,
        weights.x, dx, dy, tangent, bitangent);
    TerrainSurface layer1 = SampleTerrainSurface(material1,
        texturePosition, geometricNormal, input.LayerUvScale01.zw, (paletteSlots >> 8) & 255,
        weights.y, dx, dy, tangent, bitangent);
    TerrainSurface layer2 = SampleTerrainSurface(material2,
        texturePosition, geometricNormal, input.LayerUvScale23.xy, (paletteSlots >> 16) & 255,
        weights.z, dx, dy, tangent, bitangent);
    TerrainSurface layer3 = SampleTerrainSurface(material3,
        texturePosition, geometricNormal, input.LayerUvScale23.zw, (paletteSlots >> 24) & 255,
        weights.w, dx, dy, tangent, bitangent);
    float3 base0 = layer0.Color * UnpackRgb10(input.LayerBaseColorPacked.x);
    float3 base1 = layer1.Color * UnpackRgb10(input.LayerBaseColorPacked.y);
    float3 base2 = layer2.Color * UnpackRgb10(input.LayerBaseColorPacked.z);
    float3 base3 = layer3.Color * UnpackRgb10(input.LayerBaseColorPacked.w);
    float footprint = max(length(dx.xz), length(dy.xz));
    // The vertex color carries brightness (x), the direction of the rows (yz) and wetness or stubble (w).
    TerrainRows rows = FieldRows(worldXZ, input.MacroTint, footprint);
    weights = WorkTerrainSoil(worldXZ, weights, rows, input.MacroTint.w, paletteSlots);
    weights = BlendTerrainHeights(weights, float4(layer0.Orm.b, layer1.Orm.b, layer2.Orm.b, layer3.Orm.b), footprint);
    float3 blendedNormal = normalize(layer0.Normal * weights.x + layer1.Normal * weights.y
        + layer2.Normal * weights.z + layer3.Normal * weights.w);
    float3 orm = layer0.Orm * weights.x + layer1.Orm * weights.y + layer2.Orm * weights.z + layer3.Orm * weights.w;

    float roughnessFactor = dot(float4(material0.Roughness, material1.Roughness, material2.Roughness, material3.Roughness), weights);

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

    ApplyTerrainVariation(worldXZ, weights, paletteSlots, color);
    ApplyTerrainMicroDetail(input.WorldPosition, dx, dy, color, blendedNormal);
    ApplyTerrainRows(rows, weights, paletteSlots, color, blendedNormal, roughness);
    ApplyTerrainWater(worldXZ, input.MacroTint.w, orm.b, rows.Ridge * rows.Strength, weights, paletteSlots, geometricNormal,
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
    color = lerp(color, float3(material0.Metallic, material1.Metallic, material2.Metallic), saturate((-1 - input.MacroTint.w) / 8));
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
