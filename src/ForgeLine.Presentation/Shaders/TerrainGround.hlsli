struct TerrainGround
{
    float3 Color;
    float3 Normal;
    float3 Geometric;   // without the relief of the material
    float Occlusion;
    float Roughness;
    float Haze;
};

// Texels lie on the points of the ground, the first and the last one on the border of the tile.
float2 TerrainTexel(float2 share, float cells)
{
    return (share * cells + .5) / (cells + 1);
}

float3 TerrainNormal(uint surface, float2 share, float cells)
{
    float2 root = (VARYING_TEXTURE(surface).SampleLevel(ClampSampler, TerrainTexel(share, cells), 0).zw * 255 - 128) / 127;
    float2 slope = root * abs(root);
    return normalize(float3(slope.x, sqrt(max(0, 1 - dot(slope, slope))), slope.y));
}

// Slow waves over the whole map. They break up even ground, also from far away.
float TerrainMacro(float2 p)
{
    float broad = sin(p.x * .0019 + p.y * .0013);
    float second = sin(p.x * .0047 - p.y * .0039 + sin(p.y * .0011));
    return clamp(1 + broad * .055 + second * .025, .9, 1.08);
}

// The ground as a mean color. Materials are smaller than a few pixels here.
TerrainGround DistantGround(uint picture, float2 share, float cells, float2 p, float3 normal)
{
    float4 color = VARYING_TEXTURE(picture).SampleLevel(ClampSampler, TerrainTexel(share, cells), 0);
    TerrainGround ground;
    ground.Color = color.rgb * TerrainMacro(p);
    ApplyTerrainVariation(p, color.a, ground.Color);
    ground.Normal = ground.Geometric = normal;
    ground.Occlusion = .92;
    ground.Roughness = .92;
    ground.Haze = 0;
    return ground;
}

// Brightness, rows with twice their angle, and wetness above zero or stubble below it. See TerrainTexels.Work.
float4 TerrainWork(uint picture, float2 share, out float haze)
{
    float2 texel = share * 32;
    int2 low = min((int2)texel, 31);
    float2 part = texel - low;
    float4 result = 0;
    haze = 0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        int2 corner = int2(i & 1, i >> 1);
        float4 code = round(VARYING_TEXTURE(picture).Load(int3(low + corner, 0)) * 255);
        float weight = (corner.x != 0 ? part.x : 1 - part.x) * (corner.y != 0 ? part.y : 1 - part.y);
        float strength = code.z < 127.5 ? code.z / 127 : 0;
        float angle = code.x * (6.2831853 / 256);
        result += weight * float4(code.y / 127, cos(angle) * strength, sin(angle) * strength, (code.w - 128) / 127);
        haze += weight * max(0, code.z - 128) / 127;
    }
    return result;
}

