#include "Water.hlsli"
#include "Depth.hlsli"
#include "SkyLight.hlsli"
Texture2D<float> SceneDepth : register(t15);
#if SCENE_REFLECTIONS
SamplerState ClampSampler : register(s1);
#include "SceneReflection.hlsli"
#endif
static const float WaterPi = 3.14159265;
#if LOCAL_LIGHTS
#include "LocalLightFrame.hlsli"
cbuffer WaterLights : register(b1) {
    float4 ShadowFrame[10];
    LOCAL_LIGHT_FRAME
    float4 CloudFrame;
};
#include "LocalLightLists.hlsli"
#include "Clouds.hlsli"
#endif

float WaterHash(float2 cell) { return frac(sin(dot(cell, float2(127.1, 311.7))) * 43758.5453); }

// Smooth noise and its slope, so that waves need no texture.
float3 WaterNoise(float2 at)
{
    float2 cell = floor(at), part = at - cell;
    float2 blend = part * part * (3 - 2 * part), change = 6 * part * (1 - part);
    float a = WaterHash(cell), b = WaterHash(cell + float2(1, 0)), c = WaterHash(cell + float2(0, 1)), d = WaterHash(cell + 1);
    float twist = a - b - c + d;
    return float3(a + (b - a) * blend.x + (c - a) * blend.y + twist * blend.x * blend.y,
        change * float2(b - a + twist * blend.y, c - a + twist * blend.x));
}

// Slope of the waves. Waves smaller than two pixels only flicker, so they fade.
float2 Waves(float2 at, float footprint)
{
    static const float2x2 Turn = { .8, .6, -.6, .8 };
    float2 total = 0;
    float frequency = .22, height = .30;
    [unroll] for (int i = 0; i < WAVES; i++)
    {
        float seen = saturate(2 - footprint * frequency * 4);
        float3 wave = WaterNoise(at * frequency);
        total += wave.yz * frequency * height * seen;
        at = mul(Turn, at) + 17.3;
        frequency *= 2.3; height *= .42;
    }
    return total;
}

// The current pulls foam into streaks. Along its direction the pattern is three times as long as across it.
float Streaks(float2 at, float2 along, float footprint)
{
    float2 place = float2(dot(at, float2(-along.y, along.x)), dot(at, along) * .3);
    return .5 + ((WaterNoise(place * .9).x - .5) * .6 + (WaterNoise(place * 2.3 + 7.1).x - .5) * .45 +
        (WaterNoise(place * 5.7 + 3.3).x - .5) * .3 * saturate(1.5 - footprint * 6)) * saturate(1.6 - footprint * .8);
}

// Long waves of the open sea. They stay visible far away.
float2 Swell(float2 at, float footprint)
{
    float3 slow = WaterNoise(float2(at.x * .018, at.y * .034) + 3.7), quick = WaterNoise(float2(at.x * .8 + at.y * .6, at.y * .8 - at.x * .6) * .083);
    return slow.yz * float2(.018, .034) * 1.9 * saturate(2 - footprint * .12) + quick.yz * .083 * .8 * saturate(2 - footprint * .33);
}

// Waves roll in over shallow ground, break and run out. Shore by shore they come at different times.
float Surf(float2 at, float water, float time)
{
    float offset = WaterNoise(at * .013).x * 2.2 + WaterNoise(at * .06 + 5.1).x * .35;
    float wave = frac(water * .62 + time + offset), crest = smoothstep(.52, .9, wave) * (1 - smoothstep(.9, 1, wave));
    float shallow = 1 - smoothstep(.5, 2.6, water), strong = .45 + .75 * WaterNoise(at * .021 + 11.3).x;
    return crest * shallow * strong + (1 - smoothstep(0, .3, water)) * .3;
}

