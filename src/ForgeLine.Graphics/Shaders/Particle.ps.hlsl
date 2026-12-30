#include "Particle.hlsli"
#include "Depth.hlsli"
float Hash(float2 cell) { return frac(sin(dot(cell, float2(127.1,311.7))) * 43758.5453); }
float Billow(float2 p) {
    float2 cell = floor(p), part = frac(p); part = part * part * (3 - 2 * part);
    return lerp(lerp(Hash(cell), Hash(cell + float2(1,0)), part.x),
        lerp(Hash(cell + float2(0,1)), Hash(cell + float2(1,1)), part.x), part.y);
}
Texture2D<float> SceneDepth : register(t15);
#ifdef PARTICLE_HALF
#include "SmokeDepth.hlsli"
#endif
float DepthBehind(Output input) {
    int2 size; SceneDepth.GetDimensions(size.x, size.y);
#ifdef PARTICLE_HALF
    return SmokeDepth(SceneDepth, int2(input.Position.xy), size);
#else
    return DepthInside(SceneDepth, int2(input.Position.xy), size);
#endif
}
// Several particles behind each other let through as much as this one alone. Its middle is as dense as all of them together,
// but the edge only gets a little harder, or a cloud of few particles would look like a heap of balls.
float Together(float strength, float coverage, float layers) {
    return layers == 1 ? strength * coverage : (1 - pow(saturate(1 - strength), layers)) * pow(saturate(coverage), pow(layers, -.35));
}
#ifdef PARTICLE_LOCAL_LIGHTS
#include "LocalLightFrame.hlsli"
cbuffer ParticleLights : register(b1) {
    float4 ShadowFrame[10];
    LOCAL_LIGHT_FRAME
};
#include "LocalLightLists.hlsli"
#endif
float3 SmokeLighting(float3 position) {
    float3 result = 0;
#ifdef PARTICLE_LOCAL_LIGHTS
    LocalLight light;
    LocalLightWalk walk = FindLocalLights(position);
    [loop] while (NextLocalLight(walk, light)) {
        float3 offset = light.Position - position;
        float share = dot(offset, offset) / (light.Radius * light.Radius);
        if (share < 1) result += light.Color * LocalLightFade(share);
    }
#endif
    return result;
}
#ifndef PARTICLE_NO_SHEET
Texture2D SheetFirst : register(t0);  // light from the right, from above and from the front, cover
Texture2D SheetSecond : register(t1); // light from the left, from below and from behind, glow
Texture2D SheetMotion : register(t2);
SamplerState LinearClamp : register(s1);
static const float SheetColumns = 16, MotionRange = .08, GlowRange = 2;
float2 SheetPlace(float2 local, float frame) {
    return (float2(fmod(frame, SheetColumns), floor(frame / SheetColumns)) + clamp(local, .012, .988)) / SheetColumns;
}
// Two neighboring frames, each moved along its own flow, so that few frames still look fluid.
void ReadSheet(float2 at, float mirror, float moment, out float4 first, out float4 second) {
    float2 local = float2(at.x * mirror, -at.y) * .5 + .5;
    float2 right = ddx(local) / SheetColumns, down = ddy(local) / SheetColumns;
    float frame = floor(moment), part = moment - frame;
    float2 flow = (SheetMotion.SampleGrad(LinearClamp, SheetPlace(local, frame), right, down).rg - .5) * 2 * MotionRange * float2(1, -1);
    float2 before = SheetPlace(local - flow * part, frame), after = SheetPlace(local + flow * (1 - part), frame + 1);
    first = lerp(SheetFirst.SampleGrad(LinearClamp, before, right, down), SheetFirst.SampleGrad(LinearClamp, after, right, down), part);
    second = lerp(SheetSecond.SampleGrad(LinearClamp, before, right, down), SheetSecond.SampleGrad(LinearClamp, after, right, down), part);
    float inside = all(abs(at) < 1) ? 1 : 0;
    first.a *= inside; second.a *= inside;
}
float4 ShadeSheet(Output input, float2 at, float edgeLight) {
    float4 first, second;
    ReadSheet(at, input.Shape.x, input.Light.w, first, second);
    float3 side = input.Light.xyz, share = side * side;
    float sun = dot(share, select(side >= 0, first.rgb, second.rgb));
    float sky = first.g * .6 + (first.r + second.r + first.b) * (.4 / 3);
    float3 value = input.Color.rgb * (1.15 * sun + .5 * sky);
    float rim = pow(saturate(1 - first.a), 2) * saturate(-side.z);
    value += input.Color.rgb * rim * edgeLight;
    value += input.Color.rgb * SmokeLighting(input.WorldPosition);
    float glow = second.a * second.a * GlowRange;
    float cover = max(first.a, saturate(glow * 1.4));
    float3 fire = glow * float3(4.2, .5 + 2.2 * saturate(glow * .45), .06 + 1.1 * pow(saturate(glow * .35), 2));
    return float4(value * (first.a / max(cover, .001)) + fire / max(cover, .02), cover * input.Color.a);
}
#endif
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
    if (input.Shape.z == 13) {
        float billow = Billow(place.xy * 5 + input.Shape.w * 2);
        float cover = (1 - smoothstep(.8, 1, r)) * (.65 + .35 * billow);
        float heightFade = 1 - smoothstep(.12, .28, abs(place.z));
        return float4(input.Color.rgb, input.Color.a * cover * heightFade);
    }
    // What stands on the ground, such as a unit in a crater, stays clean.
    float alpha = input.Color.a * (1 - smoothstep(.12, .28, abs(place.z)));
    if (input.Shape.z < 8.5) return float4(0, 0, 0, alpha * (1 - r * r) * (1 - r * r));
    // A mark is many times wider than a shadow, so the same share of it would reach up to the top of a wheel.
    alpha = input.Color.a * (1 - smoothstep(.05, .12, abs(place.z)));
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
float4 ToOutput(float3 value, float alpha, float4 settings) {
    if (settings.z < .5) {
        value *= settings.x;
        if (settings.y > .5) value = saturate((value*(2.51*value+.03))/(value*(2.43*value+.59)+.14));
        else value = saturate(value);
        value = lerp(1.055*pow(max(value,0),1.0/2.4)-.055,value*12.92,step(value,.0031308));
    }
    return float4(value, alpha);
}
#ifndef PARTICLE_NO_SHEET
float4 PSSheet(Output input) {
    float depth = DepthBehind(input);
    float sceneZ = ViewDistance(depth, input.DepthSettings.xy), particleZ = ViewDistance(input.Position.z, input.DepthSettings.xy);
    float2 at = input.Picture;
    float fade = 1;
    if (ReadPicture(input.Shape.z).Lies) {
        float3 eye = float3(input.DepthSettings.zw, input.OutputSettings.w);
        float3 place = eye + (float3(input.Uv * 1.3, 0) - eye) * (sceneZ / particleZ);
        fade = ShowsNothing(depth) ? 0 : 1 - smoothstep(.1, .22, abs(place.z));
        at = place.xy;
    }
    else fade = ShowsNothing(depth) ? 1 : saturate((sceneZ - particleZ) / .8);
    float4 color = ShadeSheet(input, at, 1.8);
    // Fade before the near plane clips a billboard into a hard edge.
    if (!ReadPicture(input.Shape.z).Lies) fade *= smoothstep(.25, 1.25, particleZ);
    if (!ReadPicture(input.Shape.z).Lies) color.a = Together(input.Color.a, color.a / max(input.Color.a, .001), input.DepthSettings.w);
    color.a *= fade;
    clip(color.a - .001);
    return ToOutput(color.rgb, color.a, input.OutputSettings);
}
#endif
float4 PSMain(Output input) : SV_Target0 {
#ifdef PARTICLE_NO_SHEET
    if (input.Shape.z >= SheetKind) discard;
#else
    if (input.Shape.z >= SheetKind) return PSSheet(input);
#endif
    // The pieces of a trail join to one band without round ends.
    bool trail = input.Shape.z == 11 && input.Shape.y == 0;
    bool rope = input.Shape.z == 14.5;
    if (trail || rope) input.Uv.x = 0;
    float radius = dot(input.Uv,input.Uv);
    float depth = DepthBehind(input);
    float sceneZ = ViewDistance(depth, input.DepthSettings.xy);
    float particleZ = ViewDistance(input.Position.z, input.DepthSettings.xy);
    bool grounded = (input.Shape.z >= 7.5 && input.Shape.z < 10.5) || input.Shape.z == 13;
    float4 mark = 0;
    if (grounded) { mark = Ground(input, depth, sceneZ, particleZ); clip(mark.a-.001); }
    else { clip(1-radius); clip(input.Position.z-depth); }
    float fade = ShowsNothing(depth) ? 1 : saturate((sceneZ-particleZ) / .8);
    float coverage = pow(saturate(1-radius), input.Shape.z == 2 ? 1 : 2);
    float3 value = input.Color.rgb;
    if (input.Shape.z == 14) {
        float2 capsule = float2(input.Uv.x, max(abs(input.Uv.y) - .65, 0) * 2.85);
        clip(1 - dot(capsule, capsule));
        coverage = .95;
        value *= .45 + .75 * sqrt(saturate(1 - input.Uv.x * input.Uv.x));
    }
    if (input.Shape.z < 1.5 || input.Shape.z == 3 || input.Shape.z == 11 || input.Shape.z == 12) {
        // Ragged, slowly churning edges and a brighter crown give the puff volume.
        float2 place = input.Uv * 1.7 + input.Shape.w * float2(5.3, 2.9) - float2(0, input.DepthSettings.z * 1.2);
        if (trail) place.x = input.Light.w * .8;
        float billow = Billow(place) * .65 + Billow(place * 2.3 + 4.1) * .35;
        coverage = smoothstep(.12, .75, (1 - radius) * 1.15 + (billow - .5) * .9);
        // A thin trail frays along its whole width.
        if (trail) coverage = smoothstep(.1, 1.1, 1 - radius + (billow - .5) * 2.6);
        coverage *= saturate((1 - radius) * 4);
        if (input.Shape.z < 1.5 || input.Shape.z == 11 || input.Shape.z == 12) {
            float3 normal = float3(input.Uv, sqrt(saturate(1 - radius)));
            float sun = saturate(dot(normal, input.Light.xyz));
            float rim = pow(saturate(radius), 2) * saturate(-input.Light.z);
            value *= .35 + .7 * sun + .2 * saturate(input.Uv.y) + (billow - .5) * .2 + 1.8 * rim;
        }
        else {
            // Soot eats into the fire from its cooler patches.
            value *= .55 + billow * .9;
            value = lerp(value, float3(.05,.042,.038), smoothstep(.55, .95, billow + input.DepthSettings.z * .9 - .1));
        }
    }
#ifndef PARTICLE_NO_SHEET
    if (input.Shape.z == 12) {
        Output cloud = input;
        cloud.Shape.x = 1;
        cloud.Light.w = 72 + floor(frac(input.Shape.w * .37) * 3) * 24 + input.DepthSettings.z * 23;
        // The puff reaches further than its picture, whose colors say nothing where it is empty. It has its own light at the edge.
        float4 picture = ShadeSheet(cloud, input.Uv, 0);
        value = lerp(value, picture.rgb, smoothstep(.3, 1, picture.a / max(input.Color.a, .001)));
    }
#endif
    if (input.Shape.z == 7) {
        // A broken lump, lighter on its upper side.
        float lump = Billow(input.Uv * 1.5 + input.Shape.w * float2(5.3, 2.9) + 7);
        coverage = saturate((1 - radius * (1 + 2.2 * lump)) * 3);
        value *= 1.2 + .8 * input.Uv.y;
    }
    if (rope) {
        coverage = saturate((1 - radius) * 3);
        value *= .7 + .6 * sqrt(saturate(1 - radius));
        fade = 1;
    }
    if (input.Shape.z == 15) {
        // Blades cover less of the way the further out they are. Four soft streaks follow them, and the tips draw a thin ring.
        float out_ = sqrt(radius), turn = atan2(input.Uv.y, input.Uv.x) * 4 + input.Shape.w * 4;
        float edge = max(fwidth(out_), .002) * 1.5;
        coverage = lerp(1, .5, smoothstep(.1, 1, out_)) * (.55 + .5 * pow(.5 + .5 * cos(turn), 2)) + .2 * smoothstep(.93, .97, out_);
        coverage = saturate(coverage) * smoothstep(.06, .12, out_) * saturate((1 - out_) / edge);
        fade = 1;
    }
    if (!grounded) fade *= smoothstep(.25, 1.25, particleZ);
    if (input.Shape.z < 1.5 || input.Shape.z == 11 || input.Shape.z == 12) value += input.Color.rgb * SmokeLighting(input.WorldPosition);
    float alpha = grounded ? mark.a : Together(input.Color.a, coverage, input.DepthSettings.w) * fade;
    if (grounded) value = mark.rgb;
    clip(alpha-.001);
    return ToOutput(value, alpha, input.OutputSettings);
}
