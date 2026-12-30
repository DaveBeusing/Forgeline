// What an object is made of, from near: relief, tone and roughness of its paint, metal, concrete, brick, wood, cloth or
// rubber, and the dust and damage on it. Everything lies on the object itself, so it moves with every part.
static const float FineStart = 60, FineEnd = 130;  // meters to the camera
static const float FineTile = 2.56;                // meters, TILE_METERS in Author-Surfaces.py
static const uint FinePlan = 16;                   // FineSurfaces.Largest

struct FineSurface
{
    float3 Color, Normal;
    float Roughness, Metallic;
};

// The two sides that a place faces most, so that no direction is stretched. X and Y are the slope, Z the tone and W the roughness.
struct FineSides
{
    float2 First, Second, FirstX, FirstY, SecondX, SecondY;
    float Share;  // of the first side
};

float2 FineSide(float3 v, uint axis) { return axis == 0 ? float2(v.z, -v.y) : axis == 1 ? v.xz : float2(v.x, -v.y); }

FineSides FindFineSides(float3 position, float3 normal, float3 dx, float3 dy)
{
    float3 a = abs(normal);
    uint first = a.x > a.y && a.x > a.z ? 0 : a.y > a.z ? 1 : 2;
    uint least = a.x < a.y && a.x < a.z ? 0 : a.y < a.z ? 1 : 2;
    if (least == first) least = (first + 1) % 3;
    uint second = 3 - first - least;
    float2 share = saturate((float2(a[first], a[second]) - .5773) / .4227);
    share *= share;
    FineSides sides;
    sides.First = FineSide(position, first); sides.Second = FineSide(position, second);
    sides.FirstX = FineSide(dx, first); sides.FirstY = FineSide(dy, first);
    sides.SecondX = FineSide(dx, second); sides.SecondY = FineSide(dy, second);
    sides.Share = share.x + share.y > 1e-4 ? share.x / (share.x + share.y) : 1;
    return sides;
}

float4 ReadFine(uint number, FineSides sides, float scale)
{
    float4 first = VARYING_TEXTURE(number).SampleGrad(WorldMaterialSampler, sides.First * scale, sides.FirstX * scale, sides.FirstY * scale);
    [branch] if (sides.Share > .97) return first * 2 - 256.0 / 255;
    float4 second = VARYING_TEXTURE(number).SampleGrad(WorldMaterialSampler, sides.Second * scale, sides.SecondX * scale, sides.SecondY * scale);
    return lerp(second, first, sides.Share) * 2 - 256.0 / 255;
}

// Tilts the normal by a slope along the two sides. It needs no tangents, because the picture itself tells how the sides lie.
float3 TiltFine(float3 normal, float3 worldX, float3 worldY, float2 slope, FineSides sides)
{
    float acrossX = lerp(dot(slope, sides.SecondX), dot(slope, sides.FirstX), sides.Share);
    float acrossY = lerp(dot(slope, sides.SecondY), dot(slope, sides.FirstY), sides.Share);
    float3 first = cross(worldY, normal), second = cross(normal, worldX);
    float area = dot(worldX, first);
    float3 gradient = sign(area) * (acrossX * first + acrossY * second);
    return PbrNormalize(abs(area) * normal - gradient, normal);
}

// local: place on the object in meters. height: meters above its foot. dust: color and, in A, the damage from 0 to 1.
FineSurface AddFineSurface(FineSurface base, uint plan, float2 uv, float3 local, float3 localNormal, float height,
    float4 dust, float open, float distance, float3 world)
{
    float3 dx = ddx(local), dy = ddy(local), worldX = ddx(world), worldY = ddy(world);
    float near = 1 - smoothstep(FineStart, FineEnd, distance);
    [branch] if (plan == 0 || near <= 0) return base;
    Texture2D cells = VARYING_TEXTURE(plan - 1);
    float3 cell = cells.Load(int3(int2(frac(uv) * FinePlan), 0)).rgb * 255 + .5;
    uint number = uint(cell.x) | uint(cell.y) << 8, kind = uint(cell.z);
    [branch] if (kind == 0) return base;
    float3 metalCell = cells.Load(int3(0, FinePlan, 0)).rgb * 255 + .5;
    uint metal = uint(metalCell.x) | uint(metalCell.y) << 8;
    // Bare parts between painted ones share their texture cell.
    bool painted = kind == 1 && base.Metallic < .5;
    if (kind == 1 && !painted) number = metal;

    FineSides sides = FindFineSides(local, localNormal, dx, dy);
    float4 fine = ReadFine(number, sides, 1 / FineTile);
    // Large patches decide where dust stays and paint goes.
    float patches = ReadFine(metal, sides, .19 / FineTile).z * 2.2;
    float strength = near * smoothstep(.10, .24, base.Roughness);  // glass stays clean
    FineSurface result = base;
    result.Color *= max(0, 1 + strength * 1.5 * fine.z);
    result.Roughness = saturate(result.Roughness + strength * fine.w);

    // Damage scrapes paint off and leaves soot. The fine relief frays the border of every bare place, and without damage only
    // small chips are missing.
    float wear = dust.a, worn = smoothstep(1.05 - .95 * wear, 1.2 - .85 * wear, patches * .8 + abs(fine.z) * 2.4) * strength;
    [branch] if (painted && worn > .01)
    {
        float4 bare = ReadFine(metal, sides, 1 / FineTile);
        result.Color = lerp(result.Color, float3(.17, .16, .15) * (1 + 1.5 * bare.z), worn * .85);
        result.Metallic = lerp(result.Metallic, .85, worn);
        result.Roughness = lerp(result.Roughness, .46 + bare.w, worn);
        fine.xy = lerp(fine.xy, bare.xy, worn);
    }
    result.Color *= 1 - strength * wear * saturate(.45 + patches) * .55;

    // Dust comes from the ground: most of it low down, on flat tops and in corners.
    float low = saturate(1 - height / 1.4);
    float dirt = saturate((low * low * .85 + .22 * saturate(base.Normal.y) + .35 * (1 - open)) * (.75 + 1.1 * patches + .8 * fine.z)) * strength;
    result.Color = lerp(result.Color, dust.rgb * (1 + fine.z), dirt * .7);
    result.Metallic *= 1 - dirt;
    result.Roughness = lerp(result.Roughness, .95, dirt * .8);
    result.Normal = TiltFine(base.Normal, worldX, worldY, fine.xy * strength * (1 - .5 * dirt), sides);
    return result;
}
