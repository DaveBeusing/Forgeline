using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class MapWaterTests
{
    private sealed record Map(BattlefieldDefinition Definition, TerrainWorld Terrain, MapWater Water);

    private static Map Load(string key)
    {
        MatchComposition composition = ScenarioRegistry.Default.Resolve(key);
        TerrainWorld terrain = composition.CreateTerrain(composition.Battlefield);
        return new(composition.Battlefield, terrain, MapWater.Create(composition.Battlefield, terrain)!);
    }

    public static TheoryData<string> Maps => [CentralDivideScenario.CompositionKey, SplitBasinBattlefield.CompositionKey, SettledBattlefields.CentralDivideKey];

    [Theory]
    [MemberData(nameof(Maps))]
    public void EveryAuthoredRiverFillsTheBlockersAndStaysShallowInCrossings(string key)
    {
        Map map = Load(key);
        map.Water.Validate();
        foreach (BattlefieldCrossingDefinition crossing in map.Definition.Crossings)
        {
            // Some water is there, beside the deck of a bridge as well.
            float x = map.Water.Course.At(crossing.Position.Z + 30).Position.X;
            Assert.InRange(map.Water.Depth(x, crossing.Position.Z + 30), .1f, MapWater.FordableDepthMeters);
        }
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public void TheDrawnGroundOnlyChangesWhereNoUnitCanGoAndNothingCanBeBuilt(string key)
    {
        Map map = Load(key);
        var buildable = new BattlefieldBuildableAreaQuery(map.Definition);
        AxisAlignedBounds world = map.Terrain.WorldBounds;
        Assert.Equal((world.Minimum.X, world.Minimum.Z, world.Maximum.X, world.Maximum.Z),
            (map.Water.Ground.WorldBounds.Minimum.X, map.Water.Ground.WorldBounds.Minimum.Z, map.Water.Ground.WorldBounds.Maximum.X, map.Water.Ground.WorldBounds.Maximum.Z));
        int changed = 0;
        for (float z = world.Minimum.Z + 1; z < world.Maximum.Z; z += 5)
        for (float x = world.Minimum.X + 1; x < world.Maximum.X; x += 5)
        {
            Assert.True(map.Terrain.TrySampleHeight(x, z, out float before));
            Assert.True(map.Water.Ground.TrySampleHeight(x, z, out float after));
            if (before == after) continue;
            changed++;
            Assert.True(after < before);
            Assert.Contains(map.Definition.StaticNavigationObstacles, b => x >= b.Minimum.X && x <= b.Maximum.X && z >= b.Minimum.Z && z <= b.Maximum.Z);
            Assert.All(map.Definition.Starts, start => Assert.False(buildable.IsBuildable(start.Player, new(new(x, 0, z), new(x, 0, z)))));
        }
        Assert.True(changed > 1_000);
    }

    [Fact]
    public void TheValidatorRejectsWaterOnOpenGroundAndDeepWaterInCrossings()
    {
        Map map = Load(SplitBasinBattlefield.CompositionKey);
        WaterCourse course = map.Water.Course;
        WaterCourse Moved(float x) => course with { Points = [.. course.Points.Select(p => p with { Position = p.Position + new Vector2(x, 0) })] };
        Assert.Throws<InvalidOperationException>(() => MapWater.Create(map.Definition, map.Terrain, Moved(60)).Validate());
        WaterCourse deep = course with { Points = [.. course.Points.Select(p => p with { DepthMeters = 2 })] };
        Assert.Contains("crossing", Assert.Throws<InvalidOperationException>(() => MapWater.Create(map.Definition, map.Terrain, deep).Validate()).Message);
        Assert.Throws<InvalidOperationException>(() => (course with { Points = [.. course.Points.Reverse()] }).Validate());
        Assert.Throws<InvalidOperationException>(() => (course with { Points = [course.Points[0]] }).Validate());
    }

    [Fact]
    public void WaterRunsDownhillAndNeverComesThroughADeck()
    {
        Map map = Load(CentralDivideScenario.CompositionKey);
        MapWater water = map.Water;
        for (float z = 8; z < 3_060; z += 8)
            if (water.Level(z + 8) - water.Level(z - 8) is var rise && MathF.Abs(rise) > .2f && MathF.Abs(water.Speed(z)) > .3f)
                Assert.True(MathF.Sign(water.Speed(z)) != MathF.Sign(water.Level(z + 12) - water.Level(z - 12)), $"Water runs uphill at {z}.");
        var layout = CrossingVisualLayout.Create(map.Definition, map.Terrain);
        for (float x = 1_516; x <= 1_556; x += 2)
        for (float z = 913; z <= 927; z += 2)
        {
            Assert.True(layout.TryDrivingSurface(new(x, 0, Math.Clamp(z, 915, 925)), out float deck, out _));
            Assert.True(water.SurfaceHeight(x, z) < deck);
        }
    }

    [Fact]
    public void WetGroundLiesAtTheRiverOnly()
    {
        Map map = Load(SplitBasinBattlefield.CompositionKey);
        Assert.Equal(1, map.Water.Wetness(1_024, 1_024, map.Water.Level(1_024)));
        Assert.Equal(0, map.Water.Wetness(900, 1_024, -5));
        TerrainPresentationProfile profile = AuthoredGroundDetail.CreateTerrainProfile(map.Definition, map.Terrain);
        var weights = new float[TerrainPresentationProfile.MaterialSlotCount];
        profile.CalculateMaterialWeights(new(1_024, 0, 960), Vector3.UnitY, weights);
        Assert.True(weights[(int)TerrainMaterialSlot.Gravel] > .7f);
        profile.CalculateMaterialWeights(new(1_047, 0, 960), Vector3.UnitY, weights);
        Assert.True(weights[(int)TerrainMaterialSlot.Mud] > .35f);
        // Copies of the profile keep the river.
        Assert.NotNull(profile.WithRegions([]).Water);
        Assert.NotNull(profile.WithFields(SettlementPlan.Empty).Water);
    }

    [Fact]
    public void TheWallsOfAGorgeKeepTheSunAway()
    {
        Map map = Load(CentralDivideScenario.CompositionKey);
        Vector3 place = new(1_536, map.Water.Level(500), 500);
        Assert.Equal(1, WaterSurfaceMesh.Sunlight(map.Water.Ground, place, Vector3.UnitY));
        Assert.Equal(0, WaterSurfaceMesh.Sunlight(map.Water.Ground, place, Vector3.Normalize(new(1, .3f, 0))));
    }

    [Fact]
    public void TheWavesReturnUnseen()
    {
        for (double seconds = 0; seconds < 12; seconds += .01)
        {
            Vector3 drift = WaterRenderer.Drift(seconds), next = WaterRenderer.Drift(seconds + .01);
            Assert.InRange(drift.Z, 0, 1);
            if (next.X < drift.X) Assert.True(drift.Z > .99f);
            if (next.Y < drift.Y) Assert.True(drift.Z < .01f);
        }
    }

    [Fact]
    public void VehiclesAndImpactsLeaveRipplesOnWaterOnly()
    {
        Map map = Load(SplitBasinBattlefield.CompositionKey);
        var ripples = new WaterRipples(map.Water);
        Vector3 ford = new(1_024, 0, 1_640), meadow = new(700, 0, 1_640);
        ripples.Observe(Snapshot(1, Tank(1, ford), Tank(2, meadow)), 1);
        Assert.Equal(0, ripples.Count);
        ripples.Observe(Snapshot(2, Tank(1, ford + new Vector3(4, 0, 0)), Tank(2, meadow + new Vector3(4, 0, 0))), 1.1);
        Assert.Equal(1, ripples.Count);
        RenderInstance hit = Impact(3, ford + new Vector3(0, 0, 20)), dry = Impact(4, meadow);
        ripples.Observe(Snapshot(3, hit, dry), 1.2);
        ripples.Observe(Snapshot(4, hit, dry), 1.3);
        Assert.Equal(2, ripples.Count);
        var written = new Vector4[WaterRipples.Maximum];
        ripples.Write(written, 1.3);
        Assert.Equal(1, written[0].W);
        Assert.Equal(.1f, written[0].Z, 3);
        Assert.Equal(0, written[2].W);
        ripples.Observe(Snapshot(5), 9);
        Assert.Equal(0, ripples.Count);

        static PresentationSnapshot Snapshot(ulong tick, params RenderInstance[] instances) => new(new(tick), TimeSpan.FromMilliseconds(50), instances.Length, instances);
        static RenderInstance Base(uint id, Vector3 position) => new(new EntityId(id, 1), new(position, Quaternion.Identity, Vector3.One), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, id);
        static RenderInstance Tank(uint id, Vector3 position) => Base(id, position) with { UnitFeature = new UnitFeaturePresentationMetadata(UnitIds.MainBattleTank, default) };
        static RenderInstance Impact(uint id, Vector3 position) => Base(id, position) with { VfxFeature = new(VfxEffectKind.ImpactExplosive, id, SpawnedAtTick: 3) };
    }

    [Fact]
    public void WaterDrawsRepeatablyBelowTheParticlesAndMovesOnItsOwn()
    {
        Map map = Load(SplitBasinBattlefield.CompositionKey);
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Water", 160, 90));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        TerrainPresentationProfile profile = AuthoredGroundDetail.CreateTerrainProfile(map.Definition, map.Terrain);
        var world = new RenderWorld();
        foreach (TerrainSurfaceDetailSettings detail in new[] { TerrainSurfaceDetailSettings.Default, TerrainSurfaceDetailSettings.Disabled })
        {
            using var water = new WaterRenderer(graphics, map.Water, SceneLightingSettings.Default, detail, moves: true);
            using var none = new WaterRenderer(graphics, null, SceneLightingSettings.Default, detail, moves: true);
            byte[] first = Capture(water, new(1_024, map.Water.Level(1_300), 1_300), 3), again = Capture(water, new(1_024, map.Water.Level(1_300), 1_300), 3);
            Assert.Equal(first, again);
            Assert.Equal(1, water.Diagnostics.DrawCalls);
            Assert.NotEqual(first, Capture(water, new(1_024, map.Water.Level(1_300), 1_300), 4));
            Assert.NotEqual(first, Capture(none, new(1_024, map.Water.Level(1_300), 1_300), 3));
            _ = Capture(water, new(400, 0, 1_300), 3);
            Assert.Equal(0, water.Diagnostics.DrawCalls);
        }

        byte[] Capture(WaterRenderer water, Vector3 target, double seconds)
        {
            var camera = ChunkDecorationFixture.Camera(target, 60);
            return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.BeginPass(GraphicsFramePass.World);
                if (water.Render(context, camera, world, seconds)) context.EndParticlePass();
            });
        }
    }
}
