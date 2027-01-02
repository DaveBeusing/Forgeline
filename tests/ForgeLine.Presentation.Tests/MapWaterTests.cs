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
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void FailedWaterAllocationsReleaseEverythingBeforeRetry(int failBuffer)
    {
        Map map = Load(SplitBasinBattlefield.CompositionKey);
        using var graphics = new WaterDevice(failBuffer);
        Assert.Throws<InvalidOperationException>(() => new WaterRenderer(graphics, map.Water, SceneLightingSettings.Default, TerrainSurfaceDetailSettings.Default, true));
        Assert.All(graphics.Inner.Buffers, buffer => Assert.Equal(1, buffer.DisposeCount));
        Assert.All(graphics.Inner.Pipelines, pipeline => Assert.Equal(1, pipeline.DisposeCount));
        graphics.Inner.FailBufferCreation = 0;
        using var retry = new WaterRenderer(graphics, map.Water, SceneLightingSettings.Default, TerrainSurfaceDetailSettings.Default, true);
        retry.Dispose();
        Assert.All(graphics.Inner.Buffers, buffer => Assert.Equal(1, buffer.DisposeCount));
        Assert.All(graphics.Inner.Pipelines, pipeline => Assert.Equal(1, pipeline.DisposeCount));
    }

    [Fact]
    public void OnlyCurrentlyShownVehiclesKeepWakeHistory()
    {
        var ripples = new WaterRipples(Load(SplitBasinBattlefield.CompositionKey).Water);
        RenderInstance tank = new(new(1, 1), new(new(1024, 0, 1640), Quaternion.Identity, Vector3.One), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, UnitFeature: new(UnitIds.MainBattleTank, default));
        for (uint index = 1; index <= 100; index++)
        {
            var snapshot = Snapshot(index, tank with { Entity = new(index, 1) });
            ripples.Observe(snapshot, 1);
            ripples.Observe(snapshot, 1.1); // Same published snapshot retains its valid history.
            Assert.Equal(1, ripples.TrackedVehicles);
            Assert.Equal(0, ripples.Count);
        }
        ripples.Observe(Snapshot(101), 1.2);
        Assert.Equal(0, ripples.TrackedVehicles);
        ripples.Observe(Snapshot(102, tank with { Entity = new(100, 1), Transform = tank.Transform with { Position = new(1028, 0, 1640) } }), 1.3);
        Assert.Equal(0, ripples.Count); // Hidden travel cannot create a wake on reappearance.
        ripples.Observe(Snapshot(103, tank with { Entity = new(100, 1), Transform = tank.Transform with { Position = new(1032, 0, 1640) } }), 1.4);
        Assert.Equal(1, ripples.Count);
        static PresentationSnapshot Snapshot(ulong tick, params RenderInstance[] instances) => new(new(tick), TimeSpan.FromMilliseconds(50), instances.Length, instances);
    }

    // Reuses the existing submission allocation double; only water capabilities/diagnostics differ.
    private sealed class WaterDevice(int failBuffer) : IGraphicsDevice
    {
        internal RenderSubmission.SubmissionGraphics.FakeGraphicsDevice Inner { get; } = new() { FailBufferCreation = failBuffer };
        public bool SupportsParticleRendering => true;
        public GraphicsDiagnostics Diagnostics => new(new("test",0,false,"test",false),new(160,90,3,0,false,"test"));
        public void ConfigureParticleDepth(bool enabled) { }
        public IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description) => Inner.CreateGraphicsPipeline(description);
        public IGraphicsBuffer CreateBuffer(GraphicsBufferDescription description) => Inner.CreateBuffer(description);
        public IGraphicsTexture CreateTexture(GraphicsTextureData texture) => Inner.CreateTexture(texture);
        public void RenderFrame(GraphicsColor color, Action<IGraphicsCommandContext>? record = null) => Inner.RenderFrame(color, record);
        public void Resize(int width, int height) { } public void WaitForIdle() { } public void Dispose() => Inner.Dispose();
    }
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
    public void RippleHistoryUsesFullEntityGenerationAndResetsBetweenSessions()
    {
        Map map = Load(SplitBasinBattlefield.CompositionKey);
        var ripples = new WaterRipples(map.Water);
        var position = new Vector3(1024, 0, 1660);
        RenderInstance hit = new(new EntityId(9, 1), new(position, Quaternion.Identity, Vector3.One), new(1),
            RenderMaterialHandle.Default, RenderVisibilityMask.World, VfxFeature: new(VfxEffectKind.ImpactExplosive, 77, SpawnedAtTick: 1));
        ripples.Observe(Snapshot(1, 1, hit), 1);
        Assert.Equal(1, ripples.Count);
        ripples.Observe(Snapshot(2, 1, hit), 1.1);
        Assert.Equal(1, ripples.Count);
        ripples.Observe(Snapshot(3, 1, hit with { Entity = new EntityId(9, 2) }), 1.2);
        Assert.Equal(2, ripples.Count);
        ripples.Observe(Snapshot(1, 2), 1.3);
        Assert.Equal(0, ripples.Count);
        ripples.Observe(Snapshot(2, 2, hit), 1.4);
        Assert.Equal(1, ripples.Count);
        static PresentationSnapshot Snapshot(ulong tick, ulong session, params RenderInstance[] instances) =>
            new(new(tick), TimeSpan.FromMilliseconds(50), instances.Length, instances, sessionId: new(session));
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

    [Fact]
    public void WavesMirrorTheSunButNotThroughClosedClouds()
    {
        Map map = Load(SplitBasinBattlefield.CompositionKey);
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Water Glint", 160, 90));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        Vector3 target = new(1_024, map.Water.Level(1_300), 1_300);
        var camera = ChunkDecorationFixture.Camera(target, 60);
        var world = new RenderWorld();
        foreach (string climate in BiomeProfiles.All)
            foreach (MatchDaylight daylight in Enum.GetValues<MatchDaylight>())
            {
                // The sun stands at its own height, turned to where the camera sees it in the water.
                SceneLightingSettings light = BiomeLook.For(BiomeProfiles.ToChoice(climate)).Light(MatchDaylightPresets.Lighting(daylight, SceneLightingSettings.Default), daylight);
                Vector3 away = target - camera.Position, sun = Vector3.Normalize(light.DirectionToLight);
                Vector2 course = Vector2.Normalize(new(away.X, away.Z)) * MathF.Sqrt(1 - sun.Y * sun.Y);
                light = light with { DirectionToLight = new(course.X, sun.Y, course.Y) };
                int with = Brightest(light), without = Brightest(light with { DirectionalColor = light.DirectionalColor * .001f });
                TestContext.Current.TestOutputHelper!.WriteLine($"{climate} {daylight}: brightest {with}, without sun {without}");
                if (daylight == MatchDaylight.Overcast) Assert.InRange(with, 0, without + 60);
                else Assert.True(with > without + 60, $"{climate} {daylight}: {with} against {without}");
            }

        int Brightest(SceneLightingSettings light)
        {
            using var water = new WaterRenderer(graphics, map.Water, light, TerrainSurfaceDetailSettings.Default, moves: true);
            byte[] pixels = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.BeginPass(GraphicsFramePass.World);
                if (water.Render(context, camera, world, 3)) context.EndParticlePass();
            });
            return pixels.Where((_, index) => index % 4 == 1).Max();
        }
    }

    [Theory]
    [InlineData(160, 90, false)]
    [InlineData(160, 90, true)]
    [InlineData(320, 180, false)]
    [InlineData(320, 180, true)]
    public void FiresLightTheWaterAroundThem(int requestedWidth, int requestedHeight, bool diagnosticCapture)
    {
        Map map = Load(SplitBasinBattlefield.CompositionKey);
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Water at Night", requestedWidth, requestedHeight));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        graphics.ConfigureLocalLights(new(1));
        var world = new RenderWorld();
        var lighting = SceneLightingSettings.Default with { DirectionalIntensity = .2f, AmbientIntensity = .1f };
        using var water = new WaterRenderer(graphics, map.Water, lighting, TerrainSurfaceDetailSettings.Default, moves: true);
        Vector3 target = new(1_024, map.Water.Level(1_300), 1_300);
        var camera = ChunkDecorationFixture.Camera(target, 60);
        var lights = new GraphicsLocalLightFrame();
        // Win32 can enlarge a narrow titled window. Both the light clusters and pixel addresses must use the actual surface.
        int width = graphics.Diagnostics.Surface.Width, height = graphics.Diagnostics.Surface.Height;
        byte[] dark = Capture(false), lit = Capture(true);
        Assert.Equal(width * height * 4, dark.Length);
        Assert.Equal(dark.Length, lit.Length);
        int center = (height / 2 * width + width / 2) * 4, corner = (2 * width + 2) * 4;
        TestContext.Current.TestOutputHelper!.WriteLine($"Requested {requestedWidth}x{requestedHeight}, surface {width}x{height}, diagnostic={diagnosticCapture}; " +
            $"dark RGB={dark[center]},{dark[center + 1]},{dark[center + 2]}; lit RGB={lit[center]},{lit[center + 1]},{lit[center + 2]}.");
        Assert.True(lit[center] > dark[center] + 10, $"Water center red: dark={dark[center]}, lit={lit[center]}.");
        Assert.Equal(dark[corner..(corner + 4)], lit[corner..(corner + 4)]);
        Assert.Equal(dark, Capture(false));

        byte[] Capture(bool fire)
        {
            lights.Begin(camera.GetMatrices(width, height).ViewProjection);
            if (fire) lights.Add(new(target + Vector3.UnitY * 3, 14, new(9, 4, 1)));
            void Record(IGraphicsCommandContext context)
            {
                context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1));
                context.EndDirectionalShadowPass();
                context.SetLocalLights(lights);
                context.BeginPass(GraphicsFramePass.World);
                if (water.Render(context, camera, world, 3)) context.EndParticlePass();
            }
            // Evidence recording uses the CPU cluster builder; ordinary capture exercises GPU compute.
            return diagnosticCapture ? graphics.CaptureFrameDiagnostics(GraphicsColor.ForgeLineClear, Record,
                GraphicsCaptureStages.FinalColor).FinalRgba : graphics.CaptureFrame(GraphicsColor.ForgeLineClear, Record);
        }
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public void AGorgeEndsInABankAndNotInAWall(string key)
    {
        Map map = Load(key);
        // Steps of 4 m along the river. An end was up to 30 m high and upright.
        float steepest = 0;
        for (float z = 4; z < map.Terrain.WorldBounds.Maximum.Z - 4; z += 4)
        {
            float x = MathF.Round(map.Water.Course.At(z).Position.X / 4) * 4;
            Assert.True(map.Water.Ground.TrySampleHeight(x, z, out float here));
            Assert.True(map.Water.Ground.TrySampleHeight(x, z + 4, out float next));
            steepest = MathF.Max(steepest, MathF.Abs(next - here));
        }
        Assert.InRange(steepest, 0, 12);
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public void NoPitLiesAloneBetweenTwoBuildAreas(string key)
    {
        Map map = Load(key);
        float from = float.NaN;
        for (float z = 2; z < map.Terrain.WorldBounds.Maximum.Z; z += 4)
        {
            bool cut = map.Water.IsCut(map.Water.Course.At(z).Position.X, z);
            if (cut && float.IsNaN(from)) from = z;
            if (cut || float.IsNaN(from)) continue;
            Assert.True(z - from >= 40, $"A pit of {z - from} m at {from}.");
            from = float.NaN;
        }
    }
}