float4 PSMain(WaterVertex input) : SV_Target0
{
    int2 size;
    SceneDepth.GetDimensions(size.x, size.y);
    float depth = DepthInside(SceneDepth, int2(input.Position.xy), size);
    float2 range = input.GroundToneRange.zw;
    // The ground is behind the water, otherwise it hides the water.
    clip(input.Position.z - depth);
    float near = ViewDistance(input.Position.z, range);
    float behind = ShowsNothing(depth) ? 1000 : ViewDistance(depth, range) - near;
    float distance = length(input.View);
    float3 view = input.View / distance;
    float along = behind * distance / near, water = along * view.y;

    float2 at = input.World.xz, flow = input.Flow.xy;
    float footprint = max(length(ddx(at)), length(ddy(at)));
#if DETAIL
    // Two pictures of the waves drift with the flow and take turns, because one alone would be torn apart by it.
    float2 first = at - flow * input.Drift.x, second = at - flow * input.Drift.y + 31.7;
    float2 waves = lerp(Waves(first, footprint), Waves(second, footprint), input.Drift.z);
#else
    float2 first = at - flow * input.Drift.x;
    float2 waves = Waves(first, footprint);
#endif
    float speed = length(flow), foam = max(input.Flow.z, 0);
    waves *= .5 + .5 * saturate(speed);
    [branch] if (input.Flow.z < 0)
    {
#if DETAIL
        waves = waves * 1.25 + lerp(Swell(first, footprint), Swell(second, footprint), input.Drift.z);
#else
        waves = waves * 1.25 + Swell(first, footprint);
#endif
        foam += Surf(at, water, input.Drift.w);
    }
    [unroll] for (int i = 0; i < RIPPLES; i++)
    {
        float4 ripple = input.Ripples[i];
        [branch] if (ripple.w > 0)
        {
            float2 away = at - ripple.xy;
            float radius = length(away), ring = radius - .6 - 2.4 * ripple.z, fade = saturate(1 - ripple.z / 3) * ripple.w;
            float shape = exp(-ring * ring * .9) * fade;
            waves += away / max(radius, .1) * cos(ring * 3.2) * shape * .7;
            foam += (.55 * shape + 1.4 * exp(-radius * radius * .5) * saturate(1 - ripple.z / 1.4) * ripple.w);
        }
    }
    float3 normal = normalize(float3(-waves.x, 1, -waves.y));

    float3 light = normalize(input.Light.xyz);
    float3 sun = input.DirectionalAmbient.rgb * input.Light.w * input.World.w;
#if LOCAL_LIGHTS
    sun *= CloudSun(input.World.xyz, light, CloudFrame);
#endif
    float3 sky = input.AmbientExposure.rgb * input.DirectionalAmbient.w;
    float3 daylight = sky + sun * saturate(light.y) / WaterPi;

    // Red light is lost first, so shallow water is clear, deeper water green and deep water dark.
    float3 passed = exp(-max(along, 0) * float3(.95, .42, .5));
    float open = dot(passed, float3(.3, .5, .2));
    float facing = saturate(dot(normal, view));
    float fresnel = .02 + .98 * pow(1 - facing, 5);
    float3 mirrored = reflect(-view, normal);
    // Waves too small to see blur the sky. The walls of a gorge hide part of it.
    SkyLight above = MakeSkyLight(light, input.DirectionalAmbient.rgb * input.Light.w, sky, input.GroundToneRange.x, input.GroundToneRange.y);
    float3 reflection = SkyReflection(above, normalize(float3(mirrored.x, abs(mirrored.y), mirrored.z)), lerp(.1, .4, saturate(footprint * .3))) * (.55 + .45 * input.World.w);
#if SCENE_REFLECTIONS
    // Banks, trees and bridges stand in front of the sky. Far away they are too small to be seen in the waves.
    [branch] if (footprint < .8)
    {
        ReflectionCamera camera = { input.CameraX, input.CameraY, input.CameraW, range };
        // Rays fan out less than the waves do, otherwise the edges of a reflection fall apart into single pixels.
        float3 calm = reflect(-view, normalize(float3(-waves.x * .4, 1, -waves.y * .4)));
        float4 found = TraceReflection(input.World.xyz, normalize(float3(calm.x, max(calm.y, .02), calm.z)), camera);
        found.a *= saturate(2 - footprint * 2.5);
        reflection = lerp(reflection, found.rgb, found.a);
        fresnel = max(fresnel, ReflectionLeast * found.a);
    }
#endif
    float3 middle = normalize(light + view);
    float sharp = lerp(420, 60, saturate(footprint * .6));
    float glint = pow(saturate(dot(normal, middle)), sharp) * (sharp + 8) / (8 * WaterPi) * (.02 + .98 * pow(1 - saturate(dot(middle, view)), 5));

    // Fires and lamps light the water and the foam, and the waves mirror them.
    float3 sparks = 0;
#if LOCAL_LIGHTS
    LocalLight lamp;
    LocalLightWalk walk = FindLocalLights(input.World.xyz);
    [loop] while (NextLocalLight(walk, lamp))
    {
        float3 way = lamp.Position - input.World.xyz;
        float share = dot(way, way) / (lamp.Radius * lamp.Radius);
        if (share >= 1) continue;
        float3 toLamp = normalize(way), between = normalize(toLamp + view);
        float3 arrives = lamp.Color * (LocalLightFade(share) * LocalLightVisibility(lamp, input.World.xyz));
        daylight += arrives * saturate(dot(normal, toLamp)) / WaterPi;
        sparks += arrives * min(pow(saturate(dot(normal, between)), 60) * 68 / (8 * WaterPi) * (.02 + .98 * pow(1 - saturate(dot(between, view)), 5)), 2.5);
    }
#endif
    float3 body = input.Color.rgb * daylight;
    float cover = saturate(1 - (1 - fresnel) * open);
    float3 color = (1 - fresnel) * body * (1 - open) + fresnel * reflection;
    color /= max(cover, .02);

    // Foam gathers where the water is broken and in a thin line along the shore.
    foam += (1 - smoothstep(0, .16, water)) * .22;
    float white = 0;
    [branch] if (foam > .02)
    {
        float2 course = speed > .01 ? flow / speed : float2(0, 1);
        float pattern = Streaks(first, course, footprint);
#if DETAIL
        pattern = lerp(pattern, Streaks(second, course, footprint), input.Drift.z);
#endif
        float soft = .2 + .2 * saturate(footprint);
        white = smoothstep(pattern - soft, pattern + soft, foam) * .6;
    }
    color = lerp(color, .62 * daylight, white);
    cover = lerp(cover, .9, white);
    // Closed clouds hide the disc of the sun. The sky then gives more light than the sun, and the waves only mirror the glow.
    float3 direct = input.DirectionalAmbient.rgb * input.Light.w * saturate(light.y) / WaterPi;
    float disc = smoothstep(.39, .45, dot(direct, 1) / max(dot(direct + sky, 1), 1e-4));
    color += (sun * min(glint, 2.5) * disc + sparks) * (1 - white) / max(cover, .1);
    // The ground below already shows the haze.
    cover *= saturate(water / .05) * (1 - input.Flow.w);
    clip(cover - .003);
#if !LINEAR_SCENE
    color *= input.AmbientExposure.w;
    if (SkyMapsTones(input.GroundToneRange.y)) color = saturate(color * (2.51 * color + .03) / (color * (2.43 * color + .59) + .14));
    color = saturate(color);
    color = lerp(1.055 * pow(max(color, .0031308), 1 / 2.4) - .055, color * 12.92, step(color, .0031308));
#endif
    return float4(color, cover);
}
