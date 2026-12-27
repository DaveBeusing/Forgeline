#include "TemporalBlend.hlsli"
// Puts the calm picture into the scene. Pixels without a surface keep their mark, everything else becomes opaque.
Texture2D<float4> Picture : register(t0);
float4 PSMain(Output input) : SV_Target0 {
    float4 picture = Picture.Load(int3(input.Position.xy, 0));
    return float4(picture.rgb, picture.a < 0 && picture.a > -2.5 ? picture.a : 1);
}
