#include "TemporalBlend.hlsli"
// Puts the calm picture into the scene. Pixels without a surface keep their mark, everything else becomes opaque.
Texture2D<float4> Picture : register(t0);
float4 Finished(float4 position) {
    float4 picture = Picture.Load(int3(position.xy, 0));
    return float4(picture.rgb, picture.a < 0 && picture.a > -2.5 ? picture.a : 1);
}
#if ENLARGE
Texture2D<float> Depth : register(t1);
struct Result { float4 Color : SV_Target0; float Depth : SV_Depth; };
// Everything after this step needs a depth of full size. Inverse distance changes evenly over a flat surface, so there
// the four nearest values give the exact one. At edges the nearest value counts.
Result PSMain(Output input) {
    float2 place = input.Position.xy / input.Window.xy * input.Size.xy + input.Size.zw - .5, part = frac(place);
    int2 corner = int2(floor(place)), size = int2(input.Size.xy);
    float4 near;
    for (int i = 0; i < 4; i++) near[i] = DepthInside(Depth, clamp(corner + int2(i & 1, i >> 1), 0, size - 1), size);
    float nearest = near[(part.x >= .5 ? 1 : 0) + (part.y >= .5 ? 2 : 0)];
    float even = lerp(lerp(near.x, near.y, part.x), lerp(near.z, near.w, part.x), part.y);
    Result result;
    result.Color = Finished(input.Position);
    result.Depth = all(abs(near - nearest) <= nearest * .04) ? even : nearest;
    return result;
}
#else
float4 PSMain(Output input) : SV_Target0 { return Finished(input.Position); }
#endif
