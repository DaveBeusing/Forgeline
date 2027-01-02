using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Joins the materials of chunks that lie side by side. A chunk carries four materials. One that its neighbor leaves out would end in
/// a straight line along their border, which shows from far away.
/// </summary>
/// <param name="normal">Direction of the ground at a place, measured across the borders of chunks.</param>
internal sealed class TerrainSplatBorders(TerrainPresentationProfile profile, IReadOnlyCollection<TerrainChunk> chunks,
    Func<TerrainChunk, int, int, Vector3> normal)
{
    private const int Side = TerrainChunkSplatData.ControlSamplesPerSide, Slots = TerrainPresentationProfile.MaterialSlotCount;
    /// <summary>Samples from the border over which a material that ends there fades.</summary>
    internal const int FadeSamples = 12;
    /// <summary>If less than this share is left, a material that all of the chunks have takes the place.</summary>
    private const float LeastShare = .25f;

    private readonly Dictionary<ChunkCoordinate, Lazy<TerrainMaterialSlot[]>> _palettes =
        chunks.ToDictionary(static chunk => chunk.Coordinate, chunk => new Lazy<TerrainMaterialSlot[]>(() => TerrainSplatMapBuilder.ChoosePalette(chunk, profile)));

    internal TerrainMaterialSlot[] Palette(ChunkCoordinate chunk) => _palettes[chunk].Value;

    /// <summary>Direction of the ground at a sample of a chunk.</summary>
    internal Vector3 Normal(TerrainChunk chunk, int x, int z) => normal(chunk, x, z);

    private uint? MaskOf(ChunkCoordinate chunk) => _palettes.TryGetValue(chunk, out var palette) ? Mask(palette.Value) : null;

    internal static uint Mask(IEnumerable<TerrainMaterialSlot> palette) => palette.Aggregate(0u, static (mask, slot) => mask | 1u << (int)slot);

    /// <summary>Takes away what the neighbors of a chunk do not have. Only as much as there is at the border, and less with every step from it.</summary>
    /// <param name="weights">All materials of all samples of the chunk.</param>
    internal void Fade(ChunkCoordinate chunk, Span<float> weights) => Fade(chunk, weights, Mask(Palette(chunk)), MaskOf);

    internal static void Fade(ChunkCoordinate chunk, Span<float> weights, uint own, Func<ChunkCoordinate, uint?> maskOf)
    {
        float[]? remove = null;
        var shared = new uint[Side * Side];
        Array.Fill(shared, own);
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            if (dx == 0 && dz == 0 || maskOf(new(chunk.X + dx, chunk.Z + dz)) is not { } mask || (own & ~mask) == 0) continue;
            remove ??= new float[weights.Length];
            uint missing = own & ~mask;
            for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
            {
                // The nearest place on the border, or the corner for a chunk across it.
                int atX = dx == 0 ? x : dx < 0 ? 0 : Side - 1, atZ = dz == 0 ? z : dz < 0 ? 0 : Side - 1;
                int away = Math.Max(Math.Abs(atX - x), Math.Abs(atZ - z));
                if (away >= FadeSamples) continue;
                shared[z * Side + x] &= mask;
                float share = 1 - away / (float)FadeSamples;
                share = share * share * (3 - 2 * share);
                int sample = (z * Side + x) * Slots, border = (atZ * Side + atX) * Slots;
                for (int slot = 0; slot < Slots; slot++)
                    if ((missing & 1u << slot) != 0) remove[sample + slot] = MathF.Max(remove[sample + slot], weights[border + slot] * share);
            }
        }
        if (remove is null) return;
        for (int sample = 0; sample < shared.Length; sample++)
        {
            float left = 0;
            for (int slot = 0; slot < Slots; slot++)
            {
                ref float weight = ref weights[sample * Slots + slot];
                weight = MathF.Max(0, weight - remove[sample * Slots + slot]);
                if ((own & 1u << slot) != 0) left += weight;
            }
            if (left < LeastShare && shared[sample] != 0) weights[sample * Slots + BitOperations.TrailingZeroCount(shared[sample])] += LeastShare - left;
        }
    }
}
