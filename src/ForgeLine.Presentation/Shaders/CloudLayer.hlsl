// Thin clouds between a high camera and the ground. They lie exactly above their shadows, seen from the sun.
#include "Clouds.hlsli"
cbuffer Layer : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 Color;      // light of a cloud and its opacity
    float4 Frame;      // see Clouds.hlsli
    float4 Center;     // middle of the drawn square, half its side
    float4 Output;     // exposure, zero or one for the curve of the display
};
struct Varying
{
    float4 Position : SV_Position;
    float2 Place : TEXCOORD0;
    float2 Middle : TEXCOORD1;
    nointerpolation float4 Color : COLOR0;
    nointerpolation float4 Frame : TEXCOORD2;
    nointerpolation float4 Output : TEXCOORD3;
};
Varying VSMain(uint id : SV_VertexID)
{
    float2 corner = float2(id == 1 || id == 2 || id == 4 ? 1 : -1, id == 2 || id >= 4 ? 1 : -1);
    if (id == 3) corner = float2(-1, -1);
    Varying output;
    output.Place = Center.xy + corner * Center.w;
    output.Middle = corner;
    output.Position = mul(float4(output.Place.x, CloudHeight, output.Place.y, 1), ViewProjection);
    output.Color = Color; output.Frame = Frame; output.Output = Output;
    return output;
}
float4 PSMain(Varying input) : SV_Target
{
    float cover = CloudCover(input.Place, input.Frame) * input.Color.a * (1 - smoothstep(.6, 1, length(input.Middle)));
    clip(cover - .003);
    float3 color = input.Color.rgb;
#if !LINEAR_SCENE
    color *= input.Output.x;
    if (input.Output.y > .5) color = color * (2.51 * color + .03) / (color * (2.43 * color + .59) + .14);
    color = saturate(color);
    color = lerp(1.055 * pow(max(color, .0031308), 1 / 2.4) - .055, color * 12.92, step(color, .0031308));
#endif
    return float4(color, cover);
}
