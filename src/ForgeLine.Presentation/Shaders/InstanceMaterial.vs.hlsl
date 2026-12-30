#include "PbrTransforms.hlsli"
#ifdef POSED
#include "Posing.hlsli"
#endif

cbuffer InstanceFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 SceneLightDirectionIntensity;
    float4 SceneDirectionalColorAmbientIntensity;
    float4 SceneAmbientColorExposure;
    float2 SceneGroundAmbientToneMapping;
    uint2 TeamColors;  // own side and enemies, as they appear on the screen, 8 bits per channel
    float3 CameraPosition;
#ifdef FINE_SURFACES
    uint Dust;  // color of the dust on objects, linear, 8 bits per channel
#endif
};

struct VertexInput
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float2 Uv : TEXCOORD0;
    float4 Tangent : TANGENT;
    float4 WorldRow0 : INSTANCEWORLD0;
    float4 WorldRow1 : INSTANCEWORLD1;
    float4 WorldRow2 : INSTANCEWORLD2;
    float4 WorldRow3 : INSTANCEWORLD3;
    float4 Color : INSTANCECOLOR0;
    uint4 Material : INSTANCEMATERIAL0;  // x: number in the material table
    float4 Light : INSTANCEMATERIAL1;    // x: team (0 nobody, 1 own side, 2 enemy) + 4 * damage + 512 * share of the height above the foot, z: height of the object, w: unit light
#ifdef POSED
    uint2 Influence : SKININFLUENCE;
    uint2 Pose : INSTANCEPOSE;           // first joint now and in the last picture
#endif
};

struct VertexOutput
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
    nointerpolation float3 TeamColor : TEXCOORD9;
#ifdef FINE_SURFACES
    float4 Local : TEXCOORD10;  // place on the object in meters, W: height above its foot
    float3 LocalNormal : TEXCOORD11;
    nointerpolation float4 Dust : TEXCOORD12;  // A: damage from 0 to 1
#endif
};

float3 TeamColorOf(uint team)
{
    if (team == 0) return float3(0.16f, 0.16f, 0.15f);
    uint color = team == 1 ? TeamColors.x : TeamColors.y;
    return pow(float3(color & 255, color >> 8 & 255, color >> 16 & 255) / 255, 2.2f);
}

VertexOutput VSMain(VertexInput input)
{
    VertexOutput output;
#ifdef FINE_SURFACES
    float3 size = float3(length(input.WorldRow0.xyz), length(input.WorldRow1.xyz), length(input.WorldRow2.xyz));
    output.Local.xyz = input.Position * size;
    output.LocalNormal = input.Normal / max(size, 1e-4);
#endif
#ifdef POSED
    float3x4 pose = PoseAt(input.Pose.x, input.Influence);
    input.Position = mul(pose, float4(input.Position, 1));
    input.Normal = mul((float3x3)pose, input.Normal);
    input.Tangent.xyz = mul((float3x3)pose, input.Tangent.xyz);
#endif
    row_major float4x4 world =
        float4x4(
            input.WorldRow0,
            input.WorldRow1,
            input.WorldRow2,
            input.WorldRow3);
    float4 worldPosition =
        mul(
            float4(
                input.Position,
                1.0f),
            world);
    float3x3 worldBasis =
        (float3x3)world;

    output.WorldPosition = worldPosition.xyz;
    output.WorldView = CameraPosition - worldPosition.xyz;
    output.Position =
        mul(
            worldPosition,
            ViewProjection);
    output.Color =
        input.Color;
    output.Uv =
        input.Uv;
    float orientation;
    output.WorldNormal = PbrTransformNormal(input.Normal, worldBasis, orientation);
    output.WorldTangent =
        float4(
            mul(
                input.Tangent.xyz,
                worldBasis),
            input.Tangent.w * orientation);
    // A negative unit light marks flat ground objects: their low sides are lit like the ground.
    // They take their shadow from the middle of the mesh box, just above the ground. A side less than
    // a pixel high is thinner than a shadow texel and would otherwise shade itself in dark dashes.
    if (input.Light.w < 0 && output.WorldNormal.y < 0.5f)
    {
        output.WorldNormal = float3(0, 1, 0);
        output.WorldTangent = float4(worldBasis[0], 1);
        output.WorldPosition = mul(float4(input.Position.x, 0, input.Position.z, 1), world).xyz;
    }
    output.Material =
        input.Material.x;
    output.UnitLight =
        max(input.Light.w, 0);
    output.SceneLight =
        SceneLightDirectionIntensity;
    output.SceneDirectionalAmbient =
        SceneDirectionalColorAmbientIntensity;
    output.SceneAmbientExposure =
        SceneAmbientColorExposure;
    output.SceneGroundTone =
        SceneGroundAmbientToneMapping;
    output.TeamColor =
        TeamColorOf(uint(input.Light.x) & 3);
#ifdef FINE_SURFACES
    output.Local.w = worldPosition.y - input.WorldRow3.y + (uint(input.Light.x) >> 9) / 2048.0 * input.Light.z;
    output.Dust = float4((uint3(Dust, Dust >> 8, Dust >> 16) & 255) / 255.0, (uint(input.Light.x) >> 2 & 127) / 127.0);
#endif
    return output;
}
