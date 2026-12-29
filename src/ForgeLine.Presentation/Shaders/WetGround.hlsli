#include "Depth.hlsli"
Texture2D<float> SceneDepth : register(t15);
#include "SceneReflection.hlsli"

// Draws near ground a second time, after everything solid, and only changes the puddles: where the picture already shows
// what they mirror, it takes the place of the sky.
float4 PSMain(PixelInput input) : SV_Target0
{
    int2 size;
    SceneDepth.GetDimensions(size.x, size.y);
    float near = ViewDistance(input.Position.z, input.DepthRange);
    float seen = DepthInside(SceneDepth, int2(input.Position.xy), size);
    // Something stands in front of this ground.
    if (ShowsNothing(seen) || abs(ViewDistance(seen, input.DepthRange) - near) > .04 + near * .004) discard;

    float2 share = saturate((input.WorldPosition.xz - input.Tile.xy) / input.Tile.z);
    float2 worldXZ = input.WorldPosition.xz;
    float3 dx = ddx(input.WorldPosition), dy = ddy(input.WorldPosition);
    float footprint = max(length(dx.xz), length(dy.xz));
    float4 weights = NormalizeWeights(VARYING_TEXTURE(input.Detail.z).SampleGrad(ClampSampler, TerrainTexel(share, 32), dx.xz / input.Tile.z, dy.xz / input.Tile.z));
    TerrainGround ground = NearGround(input, share, worldXZ, dx, dy, footprint, TerrainNormal(input.TileTextures.x, share, input.Tile.w), weights, input.PaletteSlots);
    float4 result = 0;
    [branch] if (TerrainPuddle > .02)
    {
        float3 view = normalize(input.WorldView), mirrored = reflect(-view, ground.Normal);
        ReflectionCamera camera = { input.CameraX, input.CameraY, input.CameraW, input.DepthRange };
        float4 found = TraceReflection(input.WorldPosition, normalize(float3(mirrored.x, max(mirrored.y, .02), mirrored.z)), camera);
        float2 part = PbrMirrored(.09, saturate(dot(ground.Normal, view)));
        float mirrors = .04 * (part.x - part.y) + part.y, most = max(mirrors, ReflectionLeast);
        float strength = found.a * TerrainPuddle * most;
        SkyLight sky = MakeSkyLight(normalize(input.SceneLight.xyz), input.SceneDirectionalAmbient.rgb * input.SceneLight.w,
            input.SceneAmbientExposure.rgb * input.SceneDirectionalAmbient.w, input.SceneGroundTone.x, input.SceneGroundTone.y);
        float3 here = SceneColor.SampleLevel(ClampSampler, input.Position.xy / size, 0).rgb;
        // The ground already shows its part of the sky. That goes, and the rest of the ground fades a little.
        result = float4(max(0, found.rgb + (here - SkyReflection(sky, mirrored, .09)) * (mirrors / most)), strength);
    }
    clip(result.a - .001);
    return result;
}
