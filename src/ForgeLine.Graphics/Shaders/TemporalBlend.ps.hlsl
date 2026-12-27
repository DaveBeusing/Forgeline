#include "TemporalBlend.hlsli"
// Blends the shifted picture of this frame with the calm one of the frames before.
Texture2D<float4> Scene : register(t0);
Texture2D<float> Depth : register(t1);
Texture2D<float2> Motion : register(t2);
Texture2D<float4> History : register(t3); // color and distance, which is negative where something moved
SamplerState Smooth : register(s1);
#if OCCLUSION
Texture2D<float> Occlusion : register(t4);
bool Authored(float alpha) { return alpha <= -1; }
#else
bool Authored(float alpha) { return alpha < 0; }
#endif
static const float Closest = 3, Farthest = 60000;

float3 Lit(int2 pixel, float4 scene) {
#if OCCLUSION
    return scene.rgb * (1 - saturate(scene.a) * (1 - Occlusion.Load(int3(pixel, 0))));
#else
    return scene.rgb;
#endif
}
// Bright pixels count less, or a single spark would outweigh its whole neighborhood.
float3 Weigh(float3 color) { return color / (1 + max(color.r, max(color.g, color.b))); }
float3 Unweigh(float3 color) { return color / max(1 - max(color.r, max(color.g, color.b)), 1.0 / 1024); }
float3 ToYCoCg(float3 c) { return float3(dot(c, float3(.25, .5, .25)), dot(c, float3(.5, 0, -.5)), dot(c, float3(-.25, .5, -.25))); }
float3 FromYCoCg(float3 c) { return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z); }
float DistanceAt(float depth, float2 range) { return ShowsNothing(depth) ? Farthest : clamp(ViewDistance(depth, range), Closest, Farthest); }

// Catmull-Rom filter with five samples. A plain linear filter would blur a little more in every frame.
float3 Sharp(float2 uv, float2 size) {
    float2 position = uv * size, middle = floor(position - .5) + .5, f = position - middle;
    float2 w0 = f * (-.5 + f * (1 - .5 * f)), w1 = 1 + f * f * (-2.5 + 1.5 * f), w2 = f * (.5 + f * (2 - 1.5 * f)), w3 = f * f * (-.5 + .5 * f);
    float2 w12 = w1 + w2, p0 = (middle - 1) / size, p12 = (middle + w2 / w12) / size, p3 = (middle + 2) / size;
    float4 sum = float4(History.SampleLevel(Smooth, float2(p12.x, p0.y), 0).rgb, 1) * (w12.x * w0.y)
        + float4(History.SampleLevel(Smooth, float2(p0.x, p12.y), 0).rgb, 1) * (w0.x * w12.y)
        + float4(History.SampleLevel(Smooth, p12, 0).rgb, 1) * (w12.x * w12.y)
        + float4(History.SampleLevel(Smooth, float2(p3.x, p12.y), 0).rgb, 1) * (w3.x * w12.y)
        + float4(History.SampleLevel(Smooth, float2(p12.x, p3.y), 0).rgb, 1) * (w12.x * w3.y);
    return max(sum.rgb / sum.a, 0);
}

float4 PSMain(Output input) : SV_Target0 {
    int2 pixel = int2(input.Position.xy), last = int2(input.Size.xy) - 1;
    float4 scene = Scene.Load(int3(pixel, 0));
    // The shift may leave the outermost pixels empty. Their inner neighbors stand in for them.
    // On screen, though, stays what earlier pictures showed there.
    bool empty = Authored(scene.a) && (any(pixel == 0) || any(pixel == last));
    if (empty) {
        pixel = clamp(pixel, 1, last - 1);
        scene = Scene.Load(int3(pixel, 0));
    }
    if (Authored(scene.a)) return scene;
    float3 color = Lit(pixel, scene);
    float distance = DistanceAt(Depth.Load(int3(pixel, 0)), input.Blend.zw);

    float3 mean = 0, square = 0;
    float count = 0, nearest = 0, low = distance, high = distance;
    int2 closest = pixel;
    bool world = true;
    [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++) {
        int2 other = clamp(pixel + int2(x, y), 0, last);
        float depth = Depth.Load(int3(other, 0)), away = DistanceAt(depth, input.Blend.zw);
        // An edge moves with the object in front, so the closest neighbor decides.
        if (depth > nearest) { nearest = depth; closest = other; }
        world = world && Motion.Load(int3(other, 0)).x > 50;
        low = min(low, away); high = max(high, away);
        float4 near = Scene.Load(int3(other, 0));
        if (Authored(near.a)) continue;
        float3 c = ToYCoCg(Weigh(Lit(other, near)));
        mean += c; square += c * c; count++;
    }
    mean /= count;
    float mark = world ? distance : -distance;
    // The first picture of a point is still rough, so its neighbors help out.
    float3 fresh = Unweigh(max(FromYCoCg(lerp(ToYCoCg(Weigh(color)), mean, .6)), 0));
    float3 spread = 1.25 * sqrt(max(square / count - mean * mean, 0));

    float2 here = (float2(closest) + .5 - input.Size.zw) / input.Size.xy * float2(2, -2) + float2(-1, 1);
    float4 before = mul(float4(here, nearest, 1), float4x4(input.R0, input.R1, input.R2, input.R3));
    float2 motion = Motion.Load(int3(closest, 0));
    // Nothing moved here by itself, so only the camera did.
    if (motion.x > 50) motion = (before.xy / before.w - here) * float2(.5, -.5);
    float2 uv = input.Position.xy / input.Size.xy + motion;
    if (input.Blend.y < .5 || before.w <= 0 || any(uv < 0) || any(uv > 1)) return float4(fresh, mark);

    // What was hidden before has no past. The older picture then shows something at another distance.
    float4 past = History.GatherAlpha(Smooth, uv);
    world = world && all(past > 0);
    past = abs(past);
    float2 range = float2(low, high) * before.w * float2(.97, 1.03) + float2(-.3, .3);
    if (!any(and(past >= range.x, past <= range.y))) return float4(fresh, mark);

    // Colors that no neighbor has any more are outdated.
    float3 old = ToYCoCg(Weigh(Sharp(uv, input.Size.xy))), offset = old - mean;
    float3 outside = abs(offset) / max(spread, 1e-5);
    float3 allowed = mean + offset / max(1, max(outside.x, max(outside.y, outside.z)));
    // Wires thinner than a pixel are missing in most single pictures. Where nothing
    // moves by itself, the older color may therefore stay for a while.
    old = lerp(allowed, old, world ? (empty ? 1 : .75) : 0);
    float3 result = lerp(FromYCoCg(old), Weigh(color), empty ? 0 : input.Blend.x);
    return float4(max(Unweigh(max(result, 0)), 0), mark);
}
