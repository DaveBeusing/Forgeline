#include "SceneShadow.hlsli"
#include "PbrLighting.hlsli"
#include "MaterialTable.hlsli"
#include "LevelFade.hlsli"
#include "ViewCard.hlsli"

struct PixelInput
{
    noperspective centroid float4 Position : SV_Position; // centroid because the shader writes a depth behind it
    float2 Local : TEXCOORD0;
    float3 WorldPosition : TEXCOORD1;
    float2 Depth : TEXCOORD2;
    nointerpolation float2 DepthStep : TEXCOORD3;
    nointerpolation float3 Toward : TEXCOORD4;
    nointerpolation float3 Camera : TEXCOORD5;
    nointerpolation float4 Color : COLOR0;
    nointerpolation float4 View : TEXCOORD6;
    nointerpolation float4 Sheet : TEXCOORD7;
    nointerpolation float3 NormalX : TEXCOORD8;
    nointerpolation float3 NormalY : TEXCOORD9;
    nointerpolation float3 NormalZ : TEXCOORD10;
    nointerpolation uint Material : TEXCOORD11;
    nointerpolation float4 SceneLight : TEXCOORD12;
    nointerpolation float4 SceneDirectionalAmbient : TEXCOORD13;
    nointerpolation float4 SceneAmbientExposure : TEXCOORD14;
    nointerpolation float2 SceneGroundTone : TEXCOORD15;
};

struct PixelOutput
{
    float4 Color : SV_Target0;
    float Depth : SV_DepthLessEqual;
};

float Noise(float2 pixel) { return frac(52.9829189 * frac(dot(pixel, float2(.06711056, .00583715)))); }

PixelOutput PSMain(PixelInput input)
{
    float2 across = ddx(input.Local), down = ddy(input.Local);
    float opacity = FadeLevel(input.Color.a, input.Position.xy);
    Material material = Materials[input.Material & 0xFFFF];
    float2 pixel = floor(input.Position.xy * .5); // the same for four neighbours, which find the size of a texel together
    float2 pick = PickView(input.View.xy, input.View.zw, float2(Noise(pixel), Noise(pixel + float2(47.3, 17.9))));
    across *= input.Sheet.zw; down *= input.Sheet.zw;

    // The picture was taken from a slightly different direction. Its depth tells where this line of sight meets the object.
    PictureRay ray = RayInPicture(input.Local, input.View.xy, input.View.zw, pick);
    float2 corner = input.Sheet.xy + pick * input.Sheet.zw, uv = corner + PlaceInPicture(ray, MeetSurface(ray, 0)) * input.Sheet.zw;
    float front = 0;
    for (int look = 0; look < 2; look++)
    {
        front = MeetSurface(ray, VARYING_TEXTURE(material.Normal).SampleGrad(WorldMaterialSampler, uv, across, down).w * 2 - 1);
        uv = corner + PlaceInPicture(ray, front) * input.Sheet.zw;
    }

    float4 base = VARYING_TEXTURE(material.BaseColor).SampleGrad(WorldMaterialSampler, uv, across, down);
    float2 size;
    VARYING_TEXTURE(material.BaseColor).GetDimensions(size.x, size.y);
    uint shift = input.Material >> 16;
    uint2 place = uint2(input.Position.xy) + uint2(shift, shift >> 2) & 3;
    clip(CardCoverage(base.a, max(length(across * size), length(down * size))) * opacity - CoverageThresholds[place.y * 4 + place.x]);

    float3 direction = VARYING_TEXTURE(material.Normal).SampleGrad(WorldMaterialSampler, uv, across, down).xyz * 2 - 1;
    float3 surface = VARYING_TEXTURE(material.Orm).SampleGrad(WorldMaterialSampler, uv, across, down).rgb;
    float3 normal = PbrNormalize(input.NormalX * direction.x + input.NormalY * direction.y + input.NormalZ * direction.z, float3(0, 1, 0));
    float3 world = input.WorldPosition + input.Toward * front;

    float metallic = saturate(surface.b * material.Metallic);
#ifdef FOLIAGE
    LeafShare = surface.b;
    metallic = 0;
#endif
    float3 color = ApplySceneLighting(base.rgb * input.Color.rgb, normal, normal, surface.r, saturate(surface.g * material.Roughness), metallic, 0,
        input.SceneLight, input.SceneDirectionalAmbient, input.SceneAmbientExposure, input.SceneGroundTone, world, input.Camera - world);
    PixelOutput output;
    output.Color = float4(color, SURFACE_ALPHA(1));
    float2 depth = input.Depth + input.DepthStep * front;
    output.Depth = min(depth.x / max(depth.y, 1e-4), input.Position.z);
    return output;
}
