struct TerrainSurface
{
    float3 Color;
    float3 Normal;
    float3 Orm;
};

// Smooth noise in [-1,1] from world position, two independent channels.
// Integer cells keep it identical on every chunk and at every zoom.
float2 TerrainCell(int2 cell)
{
    uint h = (uint)cell.x * 0x8da6b343u ^ (uint)cell.y * 0xd8163841u;
    h = (h ^ (h >> 15)) * 0x2c1b3c6du;
    h = (h ^ (h >> 12)) * 0x297a2d39u;
    h ^= h >> 15;
    return float2(h & 0xffffu, h >> 16) / 32767.5f - 1;
}

float2 TerrainNoise(float2 p)
{
    float2 cell = floor(p);
    float2 f = p - cell;
    f = f * f * f * (f * (f * 6 - 15) + 10);
    int2 c = (int2)cell;
    return lerp(lerp(TerrainCell(c), TerrainCell(c + int2(1, 0)), f.x),
        lerp(TerrainCell(c + int2(0, 1)), TerrainCell(c + int2(1, 1)), f.x), f.y);
}

// Bends the repeating texture grid, so that equal patches no longer stand in rows.
float3 BreakTerrainTiling(float3 p)
{
#if TERRAIN_DETAIL
    p.xz += TerrainNoise(p.xz / 83) * 13 + TerrainNoise(p.xz / 271 + 17.3) * 37;
#endif
    return p;
}

// Frays the middle of soft layer transitions. Ground that one material dominates and
// faint admixtures keep their weights.
float4 RoughenTerrainEdges(float2 p, float4 weights, uint slots)
{
#if TERRAIN_DETAIL
    float2 noise = TerrainNoise(p / 7.3) * .65 + TerrainNoise(p / 2.1 + 5.7) * .35;
    float4 slot = float4(slots & 255, (slots >> 8) & 255, (slots >> 16) & 255, slots >> 24);
    // Each material gets its own direction in the noise plane, independent of layer order.
    float4 transition = smoothstep(.12, .4, weights) * smoothstep(.12, .4, 1 - weights);
    weights *= exp2(4.5 * transition * (noise.x * cos(slot * 2.4) + noise.y * sin(slot * 2.4)));
    weights /= max(dot(weights, 1), .00001);
#endif
    return weights;
}

// Share of ground on which plants grow; paved and industrial ground stays even.
float TerrainNatural(float4 weights, uint slots)
{
    float4 slot = float4(slots & 255, (slots >> 8) & 255, (slots >> 16) & 255, slots >> 24);
    return dot(weights, lerp(1.0, 0.25, step(4.5, slot)));
}

// Large dry and lush areas on natural ground.
void ApplyTerrainVariation(float2 p, float natural, inout float3 color)
{
#if TERRAIN_DETAIL
    float2 variation = TerrainNoise(p / 19 + 1.9) * .3 + TerrainNoise(p / 53 + 3.1) * .35
        + TerrainNoise(p / 151 + 9.7) * .4 + TerrainNoise(p / 463) * .4;
    color *= 1 + natural * (variation.x * float3(.21, .18, .14) + variation.y * float3(.07, 0, -.04));
#endif
}

