#include "AmbientOcclusion.hlsli"
// Averages one block of the search pattern at full resolution and leaves out pixels of other surfaces.
Texture2D<float> Depth : register(t0);
Texture2D<float2> Occlusion : register(t1);

#if CONTACT
// Follows the sunlight back for a short way and looks whether something close stands in it. The shadow maps are too coarse
// for wheels, hatches, sandbags and grass. Far away these are smaller than a pixel.
static const float ContactFade = 90, ContactEnd = 150;
static const int ContactSteps = 8;

float SunAt(int2 pixel, float away, float tolerance, Output input) {
    [branch] if (away >= ContactEnd || dot(input.ToLight, input.ToLight) < .5) return 1;
    float2 size = input.Search.zw;
    float3 from = float3(((pixel + .5) / size * float2(2, -2) + float2(-1, 1)) * away / input.Projection.xy, away);
    // The same number of pixels at every distance, about two for each step, so that a thin antenna is not stepped over.
    // What lies further in front than a hand's width hangs in the air, like a gun barrel. Its shadow falls elsewhere.
    float reach = clamp(28 * away / (input.Projection.y * size.y), .4, 1.6), thickness = .12 + reach * .25 + tolerance;
    float start = (pixel.x + pixel.y & 1) * .5;
    float sun = 1;
    [loop] for (int i = 1; i <= ContactSteps; i++) {
        float part = (i - start) / ContactSteps;
        float3 at = from + input.ToLight * (reach * part);
        if (at.z <= .1) break;
        float2 place = (at.xy * input.Projection.xy / at.z * float2(.5, -.5) + .5) * size;
        int2 found = int2(floor(place));
        if (any(found < 0) || any(found >= int2(size))) break;
        if (all(found == pixel)) continue;
        float depth = Depth.Load(int3(found, 0));
        if (ShowsNothing(depth)) continue;
        float behind = at.z - ViewDistance(depth, input.Projection.zw);
        float covers = saturate(behind / tolerance - 1) * saturate(2 - behind / thickness) * saturate(3 - 3 * part);
        // Some light always finds a way around something this small, and grass would turn black.
        sun = min(sun, 1 - .7 * covers);
    }
    return lerp(sun, 1, saturate((away - ContactFade) / (ContactEnd - ContactFade)));
}
float2 PSMain(Output input) : SV_Target0 {
#else
float PSMain(Output input) : SV_Target0 {
#endif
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
    float open = pow(saturate(sum.x / sum.y), 1.6);
#if CONTACT
    return float2(open, SunAt(pixel, away, .001 * away + .5 * slope, input));
#else
    return open;
#endif
}
