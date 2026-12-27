#include "SceneShadow.hlsli"
#include "PbrLighting.hlsli"

Texture2D BaseColorTexture : register(t0);
Texture2D NormalTexture : register(t1);
Texture2D OrmTexture : register(t2);
Texture2D EmissiveTexture : register(t3);
SamplerState WorldMaterialSampler : register(s0);

struct PixelInput
{
    float4 Position : SV_Position;
    float4 Color : COLOR0;
    float3 WorldPosition : TEXCOORD14;
    float3 WorldView : TEXCOORD15;
    float2 Uv : TEXCOORD0;
    float3 WorldNormal : TEXCOORD1;
    float4 WorldTangent : TEXCOORD2;
    float4 Material0 : TEXCOORD3;
    float4 Material1 : TEXCOORD4;
    nointerpolation float4 SceneLight : TEXCOORD5;
    nointerpolation float4 SceneDirectionalAmbient : TEXCOORD6;
    nointerpolation float4 SceneAmbientExposure : TEXCOORD7;
    nointerpolation float2 SceneGroundTone : TEXCOORD8;
};

float3 BuildFallbackTangent(float3 normal)
{
    float3 axis =
        abs(normal.y) < 0.999f
            ? float3(0.0f, 1.0f, 0.0f)
            : float3(1.0f, 0.0f, 0.0f);
    return normalize(
        cross(
            axis,
            normal));
}

#ifdef FOLIAGE
#include "FoliageCoverage.hlsli"
#endif

float4 PSMain(PixelInput input) : SV_Target0
{
    float2 uv =
        input.Uv *
        input.Material0.xy + input.Material1.yz;
    float4 baseColor =
        BaseColorTexture.Sample(
            WorldMaterialSampler,
            uv);
#ifdef DECAL
    clip(baseColor.a * input.Color.a - 0.004f);
#else
    // Ordered coverage preserves transparent sprite edges in
    // the existing depth-tested instanced pass without sorting.
    static const float coverageThresholds[16] = {
        0.03125f, 0.53125f, 0.15625f, 0.65625f,
        0.78125f, 0.28125f, 0.90625f, 0.40625f,
        0.21875f, 0.71875f, 0.09375f, 0.59375f,
        0.96875f, 0.46875f, 0.84375f, 0.34375f
    };
    uint2 coveragePixel = uint2(input.Position.xy) & 3;
#ifdef FOLIAGE
    // While a plant changes its detail level, both levels share the pixels. A negative share is the rest of the other one.
    uint2 levelPixel = (coveragePixel + uint2(2, 1)) & 3;
    float levelThreshold = coverageThresholds[levelPixel.y * 4 + levelPixel.x];
    clip(input.Color.a >= 0 ? input.Color.a - levelThreshold : levelThreshold + input.Color.a);
    clip(FoliageCoverage(baseColor.a, uv) - coverageThresholds[coveragePixel.y * 4 + coveragePixel.x]);
#else
    clip(baseColor.a * input.Color.a -
        coverageThresholds[coveragePixel.y * 4 + coveragePixel.x]);
#endif
#endif
    float3 tangentNormal =
        NormalTexture.Sample(
            WorldMaterialSampler,
            uv).xyz *
        2.0f -
        1.0f;
    float3 orm =
        OrmTexture.Sample(
            WorldMaterialSampler,
            uv).rgb;
    float3 emissive =
        EmissiveTexture.Sample(
            WorldMaterialSampler,
            uv).rgb;

    float3 normal =
        PbrNormalize(input.WorldNormal, float3(0, 1, 0));
    float3 tangent =
        input.WorldTangent.xyz -
        normal *
        dot(
            normal,
            input.WorldTangent.xyz);
    tangent =
        dot(
            tangent,
            tangent) >
        1e-8f
            ? normalize(tangent)
            : BuildFallbackTangent(
                normal);
    float handedness =
        input.WorldTangent.w < 0.0f
            ? -1.0f
            : 1.0f;
    float3 bitangent =
        normalize(
            cross(
                normal,
                tangent)) *
        handedness;
    float3 worldNormal =
        PbrNormalize(
            tangent *
            tangentNormal.x +
            bitangent *
            tangentNormal.y +
            normal *
            tangentNormal.z, normal);

    float ambientOcclusion =
        saturate(
            orm.r);
    float roughness =
        saturate(
            orm.g *
            input.Material0.z);
    float metallic =
        saturate(
            orm.b *
            input.Material0.w);
#ifdef FOLIAGE
    // Leaves are never metal. The channel tells leaves from bark.
    LeafShare = orm.b;
    metallic = 0;
#endif
    // Extra sky light that sets units apart from the ground, strongest along their upper outline.
    // Slightly warm, because the sky at dusk and night colors the ground blue.
    // Zero for everything else, and for all when the player turns it off.
    float rim = 1.0f - saturate(dot(worldNormal, PbrNormalize(input.WorldView, worldNormal)));
    float3 unitLight =
        input.Material1.w * dot(input.SceneAmbientExposure.rgb, float3(0.2126f, 0.7152f, 0.0722f)) * float3(1.15f, 1.0f, 0.75f) *
        (0.2f * (0.25f + baseColor.rgb) * (0.35f + 0.65f * saturate(worldNormal.y)) +
            3.0f * rim * rim * rim * saturate(worldNormal.y + 0.5f));
    float3 color =
        ApplySceneLighting(
            baseColor.rgb *
            input.Color.rgb,
            worldNormal,
            normal,
            ambientOcclusion,
            roughness,
            metallic,
            emissive *
            input.Material1.x +
            unitLight,
            input.SceneLight,
            input.SceneDirectionalAmbient,
            input.SceneAmbientExposure,
            input.SceneGroundTone,
            input.WorldPosition, input.WorldView);

#ifdef FOLIAGE
    float opacity = 1;
#else
    float opacity = baseColor.a * input.Color.a;
#endif
#if !DECAL
    opacity = SURFACE_ALPHA(opacity);
#endif
    return float4(color, opacity);
}