// Up to four materials with their relief.
TerrainGround NearGround(PixelInput input, float2 share, float2 worldXZ, float3 dx, float3 dy, float footprint, float3 geometricNormal,
    float4 weights, uint paletteSlots)
{
    TerrainGround ground;
    ground.Haze = 0;
    float4 work = float4(1, 0, 0, 0);
    [branch] if ((input.Detail.x & 512) == 0) work = TerrainWork(input.Detail.w, share, ground.Haze);
    // Rain leaves puddles in every hollow. Stubble below zero keeps its look.
    if (work.w >= 0) work.w = max(work.w, SceneRain(input.SceneGroundTone.x) * .34);
    float3 tangent = float3(1, 0, 0) - geometricNormal * geometricNormal.x;
    if (dot(tangent, tangent) < .0001) tangent = float3(0, 0, 1) - geometricNormal * geometricNormal.z;
    tangent = normalize(tangent);
    float3 bitangent = -normalize(cross(geometricNormal, tangent));
    weights = RoughenTerrainEdges(worldXZ, weights, paletteSlots);
    TerrainRows rows = FieldRows(worldXZ, work, footprint);
    weights = WorkTerrainSoil(worldXZ, weights, rows, work.w, paletteSlots);
#if WET_REFLECTION
    // Dry ground has no puddles, so the rest is not needed.
    float4 kinds = float4(paletteSlots & 255, (paletteSlots >> 8) & 255, (paletteSlots >> 16) & 255, paletteSlots >> 24);
    [branch] if (max(work.w, dot(weights, kinds == 2) * .45) < .1)
    {
        ground.Color = 0; ground.Normal = ground.Geometric = geometricNormal; ground.Occlusion = ground.Roughness = 1;
        return ground;
    }
#endif
    // Most ground shows one or two materials. The others cost nothing.
    weights = select(weights > .008, weights, 0);
    weights /= max(dot(weights, 1), .00001);
    float3 texturePosition = BreakTerrainTiling(input.WorldPosition);
    TerrainSurface layers[4];
    float4 roughnesses = 0;
    [unroll] for (int layer = 0; layer < 4; layer++)
    {
        layers[layer] = (TerrainSurface)0;
        [branch] if (weights[layer] > 0)
        {
            Material material = Materials[input.LayerMaterials[layer]];
            float2 scale = layer == 0 ? input.LayerUvScale01.xy : layer == 1 ? input.LayerUvScale01.zw : layer == 2 ? input.LayerUvScale23.xy : input.LayerUvScale23.zw;
            layers[layer] = SampleTerrainSurface(material, texturePosition, dx, dy, geometricNormal, scale, tangent, bitangent);
            layers[layer].Color *= UnpackRgb10(input.LayerBaseColorPacked[layer]);
            roughnesses[layer] = material.Roughness;
        }
    }
    weights = BlendTerrainHeights(weights, float4(layers[0].Orm.b, layers[1].Orm.b, layers[2].Orm.b, layers[3].Orm.b), footprint);
    float3 normal = 0, orm = 0, color = 0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        normal += layers[i].Normal * weights[i];
        orm += layers[i].Orm * weights[i];
        color += layers[i].Color * weights[i];
    }
    normal = normalize(normal);
    float roughness = saturate(orm.g * dot(roughnesses, weights));
    color *= work.x * TerrainMacro(worldXZ);

    ApplyTerrainVariation(worldXZ, TerrainNatural(weights, paletteSlots), color);
    ApplyTerrainMicroDetail(input.WorldPosition, dx, dy, color, normal);
    ApplyTerrainRows(rows, weights, paletteSlots, color, normal, roughness);
    float snow = SceneSnow(input.SceneGroundTone.x);
    // The plough's furrows show their soil between the snowy ridges.
    [branch] if (snow > 0) color = lerp(color, float3(.115, .088, .064), rows.Strength * smoothstep(-.05, -.75, rows.Ridge) * .7);
    ApplyTerrainWater(worldXZ, work.w, orm.b, rows.Ridge * rows.Strength, weights, paletteSlots, geometricNormal, snow, color, normal, roughness);
    ground.Color = color;
    ground.Normal = normal;
    ground.Geometric = geometricNormal;
    ground.Occlusion = saturate(orm.r);
    ground.Roughness = roughness;
    return ground;
}

// Wheels and boots press the snow down until the dark ground comes through, see GroundTraces.cs.
void ApplyTraces(uint picture, float2 share, float2 p, float2 dx, float2 dy, float footprint, inout TerrainGround ground)
{
    float depth = VARYING_TEXTURE(picture).SampleGrad(ClampSampler, share, dx, dy).r;
    [branch] if (depth > .02)
    {
        const float texel = 1.0 / 512;
        float2 slope = float2(VARYING_TEXTURE(picture).SampleGrad(ClampSampler, share + float2(texel, 0), dx, dy).r,
            VARYING_TEXTURE(picture).SampleGrad(ClampSampler, share + float2(0, texel), dx, dy).r) - depth;
#if TERRAIN_DETAIL
        float near = 1 - smoothstep(.15, .6, footprint);
        depth = saturate(depth * (1 + near * (TerrainNoise(p / .45).x * .35 + TerrainNoise(p / .17 + 3.7).y * .25)));
#endif
        // Pressed snow turns grey first.
        ground.Color *= lerp(1, float3(.62, .65, .70), smoothstep(.02, .4, depth));
        ground.Color = lerp(ground.Color, float3(.115, .088, .064), smoothstep(.32, .72, depth) * .86);
        ground.Normal = normalize(ground.Normal + float3(slope.x, 0, slope.y) * 1.6);
        ground.Roughness = lerp(ground.Roughness, .72, depth);
        ground.Occlusion *= 1 - .25 * depth;
    }
}
