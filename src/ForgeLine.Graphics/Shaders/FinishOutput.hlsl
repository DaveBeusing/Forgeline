// Last step of the picture: smooth edges or a crisp picture, the size of the window, and fine noise against visible steps.
#include "SceneColor.hlsli"
Texture2D<float4> Picture : register(t0);
// Alpha tells the last step for a wide range where the interface is. The ordinary picture ignores it.
#if WIDE
static const float SceneAlpha = 0;
#else
static const float SceneAlpha = 1;
#endif
#if UPSAMPLE
Texture2D<float> Depth : register(t1);
#endif
cbuffer Constants : register(b0) { float4 Settings; float4 Steps; };
struct Output { float4 Position : SV_Position; nointerpolation float4 Settings : TEXCOORD0; nointerpolation float4 Steps : TEXCOORD1; };

Output VSMain(uint id : SV_VertexID) {
    Output o;
    o.Position = float4(float2((id << 1) & 2, id & 2) * float2(2, -2) + float2(-1, 1), 0, 1);
    o.Settings = Settings; o.Steps = Steps;
    return o;
}
float3 Refine(float3 value, float3 north, float3 south, float3 west, float3 east, float edges, float detail) {
    float3 smooth = edges > 0 ? FilterDisplayLinear(value, north, south, west, east, edges) : value;
    // Where an edge was just smoothed, a sharper picture would bring the steps back.
    return detail > 0 && all(smooth == value) ? SharpenDisplayLinear(value, north, south, west, east, detail) : smooth;
}
// Eight bits are too few for the slow gradients of haze and night sky. Noise of one step turns their borders into an even mix.
float Noise(float2 pixel) {
    float even = 2 * frac(52.9829189 * frac(dot(pixel, float2(.06711056, .00583715)))) - 1;
    return sign(even) * (1 - sqrt(max(0, 1 - abs(even))));
}
float3 Finish(float3 value, float2 pixel, float amount) {
    return saturate(Encode(value) + float3(Noise(pixel), Noise(pixel + 47), Noise(pixel + 113)) * (amount / 255));
}
#if UPSAMPLE
struct Result { float4 Color : SV_Target0; float Depth : SV_Depth; };
Result PSMain(Output input) {
    uint width, height; Picture.GetDimensions(width, height);
    int2 last = int2(width, height) - 1;
    float2 place = input.Position.xy * float2(width, height) / input.Settings.xy - .5, part = frac(place);
    int2 corner = int2(floor(place));
    // The four nearest pixels and their neighbors. The corners of the block are never needed.
    float4 colors[16]; float depths[16];
    for (int i = 0; i < 16; i++) {
        int2 pixel = clamp(corner + int2(i & 3, i >> 2) - 1, 0, last);
        colors[i] = Picture.Load(int3(pixel, 0)); colors[i].rgb = Decode(colors[i].rgb);
        depths[i] = Depth.Load(int3(pixel, 0));
    }
    uint nearest = (part.x >= .5 ? 1u : 0u) + (part.y >= .5 ? 2u : 0u);
    float reference = depths[5 + (nearest & 1) + 4 * (nearest >> 1)];
    float4 weights = 0; float3 found[4]; float authored = 1;
    for (uint j = 0; j < 4; j++) {
        int own = 5 + (j & 1) + 4 * (j >> 1);
        float3 value = colors[own].rgb, around[4];
        static const int offsets[4] = { -4, 4, -1, 1 };
        // Colors of another surface must not reach over its edge.
        for (int k = 0; k < 4; k++)
            around[k] = lerp(value, colors[own + offsets[k]].rgb, DepthContinuity(depths[own + offsets[k]], depths[own]));
        found[j] = colors[own].a > 0 ? Refine(value, around[0], around[1], around[2], around[3], input.Settings.z, input.Settings.w) : value;
        weights[j] = ((j & 1) != 0 ? part.x : 1 - part.x) * ((j >> 1) != 0 ? part.y : 1 - part.y) * DepthContinuity(depths[own], reference);
        if (colors[own].a > 0) authored = 0;
    }
    weights = NormalizeWeights(weights, nearest);
    Result result;
    result.Color = float4(Finish(found[0] * weights.x + found[1] * weights.y + found[2] * weights.z + found[3] * weights.w,
        input.Position.xy, authored > 0 ? 0 : input.Steps.x), authored > 0 ? 1 : SceneAlpha);
    result.Depth = reference;
    return result;
}
#else
float4 PSMain(Output input) : SV_Target0 {
    int3 pixel = int3(input.Position.xy, 0);
    int2 last = int2(input.Settings.xy) - 1;
    float4 own = Picture.Load(pixel);
    if (own.a <= 0) return float4(own.rgb, 1);
    float3 value = Decode(own.rgb);
    if (input.Settings.z > 0 || input.Settings.w > 0)
        value = Refine(value, Decode(Picture.Load(int3(pixel.x, max(pixel.y - 1, 0), 0)).rgb), Decode(Picture.Load(int3(pixel.x, min(pixel.y + 1, last.y), 0)).rgb),
            Decode(Picture.Load(int3(max(pixel.x - 1, 0), pixel.y, 0)).rgb), Decode(Picture.Load(int3(min(pixel.x + 1, last.x), pixel.y, 0)).rgb),
            input.Settings.z, input.Settings.w);
    return float4(Finish(value, input.Position.xy, input.Steps.x), SceneAlpha);
}
#endif
