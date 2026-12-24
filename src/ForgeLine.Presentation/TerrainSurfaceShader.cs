using System.Globalization;

namespace ForgeLine.Presentation;

internal static class TerrainSurfaceShader
{
    internal static string Constants(TerrainSurfaceDetailSettings settings)
    {
        settings.Validate();
        return string.Create(CultureInfo.InvariantCulture, $"#define TERRAIN_DETAIL {(settings.Enabled ? 1 : 0)}\nstatic const float DetailTile = {settings.MicroTileMeters:R};\nstatic const float DetailColor = {settings.MicroColorStrength:R};\nstatic const float DetailNormal = {settings.MicroNormalStrength:R};\nstatic const float RockSlopeStart = {settings.RockSlopeStart:R};\nstatic const float RockSlopeEnd = {settings.RockSlopeEnd:R};\n");
    }

    internal const string Source = """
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

        // Large dry and lush areas on natural ground; paved and industrial ground stays even.
        void ApplyTerrainVariation(float2 p, float4 weights, uint slots, inout float3 color)
        {
        #if TERRAIN_DETAIL
            float4 slot = float4(slots & 255, (slots >> 8) & 255, (slots >> 16) & 255, slots >> 24);
            float natural = dot(weights, lerp(1.0, 0.25, step(4.5, slot)));
            float2 variation = TerrainNoise(p / 19 + 1.9) * .3 + TerrainNoise(p / 53 + 3.1) * .35
                + TerrainNoise(p / 151 + 9.7) * .4 + TerrainNoise(p / 463) * .4;
            color *= 1 + natural * (variation.x * float3(.21, .18, .14) + variation.y * float3(.07, 0, -.04));
        #endif
        }

        TerrainSurface SampleTerrainSurface(Texture2D baseMap, Texture2D normalMap, Texture2D ormMap,
            float3 p, float3 n, float2 scale, uint slot, float weight,
            float3 dx, float3 dy, float3 tangent, float3 bitangent)
        {
            float2 uv = p.xz * scale;
            float slopeBlend = 0;
            bool xFace = abs(n.x) >= abs(n.z);
        #if TERRAIN_DETAIL
            // The rock slot is uniform across the draw. Rotate its existing projection;
            // retain exactly three samples per layer, including on steep faces.
            if (slot == 3)
            {
                slopeBlend = smoothstep(RockSlopeStart, RockSlopeEnd, 1 - abs(n.y));
                float2 sideUv = (xFace ? p.zy : p.xy) * scale;
                uv = lerp(uv, sideUv, slopeBlend);
            }
        #endif
            // Derive the final projected coordinates before any per-pixel branch.
            float2 uvDx = ddx(uv);
            float2 uvDy = ddy(uv);
        #if TERRAIN_DETAIL
            // From far away a texture's own patches are what repeats. Use its smoother mips
            // there and leave the variation to ApplyTerrainVariation.
            float tileFootprint = max(length(uvDx), length(uvDy));
            float smoothing = 1 + 3.5 * smoothstep(.005, .02, tileFootprint);
            uvDx *= smoothing;
            uvDy *= smoothing;
        #endif
            TerrainSurface result;
            result.Color = baseMap.SampleGrad(WorldMaterialSampler, uv, uvDx, uvDy).rgb;
            float3 encoded = DecodeNormal(normalMap.SampleGrad(WorldMaterialSampler, uv, uvDx, uvDy).xyz);
            result.Normal = normalize(tangent * encoded.x + bitangent * encoded.y + n * encoded.z);
            result.Orm = ormMap.SampleGrad(WorldMaterialSampler, uv, uvDx, uvDy).rgb;
        #if TERRAIN_DETAIL
            float3 perturbation = xFace ? float3(0, encoded.y, encoded.x) : float3(encoded.x, encoded.y, 0);
            perturbation -= n * dot(perturbation, n);
            float3 sideNormal = normalize(n + perturbation * .35);
            result.Normal = normalize(lerp(result.Normal, sideNormal, slopeBlend));
        #endif
            return result;
        }

        void ApplyTerrainMicroDetail(float3 p, float3 dx, float3 dy, inout float3 color, inout float3 normal)
        {
        #if TERRAIN_DETAIL
            // Fade before the repeating detail approaches a pixel, independent of camera distance.
            float footprint = max(length(dx.xz), length(dy.xz)) / DetailTile;
            float fade = 1 - smoothstep(.08, .3, footprint);
            float2 phase = p.xz * (6.2831853 / DetailTile) * float2(1, .83);
            float2 waves = sin(phase);
            float variation = waves.x * waves.y;
            color *= 1 + DetailColor * fade * variation;
            float2 gradient = cos(phase) * waves.yx;
            float3 perturbation = float3(gradient.x, 0, gradient.y);
            perturbation -= normal * dot(perturbation, normal);
            normal = normalize(normal + DetailNormal * fade * perturbation);
        #endif
        }
        """;
}
