#include "TemporalBlend.hlsli"
// Blends the shifted picture of this frame with the calm one of the frames before.
Texture2D<float4> Scene : register(t0);
Texture2D<float> Depth : register(t1);
Texture2D<float2> Motion : register(t2);
Texture2D<float4> History : register(t3); // color and distance, which is negative where something moved
SamplerState Smooth : register(s1);
#if OCCLUSION
#include "SceneShade.hlsli"
Texture2D<float2> Occlusion : register(t4);
bool Authored(float alpha) { return alpha <= -1; }
#else
bool Authored(float alpha) { return alpha < 0; }
#endif
static const float Closest = 3, Farthest = 60000;

float3 Lit(int2 pixel, float4 scene) {
#if OCCLUSION
    return ShadeScene(scene, Occlusion.Load(int3(pixel, 0)));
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

#if ENLARGE
// The history keeps the distance and, in the lowest bits of the same number, how many pictures a pixel is made of.
static const uint MostPictures = 31;
float Keep(float distance, uint pictures) { return f16tof32((f32tof16(distance) & ~MostPictures) | min(pictures, MostPictures)); }
float4 KeptDistance(float4 kept) { return f16tof32((f32tof16(abs(kept)) & ~MostPictures) | 16); }
uint KeptPictures(float kept) { return f32tof16(abs(kept)) & MostPictures; }
static const float KeptError = .016;
#else
float4 KeptDistance(float4 kept) { return abs(kept); }
static const float KeptError = 0;
#endif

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
    int2 last = int2(input.Size.xy) - 1;
#if ENLARGE
    // Where the smaller scene shows this pixel of the window. The nearest pixel there decides about surface and motion.
    float2 window = input.Window.xy, place = input.Position.xy / window * input.Size.xy + input.Size.zw;
    int2 pixel = clamp(int2(floor(place)), 0, last);
#else
    float2 window = input.Size.xy;
    int2 pixel = int2(input.Position.xy);
#endif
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
#if ENLARGE
    float4 sharp = 0, wide = 0;
#endif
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
#if ENLARGE
        // Close pixels of the scene count for this pixel of the window, others belong to its neighbors.
        float2 away2 = float2(other) + .5 - place;
        float apart = dot(away2, away2);
        sharp += float4(c, 1) * exp(-2.3 * apart * input.Window.z * input.Window.z);
        wide += float4(c, 1) * exp(-.8 * apart) * (abs(away - distance) < distance * .1 ? 1 : .02);
#endif
    }
    mean /= count;
    float kept = distance;
#if ENLARGE
    kept = Keep(distance, 1);
#endif
    float mark = world ? kept : -kept;
    // The first picture of a point is still rough, so its neighbors help out.
#if ENLARGE
    float3 fresh = wide.w > 0 ? Unweigh(max(FromYCoCg(wide.xyz / wide.w), 0)) : color;
    color = sharp.w > 1e-6 ? Unweigh(max(FromYCoCg(sharp.xyz / sharp.w), 0)) : color;
    float2 middle = float2(pixel) + .5 - place;
    // How much this frame knows about the pixel. Far from any pixel of the scene it knows little.
    float known = max(exp(-2.3 * dot(middle, middle) * input.Window.z * input.Window.z), .08);
#else
    float3 fresh = Unweigh(max(FromYCoCg(lerp(ToYCoCg(Weigh(color)), mean, .6)), 0));
    float known = 1;
#endif
    float3 spread = 1.25 * sqrt(max(square / count - mean * mean, 0));

    float2 here = (float2(closest) + .5 - input.Size.zw) / input.Size.xy * float2(2, -2) + float2(-1, 1);
    float4 before = mul(float4(here, nearest, 1), float4x4(input.R0, input.R1, input.R2, input.R3));
    float2 motion = Motion.Load(int3(closest, 0));
    // Nothing moved here by itself, so only the camera did.
    if (motion.x > 50) motion = (before.xy / before.w - here) * float2(.5, -.5);
    float2 uv = input.Position.xy / window + motion;
    if (input.Blend.y < .5 || before.w <= 0 || any(uv < 0) || any(uv > 1)) return float4(fresh, mark);

    // What was hidden before has no past. The older picture then shows something at another distance.
    float4 past = History.GatherAlpha(Smooth, uv);
    world = world && all(past > 0);
    past = KeptDistance(past);
    float2 range = float2(low, high) * before.w * float2(.97 - KeptError, 1.03 + KeptError) + float2(-.3, .3);
    if (!any(and(past >= range.x, past <= range.y))) return float4(fresh, mark);

    // Colors that no neighbor has any more are outdated.
    float3 old = ToYCoCg(Weigh(Sharp(uv, window))), offset = old - mean;
    float3 outside = abs(offset) / max(spread, 1e-5);
    float3 allowed = mean + offset / max(1, max(outside.x, max(outside.y, outside.z)));
    // Wires thinner than a pixel are missing in most single pictures. Where nothing
    // moves by itself, the older color may therefore stay for a while.
    float stay = empty ? 1 : .75;
#if ENLARGE
    // A smaller picture misses them even more often. So they stay as long as the older picture around them still
    // fits, and only new light or shadow, which changes the whole neighborhood, replaces them quickly.
    float around = 0;
    [unroll] for (int i = 0; i < 4; i++)
        around += Weigh(History.SampleLevel(Smooth, uv + (float2(i & 1, i >> 1) * 3 - 1.5) * input.Window.z / window, 0).rgb).g * .25;
    float middling = FromYCoCg(mean).g;
    float changed = saturate((abs(around - middling) - spread.x) / (.25 * middling + .01));
    stay = lerp(1 - .02 * known, stay, empty ? 0 : changed);
#endif
    old = lerp(allowed, old, world ? stay : 0);
    float share = input.Blend.x;
#if ENLARGE
    // A place that came into view lately learns faster, or its first rough picture would stay for long.
    uint pictures = KeptPictures(History.Load(int3(int2(uv * window), 0)).a);
    share = known / (known + .4 * (pictures < MostPictures ? min(pictures, 1 / share - 1) : 1 / share - 1));
    kept = Keep(distance, pictures + 1);
    mark = sign(mark) * kept;
#endif
    float3 result = lerp(FromYCoCg(old), Weigh(color), empty ? 0 : share);
    return float4(max(Unweigh(max(result, 0)), 0), mark);
}
