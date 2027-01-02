#include "ShadowReceiver.hlsli"
#include "Clouds.hlsli"
#if LOCAL_LIGHTS || SURFACE_MARKS
#include "LocalLightFrame.hlsli"
#endif
Texture2D<float> DirectionalDepth : register(t15);
cbuffer ShadowFrame : register(b1) {
    // World to the first shadow view. The others differ only in offset and scale.
    row_major float4x4 ShadowProjection;
    float4 ShadowViews[4];     // offset x, offset y, scale, texel size in meters
    float4 ShadowParameters;   // texels per view, depth range in meters, contact strength, strength
    float4 ShadowLayout;       // number of views, filter radius in texels, start and end of the blend
#if LOCAL_LIGHTS || SURFACE_MARKS
    LOCAL_LIGHT_FRAME
#else
    float4 LocalLightRoom[5];
#endif
    float4 CloudFrame;         // see Clouds.hlsli
};
#if LOCAL_LIGHTS || SURFACE_MARKS
#include "LocalLightLists.hlsli"
#endif
struct ShadowPoint {
    float2 position;           // in the first view, -1 to 1
    float depth;
    float2 du, dv, slope;      // change of texture position and depth across the pixel, in the first view
    float bias;                // in meters, for texels of 0.4 m
    float steep;               // change of depth along the surface, in meters per meter across the light
};
// Returns the lit share and the share of close blockers. The views lie next to each other in one map.
float2 SampleShadowView(ShadowPoint p, int view) {
    float4 placement = ShadowViews[view];
    int size = (int)ShadowParameters.x;
    float range = ShadowParameters.y;
    float2 uv = (p.position * placement.z + placement.xy) * float2(0.5, -0.5) + 0.5;
    float2 texel = uv * size - 0.5;
    int2 pixel = int2(floor(texel));
    float2 f = frac(texel);
    float2 plane = ShadowReceiverPlane(p.du * placement.z, p.dv * placement.z, p.slope.x, p.slope.y);
    bool wide = ShadowLayout.y > 0;
    // The farthest tap is almost three texels away. On a slope that turns away from a low sun its depth differs by many texels,
    // and a smaller limit draws stripes there.
    float maxCorrection = (wide ? max(4, 2.9 * p.steep) : max(2, 1.5 * p.steep)) * placement.w / range;
    float bias = p.bias * clamp(placement.w * 2.5, 0.4, 4);
    // Four taps per axis form a soft tent that is still only about two texels wide. The narrow filter uses the middle two.
    float4 weightX = wide ? float4(1 - f.x, 2 - f.x, 1 + f.x, f.x) * 0.25 : float4(0, 1 - f.x, f.x, 0);
    float4 weightY = wide ? float4(1 - f.y, 2 - f.y, 1 + f.y, f.y) * 0.25 : float4(0, 1 - f.y, f.y, 0);
    int first = wide ? 0 : 1, last = wide ? 3 : 2;
    float visibility = 0, contact = 0;
    [loop] for (int y = first; y <= last; y++) {
        [loop] for (int x = first; x <= last; x++) {
            int2 tap = pixel + int2(x, y) - 1;
            int2 inside = clamp(tap, 0, size - 1);
            float blocker = DirectionalDepth.Load(int3(inside.x + view * size, inside.y, 0));
            float receiver = ShadowReceiverDepth(p.depth, plane, (float2(tap) + 0.5) / size - uv, maxCorrection);
            float gap = (receiver - blocker) * range;
            float weight = weightX[x] * weightY[y];
            visibility += (gap <= bias ? 1 : 0) * weight;
            contact += (gap > bias ? 1 - smoothstep(0.1, 1.5, gap) : 0) * weight;
        }
    }
    return float2(visibility, contact);
}
float2 SampleDirectionalShadow(float3 position, float3 normal, float3 lightDirection) {
    float4 projected = mul(float4(position, 1), ShadowProjection);
    ShadowPoint p;
    p.position = projected.xy / projected.w;
    p.depth = projected.z / projected.w;
    // Evaluate quad derivatives before coverage and determinant branches.
    float2 uv = p.position * float2(0.5, -0.5) + 0.5;
    p.du = ddx(uv); p.dv = ddy(uv);
    p.slope = float2(ddx(p.depth), ddy(p.depth));
    float facing = saturate(dot(normal, lightDirection));
    p.bias = 0.03 + 0.1 * (1 - facing);
    p.steep = min(sqrt(1 - facing * facing) / max(facing, 0.05), 12);
    if (p.depth <= 0 || p.depth >= 1) return float2(CloudSun(position, lightDirection, CloudFrame), 1);
    // The nearest view that contains the point counts. Close to its border the next one takes over.
    float open = 1;
    float2 result = 0;
    [loop] for (int view = 0; view < (int)ShadowLayout.x && open > 0; view++) {
        float2 inView = abs(p.position * ShadowViews[view].z + ShadowViews[view].xy);
        float share = open * (1 - smoothstep(ShadowLayout.z, ShadowLayout.w, max(inView.x, inView.y)));
        if (share <= 0) continue;
        result += share * SampleShadowView(p, view);
        open -= share;
    }
    float visibility = result.x + open;
    visibility = lerp(1, visibility, ShadowParameters.w) * CloudSun(position, lightDirection, CloudFrame);
    // Contact is local to an actual depth blocker and changes ambient by at most 15%.
    return float2(visibility, 1 - result.y * ShadowParameters.w * ShadowParameters.z);
}
