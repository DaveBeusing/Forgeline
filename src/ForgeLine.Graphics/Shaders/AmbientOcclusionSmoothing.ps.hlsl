#include "AmbientOcclusion.hlsli"
// Averages one block of the search pattern at full resolution and leaves out pixels of other surfaces.
Texture2D<float> Depth : register(t0);
Texture2D<float2> Occlusion : register(t1);

float PSMain(Output input) : SV_Target0 {
    int2 pixel = int2(input.Position.xy);
    float depth = Depth.Load(int3(pixel, 0));
    if (ShowsNothing(depth)) return 1;
    float away = ViewDistance(depth, input.Projection.zw);
    // Change of distance per pixel, so that sloping ground stays one surface. Steps between surfaces do not count.
    int2 last = int2(input.Search.zw) - 1;
    float4 around = float4(Depth.Load(int3(min(pixel + int2(1, 0), last), 0)), Depth.Load(int3(max(pixel - int2(1, 0), 0), 0)),
        Depth.Load(int3(min(pixel + int2(0, 1), last), 0)), Depth.Load(int3(max(pixel - int2(0, 1), 0), 0)));
    float4 change = abs(input.Projection.w / max(around - input.Projection.z, 1e-9) - away);
    float slope = min(change.x, change.y) + min(change.z, change.w);
    float tolerance = 0.002 * away + 4 * slope;

    // The scene may fill only a part of its targets.
    int2 occlusionSize = (last + 2) >> 1;
    int2 first = (pixel >> 1) - 2 + (pixel & 1);
    float2 sum = 0;
    for (int y = 0; y < 4; y++)
    for (int x = 0; x < 4; x++) {
        float2 found = Occlusion.Load(int3(clamp(first + int2(x, y), 0, occlusionSize - 1), 0));
        float weight = saturate(1.5 - abs(found.y - away) / tolerance) + 1e-4;
        sum += float2(found.x, 1) * weight;
    }
    // Vehicles and walls are small against the sky. The power makes their share as visible as it feels.
    return pow(saturate(sum.x / sum.y), 1.6);
}
