// Reflections of what the picture already shows. A ray follows the mirrored direction through the scene depth until it
// goes behind something. Include Depth.hlsli first and name SceneDepth and ClampSampler.
Texture2D<float4> SceneColor : register(t14);

// What a ray needs of the camera: the columns of its matrix for x, y and w, and the range of ViewDistance.
struct ReflectionCamera { float4 X, Y, W; float2 Range; };

// Real water mirrors only 2 percent of what lies straight above it. The camera of the game looks down steeply, and there
// reflections would hardly be seen, so what the picture shows is mirrored at least this much.
static const float ReflectionLeast = .3;
static const float ReflectionReach = 60;
static const int ReflectionSteps = 24, ReflectionRefinements = 5;

float3 ReflectionPlace(ReflectionCamera camera, float3 world)
{
    float4 p = float4(world, 1);
    float w = dot(p, camera.W);
    return float3(dot(p, camera.X), dot(p, camera.Y), w);
}

// The color a ray finds, and in w how sure it is. Zero means that only the sky is known.
float4 TraceReflection(float3 from, float3 direction, ReflectionCamera camera)
{
    float3 start = ReflectionPlace(camera, from + direction * .1), end = ReflectionPlace(camera, from + direction * ReflectionReach);
    // The ray ends in front of the camera.
    if (end.z < .5) end = lerp(start, end, saturate((start.z - .5) / max(start.z - end.z, 1e-4)));
    int2 size;
    SceneDepth.GetDimensions(size.x, size.y);
    // Even steps on the screen: place and inverse distance change evenly there.
    float3 a = float3(start.xy / start.z * float2(.5, -.5) + .5, 1 / start.z), b = float3(end.xy / end.z * float2(.5, -.5) + .5, 1 / end.z);
    float2 way = b.xy - a.xy;
    float2 border = select(way > 0, 1 - a.xy, a.xy) / max(abs(way), 1e-6);
    float last = saturate(min(border.x, border.y));
    float before = 0, at = 0, earlier = start.z;
    [loop] for (int i = 1; i <= ReflectionSteps; i++)
    {
        at = last * i / ReflectionSteps;
        float3 place = lerp(a, b, at);
        float distance = 1 / place.z;
        float seen = ViewDistance(SceneDepth.Load(int3(min(int2(place.xy * size), size - 1), 0)), camera.Range);
        float behind = distance - seen;
        // Things are not endlessly thick, so a ray may pass behind them.
        if (behind > .02 + distance * .001 && behind < 2.5 + 2 * abs(distance - earlier))
        {
            [loop] for (int j = 0; j < ReflectionRefinements; j++)
            {
                float middle = (before + at) * .5;
                place = lerp(a, b, middle);
                seen = ViewDistance(SceneDepth.Load(int3(min(int2(place.xy * size), size - 1), 0)), camera.Range);
                if (1 / place.z > seen) at = middle; else before = middle;
            }
            place = lerp(a, b, at);
            seen = ViewDistance(SceneDepth.Load(int3(min(int2(place.xy * size), size - 1), 0)), camera.Range);
            float gap = abs(1 / place.z - seen);
            // The picture ends at its border, and the search after some way. Both fade.
            float2 inside = min(place.xy, 1 - place.xy);
            float sure = saturate(min(inside.x, inside.y) / .08) * (1 - smoothstep(.7, 1, at)) * saturate(2 - gap);
            return float4(SceneColor.SampleLevel(ClampSampler, place.xy, 0).rgb, sure);
        }
        before = at; earlier = distance;
    }
    return 0;
}
