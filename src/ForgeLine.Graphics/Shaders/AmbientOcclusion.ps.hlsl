#include "AmbientOcclusion.hlsli"
// Ground-truth ambient occlusion: searches the horizon in a few planes and integrates the visible part of the sky.
// Returns the visible share and the distance of the pixel, which the smoothing compares.
Texture2D<float> Depth : register(t0);
static const float Pi = 3.14159265;

float3 PositionAt(int2 pixel, Output input) {
    pixel = clamp(pixel, 0, int2(input.Search.zw) - 1);
    float depth = Depth.Load(int3(pixel, 0));
    float away = ShowsNothing(depth) ? 1e6 : ViewDistance(depth, input.Projection.zw);
    float2 clip = (float2(pixel) + 0.5) / input.Search.zw * float2(2, -2) + float2(-1, 1);
    return float3(clip * away / input.Projection.xy, away);
}
float3 Smaller(float3 a, float3 b) {
    // Outside the picture there is no neighbour, and the step is zero.
    if (dot(a, a) == 0) return b;
    return dot(b, b) == 0 || abs(a.z) < abs(b.z) ? a : b;
}
float ArcCosine(float x) {
    float y = abs(x);
    float result = (-0.156583 * y + 1.570796) * sqrt(1 - y);
    return x >= 0 ? result : Pi - result;
}

float2 PSMain(Output input) : SV_Target0 {
    // The upper left of the four pixels that this one stands for.
    int2 pixel = int2(input.Position.xy) * 2;
    if (ShowsNothing(Depth.Load(int3(min(pixel, int2(input.Search.zw) - 1), 0)))) return float2(1, 60000);
    float3 center = PositionAt(pixel, input);
    // The smaller step belongs to the same surface.
    float3 across = Smaller(PositionAt(pixel + int2(1, 0), input) - center, center - PositionAt(pixel - int2(1, 0), input));
    float3 down = Smaller(PositionAt(pixel + int2(0, 1), input) - center, center - PositionAt(pixel - int2(0, 1), input));
    float3 view = -normalize(center);
    float3 normal = normalize(cross(across, down));
    if (dot(normal, view) < 0) normal = -normal;

    float radius = input.Search.x, reach = min(input.Search.y / center.z, 128);
    if (reach < 2) return float2(1, center.z);
    // Sixteen different patterns in every block of four by four pixels. The smoothing averages exactly one block.
    uint2 cell = uint2(input.Position.xy) & 3;
    float turn = ((cell.x + cell.y & 3) * 4 + cell.x) / 16.0, shift = ((cell.y - cell.x) & 3) / 4.0;
    // A step off the surface keeps a flat ground from darkening itself.
    float3 origin = center + normal * (0.0015 * center.z);
    float visible = 0;
    for (int slice = 0; slice < SLICES; slice++) {
        float angle = (slice + turn) * Pi / SLICES;
        float2 direction = float2(cos(angle), sin(angle));
        float3 side = float3(direction.x, -direction.y, 0);
        float3 plane = normalize(cross(side, view));
        float3 tangent = cross(view, plane);
        float3 projected = normal - plane * dot(normal, plane);
        float share = length(projected);
        float tilt = sign(dot(projected, tangent)) * ArcCosine(saturate(dot(projected, view) / max(share, 1e-5)));
        float2 horizon = float2(-1, -1); // cosine towards the tangent and away from it
        for (int step = 0; step < STEPS; step++) {
            // Denser close to the point, where small gaps matter.
            float distance = (step + shift + 0.25) / STEPS;
            float2 offset = direction * max(distance * distance * reach, step + 1);
            [unroll] for (int end = 0; end < 2; end++) {
                int2 found = pixel + int2(round(end == 0 ? offset : -offset));
                // Nothing is known outside the picture.
                if (any(found < 0) || any(found >= int2(input.Search.zw))) continue;
                float3 to = PositionAt(found, input) - origin;
                float gap = length(to);
                // Far samples lose their weight, so an object in front of a distant ground throws no dark halo.
                float weight = saturate(2 - 2 * gap / radius);
                float cosine = lerp(-1, dot(to, view) / max(gap, 1e-4), weight);
                horizon[end] = max(horizon[end], cosine);
            }
        }
        float away = tilt + max(-ArcCosine(clamp(horizon.y, -1, 1)) - tilt, -Pi / 2);
        float towards = tilt + min(ArcCosine(clamp(horizon.x, -1, 1)) - tilt, Pi / 2);
        float2 ends = 2 * float2(away, towards);
        float2 arcs = cos(tilt) + ends * sin(tilt) - cos(ends - tilt);
        visible += share * (arcs.x + arcs.y) * 0.25;
    }
    visible = saturate(visible / SLICES);
    // Vehicles and walls are small against the sky. The power makes their share as visible as it feels.
    visible = pow(visible, 1.6);
    // Fades out where the radius covers only a few pixels.
    return float2(lerp(1, visible, saturate((reach - 2) / 2)), center.z);
}
