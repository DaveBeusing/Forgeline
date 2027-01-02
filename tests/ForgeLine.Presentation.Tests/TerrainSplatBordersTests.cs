using ForgeLine.Game;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class TerrainSplatBordersTests
{
    private const int Side = TerrainChunkSplatData.ControlSamplesPerSide, Slots = TerrainPresentationProfile.MaterialSlotCount;

    [Fact]
    public void NeighborsShowTheSameMaterialsAtTheirBorder()
    {
        MatchComposition composition = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey);
        TerrainWorld terrain = composition.CreateTerrain(composition.Battlefield);
        TerrainPresentationProfile profile = AuthoredGroundDetail.CreateTerrainProfile(composition.Battlefield, terrain);
        var tiles = new TerrainTiles(profile.Water!.Ground, profile);
        TerrainChunkSplatData[] splats = [.. Enumerable.Range(0, tiles.ChunkCount).AsParallel().AsOrdered().Select(index => tiles.BuildFine(index).Splat)];
        int different = 0;
        for (int z = 0; z < tiles.ChunksZ; z++)
        for (int x = 0; x < tiles.ChunksX; x++)
        {
            TerrainChunkSplatData here = splats[z * tiles.ChunksX + x];
            if (x + 1 < tiles.ChunksX) Compare(here, splats[z * tiles.ChunksX + x + 1], static i => (Side - 1, i), static i => (0, i));
            if (z + 1 < tiles.ChunksZ) Compare(here, splats[(z + 1) * tiles.ChunksX + x], static i => (i, Side - 1), static i => (i, 0));
        }
        // Otherwise there would be nothing to join.
        Assert.True(different > 20);

        void Compare(TerrainChunkSplatData a, TerrainChunkSplatData b, Func<int, (int, int)> atA, Func<int, (int, int)> atB)
        {
            if (TerrainSplatBorders.Mask(a.Palette) != TerrainSplatBorders.Mask(b.Palette)) different++;
            for (int i = 0; i < Side; i++)
                foreach (TerrainMaterialSlot slot in Enum.GetValues<TerrainMaterialSlot>())
                    Assert.InRange(Math.Abs(Weight(a, slot, atA(i)) - Weight(b, slot, atB(i))), 0, 3);
        }

        static int Weight(TerrainChunkSplatData splat, TerrainMaterialSlot slot, (int X, int Z) at)
        {
            for (int layer = 0; layer < TerrainChunkSplatData.LayerCount; layer++)
                if (splat.Palette[layer] == slot) return splat.Mips[0].Pixels[(at.Z * Side + at.X) * TerrainChunkSplatData.LayerCount + layer];
            return 0;
        }
    }

    [Fact]
    public void AMaterialEndsGraduallyAndOnlyWhereANeighborLacksIt()
    {
        const int grass = (int)TerrainMaterialSlot.GrassGround, rock = (int)TerrainMaterialSlot.Rock;
        var weights = new float[Side * Side * Slots];
        for (int i = 0; i < Side * Side; i++) (weights[i * Slots + grass], weights[i * Slots + rock]) = (.6f, .4f);
        uint both = TerrainSplatBorders.Mask([TerrainMaterialSlot.GrassGround, TerrainMaterialSlot.Rock]), one = TerrainSplatBorders.Mask([TerrainMaterialSlot.GrassGround]);
        TerrainSplatBorders.Fade(new(4, 4), weights, both, chunk => chunk == new ChunkCoordinate(5, 4) ? one : both);
        float before = .4f;
        for (int x = Side - 1 - TerrainSplatBorders.FadeSamples; x < Side; x++)
        {
            float now = weights[(7 * Side + x) * Slots + rock];
            Assert.InRange(before - now, 0, .07f);
            before = now;
        }
        Assert.Equal(0, before);
        Assert.Equal(.4f, weights[(7 * Side + 0) * Slots + rock]);
        Assert.Equal(.6f, weights[(7 * Side + Side - 1) * Slots + grass]);
        // Beyond the map there is no chunk that could lack something.
        float[] kept = [.. weights];
        TerrainSplatBorders.Fade(new(0, 0), weights, both, static _ => null);
        Assert.Equal(kept, weights);
    }
}
