// What a battle leaves on terrain, roads and walls. It changes the material before the light falls on it.
// Follows LocalLightLists.hlsli and MaterialTable.hlsli.
#if SURFACE_MARKS
#include "Crater.hlsli"
struct MarkedSurface
{
    float3 Color;
    float3 Normal;
    float Roughness;
    float Occlusion;
};

struct SurfaceMark
{
    float3 Position;
    float Reach;
    float3 Normal;
    float Size;
    float Look;
    float Turn;
    float Strength;
    float Kind;      // 0: crater, 1: burnt or scorched, 2: crater in the deck of a building
};

static const float3 MarkSoil = float3(.23, .165, .1);
static const float MarkShade = 1.6;                    // brightest soil in a ground texture, see GroundMarkPainter.cs

SurfaceMark LoadSurfaceMark(uint number)
{
    uint address = SurfaceMarks + number * 48;
    float4 first = asfloat(LocalLightBuffer.Load4(address)), second = asfloat(LocalLightBuffer.Load4(address + 16)), third = asfloat(LocalLightBuffer.Load4(address + 32));
    SurfaceMark mark;
    mark.Position = first.xyz; mark.Reach = first.w;
    mark.Normal = second.xyz; mark.Size = second.w;
    mark.Look = third.x; mark.Turn = third.y; mark.Strength = third.z; mark.Kind = third.w;
    return mark;
}

// All marks and tracks of a square of the map in one texture: how much soil shows, and that times its brightness.
void ApplyGroundMarks(float3 position, float3 dx, float3 dy, float4 frame, float3 soil, float share, inout MarkedSurface surface)
{
    float2 square = position.xz / frame.w - frame.xy;
    if (any(square < 0) || any(square >= SurfaceMarkSide)) return;
    uint picture = LocalLightBuffer.Load(SurfaceMarkGround + ((uint)square.y * SurfaceMarkSide + (uint)square.x) * 4);
    [branch] if (picture == 0) return;
    picture--;
    float2 at = frac(square), right = dx.xz / frame.w, down = dy.xz / frame.w;
    float2 texel = VARYING_TEXTURE(picture).SampleGrad(ClampSampler, at, right, down).rg;
    [branch] if (texel.r < .02) return;
    float shade = min(texel.g * MarkShade / texel.r, MarkShade), cover = texel.r;
    // Half a meter is a coarse step close to the camera, so there the edge follows clods of earth.
    float near = 1 - smoothstep(.12, .5, max(length(dx.xz), length(dy.xz)));
    [branch] if (near > 0)
    {
        float clods = Billow(position.xz * 2.7) * .6 + Billow(position.xz * 7.1 + 3.7) * .4 - .5;
        cover = saturate(cover + near * clods * 1.1 * saturate(cover * (1 - cover) * 5));
        shade *= 1 + near * clods * .3;
        const float step = 1.0 / 512;
        float2 slope = float2(VARYING_TEXTURE(picture).SampleGrad(ClampSampler, at + float2(step, 0), right, down).r,
            VARYING_TEXTURE(picture).SampleGrad(ClampSampler, at + float2(0, step), right, down).r) - texel.r;
        surface.Normal = normalize(surface.Normal + float3(slope.x, 0, slope.y) * near * share);
    }
    cover *= share;
    surface.Color = lerp(surface.Color, soil * shade, cover);
    surface.Roughness = lerp(surface.Roughness, .92, cover);
    surface.Occlusion *= 1 - .15 * cover;
}

void ApplyCrater(SurfaceMark mark, float3 place, float3 right, float3 up, float alpha, float3 soil, inout MarkedSurface surface)
{
    CraterLook look = ReadCrater(mark.Look);
    float4 shape = CraterShapes[look.Variant];
    float2 seed = mark.Turn * float2(5.3, 2.9);
    float sine, cosine; sincos(mark.Turn, sine, cosine);
    float3 along = right * cosine + up * sine, across = up * cosine - right * sine;
    float2 at = float2(dot(place.xy, float2(cosine, sine)), dot(place.xy, float2(-sine, cosine)));
    float fine = Billow(place.xy * 9 + seed), step = .03;
    float edge = CraterDistance(at, look, shape, seed);
    float2 slope = float2(CraterHeight(CraterDistance(at + float2(step, 0), look, shape, seed), shape), CraterHeight(CraterDistance(at + float2(0, step), look, shape, seed), shape)) - CraterHeight(edge, shape);
    slope *= (1 - look.Apart) / (1.5 * step);
    // Thrown earth lies in rays outside the wall and thins out.
    float turn = atan2(at.y, at.x);
    float rays = shape.w > 0 ? .5 + .5 * cos(turn * shape.w + 5 * Billow(at * 2 + seed.yx)) : .55;
    float thrown = saturate(1 - (edge - .8) / (.25 + .45 * rays)) * smoothstep(.25, .75, fine + .35 * rays);
    alpha *= max(1 - smoothstep(.72, .98, edge + (fine - .5) * .25), thrown * .75) * (1 - smoothstep(.93, 1, length(place.xy)));
    // The middle is burnt.
    float bowl = 1 - smoothstep(.1, .55, edge);
    float3 color = soil * (.78 + (fine - .5) * .4) * (1 - .55 * bowl);
    // Grass and stones are thrown out, so little of their relief is left.
    float3 normal = normalize(lerp(surface.Normal, mark.Normal, .6) - (along * slope.x + across * slope.y) * .4);
    float roughness = .92, open = 1 - .35 * bowl;
    if (look.Wet > 0)
    {
        float level = .52 * look.Wet, water = 1 - smoothstep(level - .05, level + .02, edge);
        color = lerp(color * (1 - .35 * look.Wet), float3(.030, .034, .032), water * .85);
        roughness = lerp(lerp(.92, .55, look.Wet), .07, water);
        normal = normalize(lerp(normal, mark.Normal, water));
        open = lerp(open, 1, water);
    }
    surface.Color = lerp(surface.Color, color, alpha);
    surface.Normal = normalize(lerp(surface.Normal, normal, alpha));
    surface.Roughness = lerp(surface.Roughness, roughness, alpha);
    surface.Occlusion *= lerp(1, open, alpha);
}

