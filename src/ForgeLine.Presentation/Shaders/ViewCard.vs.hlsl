#include "ViewCard.hlsli"

cbuffer InstanceFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 SceneLightDirectionIntensity;
    float4 SceneDirectionalColorAmbientIntensity;
    float4 SceneAmbientColorExposure;
    float2 SceneGroundAmbientToneMapping;
    float2 FramePadding;
    float3 CameraPosition;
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
    uint4 Material : INSTANCEMATERIAL0;
    float4 Light : INSTANCEMATERIAL1;
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float2 Local : TEXCOORD0;
    float3 WorldPosition : TEXCOORD1;
    float2 Depth : TEXCOORD2;                       // depth and w of the card itself
    nointerpolation float2 DepthStep : TEXCOORD3;   // what the front of the pictures adds to them
    nointerpolation float3 Toward : TEXCOORD4;
    nointerpolation float3 Camera : TEXCOORD5;
    nointerpolation float4 Color : COLOR0;
    nointerpolation float4 View : TEXCOORD6;        // picture and number of pictures
    nointerpolation float4 Sheet : TEXCOORD7;       // corner of the block and size of a picture
    nointerpolation float3 NormalX : TEXCOORD8;     // these turn the normals of the pictures into the world
    nointerpolation float3 NormalY : TEXCOORD9;
    nointerpolation float3 NormalZ : TEXCOORD10;
    nointerpolation uint Material : TEXCOORD11;     // and in the upper half what shifts the pattern of this object
    nointerpolation float4 SceneLight : TEXCOORD12;
    nointerpolation float4 SceneDirectionalAmbient : TEXCOORD13;
    nointerpolation float4 SceneAmbientExposure : TEXCOORD14;
    nointerpolation float2 SceneGroundTone : TEXCOORD15;
};

VertexOutput VSMain(VertexInput input)
{
    float3x3 basis = float3x3(input.WorldRow0.xyz, input.WorldRow1.xyz, input.WorldRow2.xyz);
    ViewCard card = TurnCard(input.Position, input.Normal, input.Tangent, basis, input.WorldRow3.xyz, CameraPosition, false);
    VertexOutput output;
    float4 clip = mul(float4(card.Place, 1), ViewProjection), front = mul(float4(card.Toward, 0), ViewProjection);
    // The card is tested where the pictures begin. The pixels only move back from there, so hidden cards are still rejected early.
    float w = clip.w + front.w;
    output.Position = float4(clip.xy, w > clip.w * .01 ? min((clip.z + front.z) / w, 1) * clip.w : clip.w, clip.w);
    output.Local = card.Local;
    output.WorldPosition = card.Place;
    output.Depth = clip.zw;
    output.DepthStep = front.zw;
    output.Toward = card.Toward;
    output.Camera = CameraPosition;
    output.Color = input.Color;
    output.View = float4(card.View, card.Count);
    output.Sheet = float4(input.Uv, card.Picture);
    float side = dot(basis[0], cross(basis[1], basis[2])) < 0 ? -1 : 1;
    output.NormalX = cross(basis[1], basis[2]) * side;
    output.NormalY = cross(basis[2], basis[0]) * side;
    output.NormalZ = cross(basis[0], basis[1]) * side;
    // Objects behind each other leave out different pixels, so a distant wood is closed.
    output.Material = input.Material.x | uint(frac(dot(input.WorldRow3.xz, float2(.7548777, .5698403))) * 16) << 16;
    output.SceneLight = SceneLightDirectionIntensity;
    output.SceneDirectionalAmbient = SceneDirectionalColorAmbientIntensity;
    output.SceneAmbientExposure = SceneAmbientColorExposure;
    output.SceneGroundTone = SceneGroundAmbientToneMapping;
    return output;
}
