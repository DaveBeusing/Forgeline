using System.Security.Cryptography;
using System.Text;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Shows the land use of a real place: its ground materials and what grows there.</summary>
internal static class PlaceGroundCover
{
    /// <summary>Grass, dirt, mud, rock, gravel, industrial ground and concrete for one kind of ground.</summary>
    private static ReadOnlySpan<float> Mixture(PlaceGround ground, bool snow) => ground switch
    {
        PlaceGround.Lawn => [1, 0, 0, 0, 0, 0, 0],
        PlaceGround.Park => [.92f, .08f, 0, 0, 0, 0, 0],
        PlaceGround.Meadow => [.8f, .2f, 0, 0, 0, 0, 0],
        PlaceGround.Garden => [.6f, .4f, 0, 0, 0, 0, 0],
        PlaceGround.Scrub => [.6f, .4f, 0, 0, 0, 0, 0],
        PlaceGround.Field => [.2f, .8f, 0, 0, 0, 0, 0],
        PlaceGround.Wood => [.3f, .45f, .25f, 0, 0, 0, 0],
        PlaceGround.Soil => [.1f, .8f, 0, 0, .1f, 0, 0],
        PlaceGround.Sand => [0, .6f, 0, 0, .4f, 0, 0],
        PlaceGround.Rock => [.1f, .1f, 0, .8f, 0, 0, 0],
        PlaceGround.Water => [0, 0, .5f, 0, .5f, 0, 0],
        // Nobody clears the snow of yards and squares down to the stone.
        PlaceGround.Gravel => snow ? [.3f, .3f, 0, 0, .4f, 0, 0] : [.05f, .1f, 0, 0, .85f, 0, 0],
        PlaceGround.Industrial => snow ? [.2f, .4f, 0, 0, 0, .4f, 0] : [0, .1f, 0, 0, 0, .75f, .15f],
        PlaceGround.Paved => snow ? [.25f, .4f, 0, 0, 0, 0, .35f] : [0, .05f, 0, 0, 0, 0, .95f],
        _ => []
    };

    /// <summary>Replaces the ground of the climate. Steep ground stays rock, and where nothing is known the climate stays as it is.</summary>
    internal static void Blend(PlaceLandUse land, float x, float z, bool snow, Span<float> weights)
    {
        // A vertex lies at the corner of four cells. Their mean makes a soft edge.
        const float offset = PlaceLandUse.CellMeters / 2f;
        Span<float> mixed = stackalloc float[weights.Length];
        mixed.Clear();
        float known = 0;
        foreach ((float right, float down) in (ReadOnlySpan<(float, float)>)[(-offset, -offset), (offset, -offset), (-offset, offset), (offset, offset)])
        {
            ReadOnlySpan<float> mixture = Mixture(land.At(x + right, z + down), snow);
            if (mixture.IsEmpty) continue;
            known += .25f;
            for (int slot = 0; slot < mixture.Length; slot++) mixed[slot] += mixture[slot] * .25f;
        }
        const int rock = (int)TerrainMaterialSlot.Rock;
        float steep = Math.Clamp(weights[rock], 0, 1) * known, rest = 1 - known;
        for (int slot = 0; slot < weights.Length; slot++) weights[slot] = weights[slot] * rest + mixed[slot] * (1 - steep);
        weights[rock] += steep;
    }

    /// <summary>The woods of the picture are the cells that hide units and slow them down.</summary>
    internal sealed class Zones(PlaceLandUse land, WoodMap woods) : IScatterZones
    {
        /// <summary>The bushy rim of a wood.</summary>
        private const float RimMeters = 3;

        public string Sha256 { get; } = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes("place.zones.v1." + woods.Sha256)));

        public ScatterZone At(long xMillimeters, long zMillimeters)
        {
            float x = xMillimeters / 1000f, z = zMillimeters / 1000f;
            if (woods.Contains(x, z))
                return woods.Contains(x - RimMeters, z) && woods.Contains(x + RimMeters, z) && woods.Contains(x, z - RimMeters) && woods.Contains(x, z + RimMeters) ? ScatterZone.Core : ScatterZone.Edge;
            return land.At(x, z) switch
            {
                PlaceGround.Park or PlaceGround.Garden => ScatterZone.Park,
                // Trees that are too few for a wood are bushes here, so that no trunk pretends to hide a unit.
                PlaceGround.Scrub or PlaceGround.Wood => ScatterZone.Scrub,
                PlaceGround.Lawn => ScatterZone.Lawn,
                PlaceGround.Meadow or PlaceGround.Soil or PlaceGround.Open => ScatterZone.Open,
                _ => ScatterZone.Bare
            };
        }
    }

    /// <summary>The plants of the generated maps without spruces, which nobody plants in a park of a city.</summary>
    internal static EnvironmentScatterProfile Plants { get; } = new("scatter.place.v1",
        EnvironmentScatterProfile.TemperateWoods().Species.Where(static species => !species.AssetId.Contains("spruce", StringComparison.Ordinal) &&
            species.Classification is ScatterClassification.Tree or ScatterClassification.Shrub or ScatterClassification.Grass),
        maximumTotalInstances: 1_000_000, version: 2, woods: new());
}
