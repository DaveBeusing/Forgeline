#include "Particle.hlsli"
#include "Depth.hlsli"
float Hash(float2 cell) { return frac(sin(dot(cell, float2(127.1,311.7))) * 43758.5453); }
float Billow(float2 p) {
    float2 cell = floor(p), part = frac(p); part = part * part * (3 - 2 * part);
    return lerp(lerp(Hash(cell), Hash(cell + float2(1,0)), part.x),
        lerp(Hash(cell + float2(0,1)), Hash(cell + float2(1,1)), part.x), part.y);
}
Texture2D<float> SceneDepth : register(t15);
float CraterHeight(float r) {
    float rim = (r - .66) / .13;
    return .3 * exp(-rim * rim) - .5 * (1 - smoothstep(.05, .62, r));
}
// Shadows, craters and scorch marks: projected onto the surface that the scene shows at this pixel.
float4 Ground(Output input, float depth, float sceneZ, float particleZ) {
    if (ShowsNothing(depth)) discard;
    float3 eye = float3(input.DepthSettings.zw, input.OutputSettings.w);
    float3 place = eye + (float3(input.Uv * 1.3, 0) - eye) * (sceneZ / particleZ);
    float r = length(place.xy); clip(1 - r);
    // What stands on the ground, such as a unit in a crater, stays clean.
    float alpha = input.Color.a * (1 - smoothstep(.12, .28, abs(place.z)));
    if (input.Shape.z < 8.5) return float4(0, 0, 0, alpha * (1 - r * r) * (1 - r * r));
    float2 seed = input.Shape.w * float2(5.3, 2.9);
    float coarse = Billow(place.xy * 2.6 + seed), fine = Billow(place.xy * 9 + seed);
    float edge = r * (.82 + .36 * coarse);
    if (input.Shape.z > 9.5) {
        alpha *= (1 - smoothstep(.25, .95, edge)) * (.75 + .25 * fine);
        return float4(input.Color.rgb * (.22 + .2 * fine), alpha);
    }
    float slope = (CraterHeight(edge + .03) - CraterHeight(edge - .03)) / .06;
    float relief = -slope * dot(place.xy / max(r, .001), input.Shape.xy);
    float soil = (1 - smoothstep(.6, .98, edge + (fine - .5) * .25));
    float3 color = input.Color.rgb * max(.12, .62 + (fine - .5) * .35 + relief * .75) ;
    return float4(color, alpha * soil);
}
float4 PSMain(Output input) : SV_Target0 {
    float radius = dot(input.Uv,input.Uv);
    int2 size; SceneDepth.GetDimensions(size.x, size.y);
    float depth = DepthInside(SceneDepth, int2(input.Position.xy), size);
    float sceneZ = ViewDistance(depth, input.DepthSettings.xy);
    float particleZ = ViewDistance(input.Position.z, input.DepthSettings.xy);
    bool grounded = input.Shape.z >= 7.5;
    float4 mark = 0;
    if (grounded) { mark = Ground(input, depth, sceneZ, particleZ); clip(mark.a-.001); }
    else { clip(1-radius); clip(input.Position.z-depth); }
    float fade = ShowsNothing(depth) ? 1 : saturate((sceneZ-particleZ) / .8);
    float coverage = pow(saturate(1-radius), input.Shape.z == 2 ? 1 : 2);
    float3 value = input.Color.rgb;
    if (input.Shape.z < 1.5 || input.Shape.z == 3) {
        // Ragged, slowly churning edges and a brighter crown give the puff volume.
        float2 place = input.Uv * 1.7 + input.Shape.w * float2(5.3, 2.9) - float2(0, input.DepthSettings.z * 1.2);
        float billow = Billow(place) * .65 + Billow(place * 2.3 + 4.1) * .35;
        coverage = smoothstep(.12, .75, (1 - radius) * 1.15 + (billow - .5) * .9);
        coverage *= saturate((1 - radius) * 4);
        if (input.Shape.z < 1.5) value *= .72 + .34 * (input.Uv.y * .5 + .5) + (billow - .5) * .5;
        else {
            // Soot eats into the fire from its cooler patches.
            value *= .55 + billow * .9;
            value = lerp(value, float3(.05,.042,.038), smoothstep(.55, .95, billow + input.DepthSettings.z * .9 - .1));
        }
    }
    if (input.Shape.z == 7) coverage = saturate((1 - radius) * 3);
    float alpha = input.Color.a * coverage * fade;
    if (grounded) { alpha = mark.a; value = mark.rgb; }
    clip(alpha-.001);
    if (input.OutputSettings.z < .5) {
        value *= input.OutputSettings.x;
        if (input.OutputSettings.y > .5) value = saturate((value*(2.51*value+.03))/(value*(2.43*value+.59)+.14));
        else value = saturate(value);
        value = lerp(1.055*pow(max(value,0),1.0/2.4)-.055,value*12.92,step(value,.0031308));
    }
    return float4(value,alpha);
}
