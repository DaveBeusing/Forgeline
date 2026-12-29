#include "SceneShadow.hlsli"
#include "PbrLighting.hlsli"
#include "MaterialTable.hlsli"

struct PixelInput
{
    float4 Position : SV_Position;
    float4 Color : COLOR0;
    float3 WorldPosition : TEXCOORD14;
    float3 WorldView : TEXCOORD15;
    float2 Uv : TEXCOORD0;
    float3 WorldNormal : TEXCOORD1;
    float4 WorldTangent : TEXCOORD2;
    nointerpolation uint Material : TEXCOORD3;
    nointerpolation float UnitLight : TEXCOORD4;
    nointerpolation float4 SceneLight : TEXCOORD5;
    nointerpolation float4 SceneDirectionalAmbient : TEXCOORD6;
    nointerpolation float4 SceneAmbientExposure : TEXCOORD7;
    nointerpolation float2 SceneGroundTone : TEXCOORD8;
#if !defined(FOLIAGE) && !defined(DECAL)
    nointerpolation float3 TeamColor : TEXCOORD9;
#endif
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

#include "FoliageCoverage.hlsli"
#include "LevelFade.hlsli"

float4 PSMain(PixelInput input) : SV_Target0
{
    Material material = Materials[input.Material];
    float2 uv =
        input.Uv *
        material.UvScale + material.UvOffset;
    float4 baseColor =
        VARYING_TEXTURE(material.BaseColor).Sample(
            WorldMaterialSampler,
            uv);
#if !defined(FOLIAGE) && !defined(DECAL)
    // On uniforms the alpha is the share of the own color. The rest is cloth in the color of the team.
    baseColor.rgb *= lerp(1, input.TeamColor, material.TeamColor * (1 - baseColor.a));
    // From far away an armband is less than a pixel wide, so the whole figure leans towards the color of the team.
    static const float TeamTintStart = 50, TeamTintEnd = 110, TeamTintShare = 0.12f;
    baseColor.rgb = lerp(baseColor.rgb, input.TeamColor * 0.7f,
        material.TeamColor * TeamTintShare * smoothstep(TeamTintStart, TeamTintEnd, length(input.WorldView)));
    baseColor.a = max(baseColor.a, material.TeamColor);
#endif
#ifdef DECAL
    clip(baseColor.a * input.Color.a - 0.004f);
#else
    // Ordered coverage preserves transparent sprite edges in
    // the existing depth-tested instanced pass without sorting.
    float levelOpacity = FadeLevel(input.Color.a, input.Position.xy);
    uint2 coveragePixel = uint2(input.Position.xy) & 3;
    float coverageThreshold = CoverageThresholds[coveragePixel.y * 4 + coveragePixel.x];
#ifdef FOLIAGE
    clip(FoliageCoverage(baseColor.a, uv) - coverageThreshold);
#else
    clip(baseColor.a * levelOpacity - coverageThreshold);
#endif
#endif
    float3 tangentNormal =
        VARYING_TEXTURE(material.Normal).Sample(
            WorldMaterialSampler,
            uv).xyz *
        2.0f -
        1.0f;
    float3 orm =
        VARYING_TEXTURE(material.Orm).Sample(
            WorldMaterialSampler,
            uv).rgb;
    float3 emissive =
        VARYING_TEXTURE(material.Emissive).Sample(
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
            material.Roughness);
    float metallic =
        saturate(
            orm.b *
            material.Metallic);
#ifdef FOLIAGE
    // Leaves are never metal. The channel tells leaves from bark.
    LeafShare = orm.b;
    metallic = 0;
#endif
    // Extra sky light that sets units apart from the ground, strongest along their upper outline.
    // Slightly warm, because the sky at dusk and night colors the ground blue.
    // Zero for everything else, and for all when the player turns it off.
    float rim = 1.0f - saturate(dot(worldNormal, PbrNormalize(input.WorldView, worldNormal)));
    // Things that belong to the map carry a trace of light that only marks them, see ScenerySelection.cs.hlsl.
    bool old = input.UnitLight > 0 && input.UnitLight < .00075;
    float3 unitLight =
        (old ? 0 : input.UnitLight) * dot(input.SceneAmbientExposure.rgb, float3(0.2126f, 0.7152f, 0.0722f)) * float3(1.15f, 1.0f, 0.75f) *
        (0.2f * (0.25f + baseColor.rgb) * (0.35f + 0.65f * saturate(worldNormal.y)) +
            3.0f * rim * rim * rim * saturate(worldNormal.y + 0.5f));
#ifdef DECAL
    SnowShare = .35;
#elif defined(FOLIAGE)
    // The pictures of the plants show their snow already.
    SnowShare = .35;
#else
    SnowShare = (1 - material.TeamColor) * (input.UnitLight > 0 && !old ? .55 : 1);
    MossShare = old ? 1 : 0;
#endif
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
            material.EmissiveStrength +
            unitLight,
            input.SceneLight,
            input.SceneDirectionalAmbient,
            input.SceneAmbientExposure,
            input.SceneGroundTone,
            input.WorldPosition, input.WorldView);

#ifdef FOLIAGE
    float opacity = 1;
#elif defined(DECAL)
    float opacity = baseColor.a * input.Color.a;
#else
    float opacity = baseColor.a * levelOpacity;
#endif
#if !DECAL
    opacity = SURFACE_ALPHA(opacity);
#endif
    return float4(color, opacity);
}
