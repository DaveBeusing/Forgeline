// Smoke is drawn at half resolution. Each pixel of the scene takes it from those neighbors that lie as deep as itself.
#include "Depth.hlsli"
#include "SmokeDepth.hlsli"
Texture2D<float4> Smoke : register(t0);
Texture2D<float> SceneDepth : register(t1);
cbuffer Constants : register(b0) { float4 Settings; };
struct Layer { float4 Position : SV_Position; nointerpolation float4 Settings : TEXCOORD0; };

Layer VSMain(uint id : SV_VertexID) {
    Layer o;
    o.Position = float4(float2((id << 1) & 2, id & 2) * float2(2, -2) + float2(-1, 1), 0, 1);
    o.Settings = Settings;
    return o;
}

float4 PSMain(Layer input) : SV_Target0 {
    int2 pixel = int2(input.Position.xy), size = int2(input.Settings.xy), room = (size + 1) / 2;
    float2 place = (pixel + .5) * .5 - .5, part = frac(place);
    int2 corner = int2(floor(place));
    float4 values[4]; int2 places[4];
    float clearest = 1;
    for (int i = 0; i < 4; i++) {
        places[i] = clamp(corner + int2(i & 1, i >> 1), 0, room - 1);
        values[i] = Smoke.Load(int3(places[i], 0));
        clearest = min(clearest, values[i].a);
    }
    if (clearest > .999) discard;
    float own = ViewDistance(DepthInside(SceneDepth, pixel, size), input.Settings.zw);
    float allowed = .4 + own * .01, total = 0;
    float4 smoke = 0;
    for (int j = 0; j < 4; j++) {
        float apart = abs(ViewDistance(SmokeDepth(SceneDepth, places[j], size), input.Settings.zw) - own);
        float near = (j & 1) != 0 ? part.x : 1 - part.x;
        near *= (j >> 1) != 0 ? part.y : 1 - part.y;
        // If no neighbor fits, the closest one is still the best.
        float share = near * (saturate(1.5 - apart / allowed) + .0001 / (1 + apart));
        smoke += values[j] * share; total += share;
    }
    smoke /= total;
    if (smoke.a > .999) discard;
    return smoke;
}