TerrainSurface SampleTerrainSurface(Material material,
    float3 p, float3 px, float3 py, float3 n, float2 scale, float3 tangent, float3 bitangent)
{
    float2 uv = p.xz * scale;
    // Not taken from neighboring pixels: they may have left out the materials.
    float2 uvDx = px.xz * scale;
    float2 uvDy = py.xz * scale;
    float slopeBlend = 0;
    bool xFace = abs(n.x) >= abs(n.z);
#if TERRAIN_DETAIL
    // Project from the side on steep ground; retain exactly three samples per layer.
    slopeBlend = smoothstep(RockSlopeStart, RockSlopeEnd, 1 - abs(n.y));
    uv = lerp(uv, (xFace ? p.zy : p.xy) * scale, slopeBlend);
    uvDx = lerp(uvDx, (xFace ? px.zy : px.xy) * scale, slopeBlend);
    uvDy = lerp(uvDy, (xFace ? py.zy : py.xy) * scale, slopeBlend);
    // From far away a texture's own patches are what repeats. Use its smoother mips
    // there and leave the variation to ApplyTerrainVariation.
    float tileFootprint = max(length(uvDx), length(uvDy));
    float smoothing = 1 + 3.5 * smoothstep(.005, .02, tileFootprint);
    uvDx *= smoothing;
    uvDy *= smoothing;
#endif
    TerrainSurface result;
    result.Color = Textures[material.BaseColor].SampleGrad(WorldMaterialSampler, uv, uvDx, uvDy).rgb;
    float3 encoded = DecodeNormal(Textures[material.Normal].SampleGrad(WorldMaterialSampler, uv, uvDx, uvDy).xyz);
    result.Normal = normalize(tangent * encoded.x + bitangent * encoded.y + n * encoded.z);
    result.Orm = Textures[material.Orm].SampleGrad(WorldMaterialSampler, uv, uvDx, uvDy).rgb;
#if TERRAIN_DETAIL
    float3 perturbation = xFace ? float3(0, encoded.y, encoded.x) : float3(encoded.x, encoded.y, 0);
    perturbation -= n * dot(perturbation, n);
    float3 sideNormal = normalize(n + perturbation * .35);
    result.Normal = normalize(lerp(result.Normal, sideNormal, slopeBlend));
#endif
    return result;
}

struct TerrainRows
{
    float2 Across;
    // How much of the ground is worked, and how much of that carries stubble.
    float Strength;
    float Stubble;
    // One on a ridge, minus one in a furrow; and its slope. Both fade before a furrow gets smaller than two pixels.
    float Ridge;
    float Slope;
    // Wider structure that is still visible from high above: ridges of the plough, passes and wheels of the machine.
    float Pass;
    float Wheels;
};

// Rows of a field. The ground carries their direction with twice its angle, see TerrainFieldRows.
TerrainRows FieldRows(float2 p, float4 ground, float footprint)
{
    TerrainRows rows = (TerrainRows)0;
#if TERRAIN_DETAIL
    float present = length(ground.yz);
    if (present > .01)
    {
        float angle = .5 * atan2(ground.z, ground.y);
        rows.Across = float2(cos(angle), sin(angle));
        rows.Strength = smoothstep(.45, .8, present);
        rows.Stubble = saturate(-ground.w);
        float2 bend = TerrainNoise(p / 9.1 + 4.3);
        float across = dot(p, rows.Across) + bend.x * .1;
        float turn = across * (6.2831853 / FurrowMeters);
        float visible = 1 - smoothstep(.3, .6, footprint / FurrowMeters);
        rows.Ridge = cos(turn) * visible;
        rows.Slope = -sin(turn) * visible;
        // Every fourth furrow is deeper, and every pass lies in the other direction.
        rows.Pass = cos(turn / 4) * .55 * (1 - smoothstep(.3, .6, footprint / (FurrowMeters * 4)))
            + clamp(sin(turn / 12) * 4, -1, 1) * .45 * (1 - smoothstep(.3, .6, footprint / (FurrowMeters * 12)));
        float lane = abs(frac(across / (FurrowMeters * 24)) - .5) * FurrowMeters * 24;
        float wheel = max(.45, footprint * .7);
        rows.Wheels = (1 - smoothstep(wheel * .5, wheel, abs(lane - 1.1))) * saturate(.9 / wheel);
    }
#endif
    return rows;
}

// The plough turns the grass under, and it does not grow where water stands for long.
float4 WorkTerrainSoil(float2 p, float4 weights, TerrainRows rows, float wet, uint slots)
{
#if TERRAIN_DETAIL
    float4 slot = float4(slots & 255, (slots >> 8) & 255, (slots >> 16) & 255, slots >> 24);
    float4 grass = 1 - step(.5, slot);
    float drowned = smoothstep(.85, 1.2, wet + TerrainNoise(p / 11 + 6.1).x * .45);
    float turned = dot(weights, grass) * max(rows.Strength * .85, drowned * .7);
    float4 soil = step(.5, slot) * (1 - step(1.5, slot));
    // Without soil in this chunk nothing can take the place of the grass.
    weights += (soil - grass) * turned * step(.5, dot(soil, 1));
    weights = max(weights, 0);
#endif
    return weights;
}

