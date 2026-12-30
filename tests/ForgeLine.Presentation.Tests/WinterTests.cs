using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Presentation.Tests.AssetResidency;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class WinterTests
{
    private static readonly RenderInstance Tank = new(new(1, 1), new(Vector3.Zero, Quaternion.Identity, new(3, 2, 6)), new(1), default, RenderVisibilityMask.World,
        UnitFeature: new(UnitIds.MainBattleTank, UnitPresentationDamageState.Intact));

    [Fact]
    public void VehiclesAndSoldiersLeaveTheirWayAndItFadesInMatchTime()
    {
        var (terrain, ground) = Map();
        Vector2 start = SoftGround(terrain, ground);
        var graphics = new ResidencyDevice();
        using var traces = new GroundTraces(graphics, terrain, ground);
        RenderInstance squad = Tank with { Entity = new(2, 1), UnitFeature = new(UnitIds.RifleSquad, UnitPresentationDamageState.Intact) };
        for (int tick = 0; tick <= 20; tick++) Observe((ulong)tick, tick);
        // Two bands, with fresh snow between them. The place that the tank has not reached stays untouched.
        Assert.True(Deepest(start.X - 1.6f, start.X - .7f, start.Y + 6) > .5f);
        Assert.True(Deepest(start.X + .7f, start.X + 1.6f, start.Y + 6) > .5f);
        Assert.Equal(0, traces.DepthAt(start + new Vector2(0, 6)));
        Assert.Equal(0, Deepest(start.X - 2, start.X + 2, start.Y + 30));
        float boots = Deepest(start.X + 7, start.X + 9, start.Y + 6);
        Assert.InRange(boots, .15f, .62f);
        Assert.Empty(graphics.Textures);
        traces.Prepare(all: true);
        Assert.Equal(traces.TileCount, graphics.Textures.Count);
        Assert.All(graphics.Textures, texture => Assert.Equal((GroundTraces.Texels, GroundTraces.Mips), (texture.Description.Width, texture.Description.MipCount)));
        // A pause changes nothing, seven minutes of the match remove everything.
        long uploads = traces.Uploads;
        traces.Prepare(all: true);
        Assert.Equal(uploads, traces.Uploads);
        Observe(20 + (ulong)(GroundTraces.FadeSeconds * 20) + 200, 20);
        traces.Prepare(all: true);
        Assert.Equal(0, Deepest(start.X - 2, start.X + 9, start.Y + 6));

        void Observe(ulong tick, float way)
        {
            Vector3 place = new(start.X, 0, start.Y + way);
            RenderInstance[] shown = [Tank with { Transform = Tank.Transform with { Position = place } }, squad with { Transform = squad.Transform with { Position = place + Vector3.UnitX * 8 } }];
            traces.Observe(new(new SimulationTick(tick), TimeSpan.FromMilliseconds(50), shown.Length, shown, sessionId: new(7)));
        }

        float Deepest(float from, float to, float z)
        {
            float depth = 0;
            for (float x = from; x <= to; x += .25f) depth = MathF.Max(depth, traces.DepthAt(new(x, z)));
            return depth;
        }
    }

    [Fact]
    public void AUnitThatWasOutOfSightLeavesNoWayThroughTheFogAndMemoryStaysBounded()
    {
        var (terrain, ground) = Map();
        Vector2 start = SoftGround(terrain, ground);
        using var traces = new GroundTraces(new ResidencyDevice(), terrain, ground);
        Observe(1, start);
        Observe(2, start + new Vector2(0, 60));
        Assert.Equal(0, traces.TileCount);
        ulong tick = 3;
        for (float z = 40; z < terrain.WorldBounds.Maximum.Z; z += 200)
            for (float x = 40; x < terrain.WorldBounds.Maximum.X; x += 200)
            {
                Observe(tick++, new(x, z));
                Observe(tick++, new(x, z + 3));
            }
        Assert.InRange(traces.TileCount, 20, GroundTraces.MaximumTiles);

        void Observe(ulong at, Vector2 place) => traces.Observe(new(new SimulationTick(at), TimeSpan.FromMilliseconds(50), 1,
            [Tank with { Transform = Tank.Transform with { Position = new(place.X, 0, place.Y) } }], sessionId: new(7)));
    }

    [Theory]
    [InlineData(ParticleQuality.Low, 0)]
    [InlineData(ParticleQuality.Medium, 100)]
    [InlineData(ParticleQuality.Ultra, 300)]
    public void SnowFallsAroundTheCameraInAFixedAmount(ParticleQuality quality, int least)
    {
        SceneLightingSettings lighting = BiomeLook.For(BiomeProfiles.Winter).Light(SceneLightingSettings.Default, MatchDaylight.ClearDay);
        var air = new ClimateAir(quality, lighting, leaves: false);
        var camera = new RtsCamera(new() { InitialDistance = 120 });
        var tanks = new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 1, [Tank with { Transform = Tank.Transform with { Position = camera.Position } }]);
        air.Prepare(null, camera, 1);
        int flakes = air.Particles.Length;
        Assert.InRange(flakes, least, ClimateAir.CapacityOf(quality, lighting, false));
        GraphicsParticle[] before = air.Particles.ToArray();
        air.Prepare(null, camera, 0);
        Assert.Equal(before, air.Particles.ToArray());
        air.Prepare(tanks, camera, 0);
        Assert.Equal(quality == ParticleQuality.Low ? 0 : flakes + ClimateAir.PuffsPerEngine, air.Particles.Length);
        var crowd = new PresentationSnapshot(new SimulationTick(2), TimeSpan.FromMilliseconds(50), 200,
            [.. Enumerable.Range(1, 200).Select(i => Tank with { Entity = new((uint)i, 1), Transform = Tank.Transform with { Position = camera.Position } })]);
        air.Prepare(crowd, camera, .5);
        Assert.InRange(air.Particles.Length, 0, ClimateAir.CapacityOf(quality, lighting, false));
    }

    [Fact]
    public void OnlyWinterHasSnowAndShellsThrowItUp()
    {
        foreach (string id in BiomeProfiles.All)
        {
            BiomeLook look = BiomeLook.For(BiomeProfiles.ToChoice(id));
            Assert.Equal(id == BiomeProfiles.Winter, look.Snow > 0);
            Assert.Equal(id == BiomeProfiles.Winter, look.Traces);
            Assert.True(look.Uses("material.world.settlement") && look.Uses("mesh.world.forest"));
            Assert.Equal(id == BiomeProfiles.Winter, look.Uses("material.world.winter.fresh_snow"));
        }
        Assert.Equal(ImpactSurface.Snow, ImpactSurfaces.FromMaterial("material.world.winter.fresh_snow"));
        Assert.Equal(ImpactSurface.Snow, ImpactSurfaces.FromMaterial("material.world.winter.trampled_snow"));
        Assert.Equal(ImpactSurface.Earth, ImpactSurfaces.FromMaterial("material.world.winter.frozen_mud"));

        // Snow shares a constant with the light from the ground. Both have to come out again.
        SceneLightingSettings winter = BiomeLook.For(BiomeProfiles.Winter).Light(SceneLightingSettings.Default, MatchDaylight.ClearDay);
        float shared = winter.GroundAmbientFactor + 2 * SkyLight.PackCover(winter.Snow, winter.Moss, winter.Rain);
        Assert.Equal(SceneLightingSettings.Default.GroundAmbientFactor, shared % 2, 3);
        Assert.Equal(winter.Snow, MathF.Floor(shared / 2) / 15, 1);
    }

    [Fact]
    public void TheMeadowIsUnderTheSnow()
    {
        Span<float> weights = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
        weights[(int)TerrainMaterialSlot.GrassGround] = 1;
        Vector3 summer = GroundCoverField.Growth(weights, BiomeLook.Temperate.Meadow), winter = GroundCoverField.Growth(weights, BiomeLook.For(BiomeProfiles.Winter).Meadow);
        Assert.Equal(Vector3.UnitX, summer);
        Assert.Equal(0, winter.X);
        Assert.InRange(winter.Y, .05f, .3f);
    }

    private static (TerrainWorld, TerrainPresentationProfile) Map()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        return (terrain, TerrainPresentationProfile.CreateCentralDivide().WithBiome(BiomeLook.For(BiomeProfiles.Winter)));
    }

    /// <summary>The start of a way of 40 m over meadow and earth.</summary>
    private static Vector2 SoftGround(TerrainWorld terrain, TerrainPresentationProfile ground)
    {
        for (float z = 200; z < 1600; z += 40)
            for (float x = 200; x < 1600; x += 40)
                if (Enumerable.Range(0, 9).All(i => Soft(x, z + i * 5) && Soft(x + 8, z + i * 5))) return new(x, z);
        throw new InvalidOperationException("No soft ground.");

        bool Soft(float x, float z)
        {
            if (!terrain.TrySampleHeight(x, z, out float height)) return false;
            Span<float> weights = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
            ground.CalculateMaterialWeights(new(x, height, z), Vector3.UnitY, weights);
            return weights[(int)TerrainMaterialSlot.GrassGround] + weights[(int)TerrainMaterialSlot.Dirt] > .9f;
        }
    }
}
