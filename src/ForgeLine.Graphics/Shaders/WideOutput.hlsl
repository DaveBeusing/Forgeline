// The last step for a display with a wide range. The window holds the ordinary picture with the interface on top.
// Its alpha tells how much of a pixel belongs to the interface. The finished scene brings the light above white.
#include "SceneColor.hlsli"
Texture2D<float4> Window : register(t0);
#if SCENE
Texture2D<float4> Picture : register(t1);
#endif
cbuffer Constants : register(b0) { float4 Settings; float4 Light; float4 Calibration; };
struct Output { float4 Position : SV_Position; nointerpolation float4 Settings : TEXCOORD0; nointerpolation float4 Light : TEXCOORD1; nointerpolation float4 Calibration : TEXCOORD2; };

Output VSMain(uint id : SV_VertexID) {
    Output o;
    o.Position = float4(float2((id << 1) & 2, id & 2) * float2(2, -2) + float2(-1, 1), 0, 1);
    o.Settings = Settings; o.Light = Light; o.Calibration = Calibration;
    return o;
}
float Noise(float2 pixel) {
    float even = 2 * frac(52.9829189 * frac(dot(pixel, float2(.06711056, .00583715)))) - 1;
    return sign(even) * (1 - sqrt(max(0, 1 - abs(even))));
}
// From light in nits to the signal of the display.
float3 Signal(float3 nits) {
    static const float3x3 toWide = { .6274039, .3292830, .0433131, .0690973, .9195404, .0113623, .0163914, .0880133, .8955953 };
    float3 light = pow(saturate(mul(toWide, max(nits, 0)) / 10000), .1593017578125);
    return pow((.8359375 + 18.8515625 * light) / (1 + 18.6875 * light), 78.84375);
}
// A field as bright as the setting inside one that is as bright as the display can get. They merge at the right setting.
float3 CalibrationLight(float2 pixel, float4 place, float peak, float3 around) {
    float2 inside = (pixel - place.xy) / place.zw;
    if (any(inside < 0) || any(inside > 1)) return around;
    float2 from = abs(pixel - place.xy - place.zw * .5) / min(place.z, place.w);
    return max(from.x, from.y) < .2 ? peak : max(from.x, from.y) < .42 ? 10000 : 0;
}
#if SCENE
float4 Finished(int2 pixel, int2 last) {
    float4 value = Picture.Load(int3(clamp(pixel, 0, last), 0));
    return float4(Decode(value.rgb), max(value.a, 1));
}
// Same edges and detail as the ordinary picture. Light above white keeps its own edges.
float4 Refined(int2 pixel, int2 last, float edges, float detail) {
    float4 value = Finished(pixel, last), north = Finished(pixel + int2(0, -1), last), south = Finished(pixel + int2(0, 1), last),
        west = Finished(pixel + int2(-1, 0), last), east = Finished(pixel + int2(1, 0), last);
    float3 smooth = edges > 0 ? FilterDisplayLinear(value.rgb, north.rgb, south.rgb, west.rgb, east.rgb, edges) : value.rgb;
    if (detail > 0 && all(smooth == value.rgb)) smooth = SharpenDisplayLinear(value.rgb, north.rgb, south.rgb, west.rgb, east.rgb, detail);
    return float4(smooth, value.a);
}
#endif
float4 PSMain(Output input) : SV_Target0 {
    int2 pixel = int2(input.Position.xy);
    float4 window = Window.Load(int3(pixel, 0));
    float3 nits = Decode(window.rgb) * input.Light.y;
#if SCENE
    float shown = 1 - window.a;
    if (shown > 0) {
        uint width, height; Picture.GetDimensions(width, height);
        int2 last = int2(width, height) - 1;
        float2 place = input.Position.xy * float2(width, height) / input.Settings.xy - .5;
        int2 corner = int2(floor(place)); float2 part = place - corner;
        float4 scene = Refined(corner, last, input.Settings.z, input.Settings.w);
        if (any(part > .001)) {
            float4 right = Refined(corner + int2(1, 0), last, input.Settings.z, input.Settings.w), below = Refined(corner + int2(0, 1), last, input.Settings.z, input.Settings.w),
                across = Refined(corner + 1, last, input.Settings.z, input.Settings.w);
            scene = lerp(lerp(scene, right, part.x), lerp(below, across, part.x), part.y);
        }
        // The interface was blended with the encoded colors of the ordinary picture. The same is done here with the wide ones.
        float3 interfaceShare = window.a > 0 ? max(0, window.rgb - Encode(scene.rgb) * shown) : 0;
        float3 wide = min(scene.rgb * scene.a * input.Light.x, input.Light.z);
        nits = Decode(Encode(wide / input.Light.y) * shown + interfaceShare) * input.Light.y;
    }
#endif
    if (input.Calibration.z > 0) nits = CalibrationLight(input.Position.xy, input.Calibration, input.Light.z, nits);
    // Ten bits, and noise of one step against visible borders in slow gradients.
    float3 signal = Signal(nits) + float3(Noise(input.Position.xy), Noise(input.Position.xy + 47), Noise(input.Position.xy + 113)) / 1023;
    return float4(saturate(signal), 1);
}