// Lets the higher material win where two of them meet: stones stick out of the soil and grass closes over flat ground.
// Far away the heights are no longer visible, and the plain weights return.
float4 BlendTerrainHeights(float4 weights, float4 heights, float footprint)
{
#if TERRAIN_DETAIL
    float near = 1 - smoothstep(.12, .5, footprint);
    float4 score = weights + (heights - .5) * .8 - 2 * (1 - saturate(weights * 8));
    float highest = max(max(score.x, score.y), max(score.z, score.w));
    float4 sharp = max(score - highest + .28, 0);
    weights = lerp(weights, sharp / dot(sharp, 1), near);
#endif
    return weights;
}

// Ploughed or harvested ground: color and relief of the rows, worn ground on the border where the machines turn.
void ApplyTerrainRows(TerrainRows rows, float4 weights, uint slots, inout float3 color, inout float3 normal, inout float roughness)
{
#if TERRAIN_DETAIL
    float4 slot = float4(slots & 255, (slots >> 8) & 255, (slots >> 16) & 255, slots >> 24);
    // Rock, gravel and paved ground cannot be worked.
    float strength = rows.Strength * dot(weights, 1 - step(2.5, slot));
    float straw = rows.Stubble * saturate(.42 + .42 * rows.Ridge + .16 * rows.Pass);
    color = lerp(color, float3(.34, .26, .125), strength * straw * .6);
    color *= 1 + strength * (rows.Ridge * .2 + rows.Pass * .1 - rows.Wheels * .28);
    float3 tilt = float3(rows.Across.x, 0, rows.Across.y) * -rows.Slope * (.5 - .2 * rows.Stubble);
    normal = normalize(normal + (tilt - normal * dot(tilt, normal)) * strength);
    roughness = saturate(roughness + strength * .04);
#endif
}

#if WET_REFLECTION
// How much standing water the place has that was looked at last.
static float TerrainPuddle = 0;
#endif

// Damp ground is darker and smoother. Water stands in the lowest places of the material.
void ApplyTerrainWater(float2 p, float wet, float height, float ridge, float4 weights, uint slots, float3 up, float snow,
    inout float3 color, inout float3 normal, inout float roughness)
{
#if TERRAIN_DETAIL
    float4 slot = float4(slots & 255, (slots >> 8) & 255, (slots >> 16) & 255, slots >> 24);
    // Soil stays open and holds water; grass hides most of it and stone lets it run off.
    float mud = dot(weights, step(1.5, slot) * (1 - step(2.5, slot)));
    float open = dot(weights, lerp(.35, 1, step(.5, slot) * (1 - step(2.5, slot))));
    wet = saturate(max(wet, mud * .45));
    float2 noise = TerrainNoise(p / 5.3 + 2.7) * .6 + TerrainNoise(p / 1.7 + 8.1) * .4;
    float damp = smoothstep(.05, .7, wet + noise.x * .12) * open;
    color *= 1 - .24 * damp * (1 - .8 * snow);
    roughness *= 1 - .22 * damp;
    float puddle = smoothstep(0, .1, wet * .95 - .42 - (height - .5) * .45 - ridge * .08 + noise.y * .3) * smoothstep(.45, .8, open);
#if WET_REFLECTION
    TerrainPuddle = puddle;
#endif
    // In winter the puddles are frozen.
    color = lerp(color, lerp(color * .5 + float3(.012, .013, .013), float3(.22, .29, .34), snow), puddle);
    roughness = lerp(roughness, .09 + .1 * snow, puddle);
    normal = normalize(lerp(normal, up, puddle * .95));
#endif
}

void ApplyTerrainMicroDetail(float3 p, float3 dx, float3 dy, inout float3 color, inout float3 normal)
{
#if TERRAIN_DETAIL
    // Fade before the detail approaches a pixel, independent of camera distance.
    float footprint = max(length(dx.xz), length(dy.xz)) / DetailTile;
    float fade = 1 - smoothstep(.08, .3, footprint);
    // Far ground keeps its exact values, and it saves the noise.
    [branch] if (fade <= 0) return;
    // Irregular bumps, half a detail tile apart. Regular waves show as a woven grid.
    float2 bumps = TerrainNoise(p.xz * (2 / DetailTile) + 11.3);
    color *= 1 + DetailColor * fade * bumps.x;
    float3 perturbation = float3(bumps.x, 0, bumps.y);
    perturbation -= normal * dot(perturbation, normal);
    normal = normalize(normal + DetailNormal * fade * perturbation);
#endif
}