void ApplyScorch(SurfaceMark mark, float3 place, float alpha, float3 soil, inout MarkedSurface surface)
{
    float2 seed = mark.Turn * float2(5.3, 2.9);
    float fine = Billow(place.xy * 9 + seed), r = length(place.xy);
    // Around a fire the grass is burnt in tongues, with pale ash close to the middle.
    bool burnt = mark.Look > .5;
    float edge = burnt ? r * (.7 + .6 * Billow(place.xy * 4.2 + seed)) : r * (.82 + .36 * Billow(place.xy * 2.6 + seed));
    alpha *= (1 - smoothstep(burnt ? .5 : .25, .95, edge)) * (.75 + .25 * fine) * (1 - smoothstep(.93, 1, r));
    float ash = burnt ? smoothstep(.5, .15, edge) * smoothstep(.45, .8, fine) : 0;
    surface.Color = lerp(surface.Color, lerp(soil * (.22 + .2 * fine), soil.ggg * 1.5, ash * .6), alpha);
    surface.Roughness = lerp(surface.Roughness, .96, alpha);
}

// Soot and earth that an explosion throws against a wall beside it. It depends on the distance alone, so nothing is drawn out.
void ApplySplash(SurfaceMark mark, float3 from, float alpha, float3 soil, inout MarkedSurface surface)
{
    float3 at = from / mark.Size;
    float2 side = float2(at.x + at.z, at.y) * 3 + mark.Turn;
    float away = length(at) * (.7 + .6 * Billow(side)) + .15 * (Billow(side * 3.1) - .5);
    alpha *= 1 - smoothstep(.25, .95, away);
    surface.Color = lerp(surface.Color, soil * (mark.Kind > .5 ? .3 : .55), alpha * lerp(.85, .4, saturate(surface.Normal.y)));
    surface.Roughness = lerp(surface.Roughness, .95, alpha);
}

// Facing: the direction of the surface without the relief of its material.
void ApplySharpMarks(float3 position, float3 facing, float ground, float4 first, float3 soil, inout MarkedSurface surface)
{
    float distance = mul(float4(position, 1), LocalLightView).w, share = 1 - smoothstep(.75, 1, distance / first.w);
    LocalLightWalk walk = FindInCluster(position, first.xy, SurfaceMarkLists);
    uint number;
    [loop] while (NextInCluster(walk, number))
    {
        SurfaceMark mark = LoadSurfaceMark(number);
        float3 from = position - mark.Position;
        if (dot(from, from) >= mark.Reach * mark.Reach) continue;
        float3 right = normalize(cross(mark.Normal, float3(0, 0, 1))), up = cross(right, mark.Normal);
        float3 place = float3(dot(from, right), dot(from, up), dot(from, mark.Normal)) / mark.Size;
        // A picture that lies on the ground would be drawn out on a wall.
        // A foundation has no soil to dig in either, so it only gets dirty.
        bool deck = mark.Kind > 1.5;
        float flat = ground > 0 || deck ? smoothstep(.45, .7, dot(facing, mark.Normal)) : 0, alpha = mark.Strength * (deck ? 1 : share);
        if (alpha <= 0) continue;
        [branch] if (flat < 1) ApplySplash(mark, from, alpha * (1 - flat), soil, surface);
        alpha *= flat * (1 - smoothstep(.12, .3, abs(place.z)));
        if (alpha <= 0 || dot(place.xy, place.xy) >= 1) continue;
        [branch] if (deck || mark.Kind < .5) ApplyCrater(mark, place, right, up, alpha, soil, surface);
        else ApplyScorch(mark, place, alpha, soil, surface);
    }
}

// View: from the surface to the camera.
// Ground: the share of the ground textures that shows here. Only the ground and what lies flat on it has them.
void ApplySurfaceMarks(float3 position, float3 view, float3 dx, float3 dy, float3 facing, float ground, inout MarkedSurface surface)
{
    float4 first = asfloat(LocalLightBuffer.Load4(SurfaceMarkFrame)), second = asfloat(LocalLightBuffer.Load4(SurfaceMarkFrame + 16));
    float3 soil = lerp(surface.Color, MarkSoil, second.z) * .42;
    [branch] if (ground > 0) ApplyGroundMarks(position, dx, dy, second, soil, ground, surface);
    [branch] if (first.z >= 1) ApplySharpMarks(position, facing, ground, first, soil, surface);
    // A painted slope can face away from the viewer, which no visible ground does. It would become black.
    view = normalize(view);
    surface.Normal = normalize(surface.Normal + view * max(0, .15 - dot(surface.Normal, view)));
}
#endif
