using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Presentation.Vehicles;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class AircraftMotionTests
{
    private const double Tick = .05;
    private static readonly string[] Levels = ["", "_lod1", "_lod2"];
    private static readonly AircraftTraits Lift = Traits(UnitPresentationCatalog.TransportHelicopter);

    [Fact]
    public void ItLeansWhereItSpeedsUpAndAgainstItsWayWhenItBrakes()
    {
        AircraftBody rest = Fly(null, 80, static _ => Vector3.Zero), body = rest;
        Assert.InRange(MathF.Abs(rest.Pitch), 0, .03f);
        // 8 m/s² ahead up to 32 m/s: the nose goes down and stays a little lower against the drag.
        body = Fly(body, 60, static t => new(0, 0, (float)(t * 8)));
        float speeding = body.Pitch;
        body = Fly(body, 200, static _ => new(0, 0, 24));
        float cruising = body.Pitch;
        body = Fly(body, 50, static t => new(0, 0, (float)(24 - t * 8)));
        Assert.InRange(speeding, .15f, Lift.Most * 1.2f);
        Assert.InRange(cruising, .04f, speeding - .05f);
        Assert.InRange(body.Pitch, -Lift.Most * 1.2f, -.1f);
        Assert.InRange(MathF.Abs(body.Roll), 0, .03f);
    }

    [Theory, InlineData(1), InlineData(-1)]
    public void ItLeansIntoATurn(int side)
    {
        // 20 m/s with a turn of 0.4 rad/s, that is 8 m/s² to the inner side.
        AircraftBody? body = null;
        for (int i = 0; i < 160; i++)
        {
            float yaw = (float)(side * .4 * i * Tick);
            body = AircraftBody.Advance(body, Lift, Step(i, new(20 * MathF.Sin(yaw), 0, 20 * MathF.Cos(yaw))) with { Yaw = yaw });
        }
        // Left is where the yaw grows. The left side goes down in a turn to the left.
        Assert.InRange(-side * body!.Roll, .1f, Lift.Most * 1.2f);
    }

    [Fact]
    public void TheSameWayLooksTheSameInLongerSteps()
    {
        AircraftBody a = Fly(null, 120, static t => new(0, 0, MathF.Min(20, (float)(t * 8)))), b = Fly(null, 60, static t => new(0, 0, MathF.Min(20, (float)(t * 8))), 2 * Tick);
        Assert.InRange(MathF.Abs(a.Pitch - b.Pitch), 0, .03f);
        Assert.Equal(a.Turned, b.Turned, .1);
    }

    [Fact]
    public void ItNeverHoversQuiteStillAndABadlyDamagedOneSwaysMore()
    {
        (float calm, float drift) = Sway(AircraftCondition.Sound);
        (float shaky, float far) = Sway(AircraftCondition.Shaky);
        Assert.InRange(calm, .006f, .05f);
        Assert.InRange(drift, .1f, .6f);
        Assert.True(shaky > calm * 2 && far > drift * 1.5f, $"{calm} {shaky} {drift} {far}");

        static (float Angle, float Metres) Sway(AircraftCondition condition)
        {
            AircraftBody? body = null;
            float angle = 0, metres = 0;
            for (int i = 0; i < 400; i++)
            {
                body = AircraftBody.Advance(body, Lift, Step(i, default) with { Condition = condition });
                (angle, metres) = (MathF.Max(angle, MathF.Abs(body.Pitch) + MathF.Abs(body.Roll)), MathF.Max(metres, body.Drift.Length()));
            }
            return (angle, metres);
        }
    }

    [Fact]
    public void TheRotorStartsBeforeItFliesAndRunsDownWhenTheEngineIsOff()
    {
        AircraftBody parked = AircraftBody.Advance(null, Lift, Step(0, default) with { IsAirborne = false });
        Assert.Equal(0, parked.Rotor);
        // Nothing has to be sent again while it stands.
        Assert.Same(parked, AircraftBody.Advance(parked, Lift, Step(1, default) with { IsAirborne = false }));
        AircraftBody idle = parked;
        for (int i = 0; i < 100; i++) idle = AircraftBody.Advance(idle, Lift, Step(i, default) with { IsAirborne = false, EngineRuns = true });
        Assert.Equal(AircraftBody.IdleRotor, idle.Rotor, 3);
        AircraftBody flying = Fly(idle, 40, static _ => Vector3.Zero);
        Assert.Equal(1, flying.Rotor);
        AircraftBody down = flying;
        for (int i = 0; i < 240; i++) down = AircraftBody.Advance(down, Lift, Step(i, default) with { IsAirborne = false });
        Assert.Equal((0f, 0f, 0f), (down.Rotor, down.Pitch, down.Roll));
        Assert.Equal(default, down.Drift);
    }

    [Fact]
    public void ShotDownItSpinsWithItsNoseLow()
    {
        AircraftBody body = Fly(null, 80, static _ => new(0, 0, 20));
        AircraftBody falling = body;
        for (int i = 0; i < 40; i++) falling = AircraftBody.Advance(falling, Lift, Step(i, new(0, -i * .5f, 18)) with { Condition = AircraftCondition.Falling });
        Assert.True(falling.Pitch > body.Pitch + .2f);
        Assert.InRange(MathF.Abs(falling.Yaw), 4, 7);
        AircraftBody wreck = AircraftBody.Advance(falling, Lift, Step(0, default) with { Condition = AircraftCondition.Wreck, IsAirborne = false, Ground = new GroundBoard(.1f, -.05f, 0, default, default) });
        Assert.Equal((.1f, -.05f), (wreck.Pitch, wreck.Roll));
        // It keeps the direction in which it came down.
        Assert.Equal(falling.Yaw, wreck.Yaw);
    }

    [Fact]
    public void BladesMeltAwayWhenTheRotorGetsFast()
    {
        float before = 1;
        for (float rotor = 0; rotor <= 1; rotor += .01f)
        {
            var pose = new MechanicalPose(true, 0, 0, 0, -1, 0, 0) { Aircraft = new(new AircraftBody(0, 0, default, default, rotor, 0)) };
            float blades = MechanicalTransforms.Coverage(MechanicalMotionKind.Rotor, pose);
            Assert.True(blades <= before && before - blades < .05f);
            before = blades;
        }
        Assert.Equal(0, before, 3);
        Assert.Equal(1, MechanicalTransforms.Coverage(MechanicalMotionKind.Rotor, default));
        // While the detail level changes, both levels together show as much of the blades as one alone.
        for (float share = .25f; share < 1; share += .25f)
        {
            float coming = LevelFade.Covering(LevelFade.Coming(share), .3f) - 2, going = 1 + LevelFade.Covering(LevelFade.Going(share), .3f);
            Assert.Equal(.3f, coming + going, 4);
        }
    }

    [Fact]
    public void EachFastRotorHasOneDiscAroundItsAxis()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = HelicopterReferenceScene.Create(VisualReferenceSceneKind.HelicopterMotion, terrain);
        var world = new RenderWorld();
        world.Replace(scene.Snapshot);
        var discs = new RotorDiscs(ParticleQuality.Low, null);
        var camera = new RtsCamera(new() { InitialTarget = scene.Target, InitialDistance = 140 });
        discs.Prepare(world, camera, 1920, 1080, 1);
        int fast = world.CurrentSnapshot!.Instances.ToArray().Count(static item => item.MechanicalPose.Aircraft.IsSpecified && AircraftPose.Blur(item.MechanicalPose.Aircraft.Rotor) > .02f);
        Assert.True(fast > 2);
        Assert.Equal(fast * 2, discs.Particles.Length);
        var ground = new ParticleGround(terrain, TerrainPresentationProfile.CreateCentralDivide(), SceneLightingSettings.Default);
        var dust = new DownwashDust(ParticleQuality.Medium, ground);
        dust.Prepare(new Downwash(terrain).Update(scene.Snapshot, scene.Target, 0), .1);
        Assert.True(dust.Particles.Length > 40);
        Assert.Contains(dust.Particles.ToArray(), static puff => puff.Color.W > .15f);
        Assert.Empty(new RotorDiscs(ParticleQuality.Disabled, null).Particles.ToArray());
    }

    [Fact]
    public void TheDiscsLieWhereTheModelHasItsRotors()
    {
        using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository(), "assets/source/units/directorate/helicopters/transport_helicopter.asset.json")));
        RotorDisc[] discs = Lift.Discs!;
        string[] rotors = ["motion_main_rotor", "motion_tail_rotor"];
        for (int i = 0; i < rotors.Length; i++)
        {
            System.Text.Json.JsonElement socket = file.RootElement.GetProperty("sockets").EnumerateArray().Single(item => item.GetProperty("name").GetString() == rotors[i]);
            Vector3 hub = new Vector3(socket.GetProperty("x").GetSingle(), socket.GetProperty("y").GetSingle(), socket.GetProperty("z").GetSingle()) * HelicopterReferenceScene.Course.Size;
            Assert.InRange(Vector3.Distance(hub, discs[i].Hub), 0, .02f);
        }
    }

    [Fact]
    public void AllDetailLevelsHaveTheSameRotorAtTheSamePlace()
    {
        string folder = Path.Combine(Repository(), "assets/source/units/directorate/helicopters");
        var levels = Levels.Select(level =>
        {
            using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, $"transport_helicopter{level}.asset.json")));
            return string.Join(' ', file.RootElement.GetProperty("mechanicalParts").EnumerateArray().Select(part => $"{part.GetProperty("name")} {part.GetProperty("motion")} " + (part.TryGetProperty("socket", out var socket)
                ? $"{part.GetProperty("rate")} {part.GetProperty("travel")} " + file.RootElement.GetProperty("sockets").EnumerateArray().Single(item => item.GetProperty("name").GetString() == socket.GetString()) : "")));
        }).ToArray();
        Assert.Contains("rotor", levels[0], StringComparison.Ordinal);
        Assert.Equal(levels[0], levels[1]);
        Assert.Equal(levels[0], levels[2]);
    }

    [Fact]
    public void AirFromTheRotorGetsWeakerWithHeightAndLowQualityHasNoDust()
    {
        Assert.Equal(1, Downwash.StrengthAt(0, 7, 1));
        Assert.InRange(Downwash.StrengthAt(20, 7, 1), .3f, .6f);
        Assert.Equal(0, Downwash.StrengthAt(60, 7, 1));
        Assert.Equal(0, Downwash.StrengthAt(0, 7, 0));
        Assert.Equal(0, DownwashDust.CapacityOf(ParticleQuality.Low));
        Assert.InRange(DownwashDust.CapacityOf(ParticleQuality.Medium), 60, 160);
    }

    [Fact]
    public void ADroneInAMatchLeansAndLeavesNoTracks()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        WorldTransform near = entities.GetComponent<WorldTransform>(match.GetBase(new PlayerId(1)).StartingUnits[0]);
        EntityId drone = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.ReconDrone], near.Position + Vector3.UnitY * 40, new PlayerId(1));
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new PresentationInteractionState());
        entities.SetComponent(drone, entities.GetComponent<AirMovementState>(drone));
        float most = 0;
        for (int tick = 0; tick < 60; tick++)
        {
            entities.SetComponent(drone, entities.GetComponent<WorldTransform>(drone) with { Position = near.Position + new Vector3(0, 40, .02f * tick * tick) });
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            RenderInstance[] instances = snapshot.Instances.ToArray();
            RenderInstance shown = instances.Single(instance => instance.Entity == drone);
            Assert.True(shown.UnitFeature.IsAirborne);
            Assert.False(GroundCoverTraces.IsVehicle(snapshot.GetCore(Array.FindIndex(instances, instance => instance.Entity == drone))));
            most = MathF.Max(most, shown.MechanicalPose.Aircraft.Now!.Pitch);
            Assert.DoesNotContain(instances, instance => instance.VfxFeature.Kind == VfxEffectKind.PersistentDust && Vector3.Distance(instance.Transform.Position, shown.Transform.Position with { Y = instance.Transform.Position.Y }) < 4);
        }
        Assert.InRange(most, .05f, .5f);
    }

    [Fact]
    public void TheReferenceScenesShowAllSituationsAndAreAlwaysTheSame()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.HelicopterMotion, terrain);
        Assert.Equal(scene.Fingerprint, VisualReferenceScene.Create(VisualReferenceSceneKind.HelicopterMotion, terrain).Fingerprint);
        AircraftBody[] bodies = [.. Enumerable.Range(0, 8).Select(i => scene.Snapshot.GetInstance(i).MechanicalPose.Aircraft.Now!)];
        Assert.InRange(bodies[0].Pitch, .1f, .45f);
        Assert.InRange(bodies[1].Roll, -.45f, -.1f);
        Assert.InRange(bodies[2].Pitch, -.45f, -.05f);
        Assert.True(bodies[3].Pitch > .2f && MathF.Abs(bodies[3].Yaw) > 2);
        Assert.Equal(0, bodies[4].Rotor);
        Assert.Equal(AircraftBody.IdleRotor, bodies[5].Rotor, 3);
        Assert.Equal(1, bodies[6].Rotor);
        Assert.Equal(12, VisualReferenceScene.Create(VisualReferenceSceneKind.HelicopterFlight, terrain).Snapshot.InstanceCount);
    }

    private static string Repository()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder is not null && !File.Exists(Path.Combine(folder, "ForgeLine.sln")) && !File.Exists(Path.Combine(folder, "ForgeLine.slnx"))) folder = Path.GetDirectoryName(folder);
        return folder ?? throw new DirectoryNotFoundException();
    }

    private static AircraftBody Fly(AircraftBody? body, int ticks, Func<double, Vector3> velocity, double step = Tick)
    {
        for (int i = 1; i <= ticks; i++) body = AircraftBody.Advance(body, Lift, Step(i, velocity(i * step)) with { Step = step, Seconds = i * step });
        return body!;
    }

    private static AircraftStep Step(int tick, Vector3 velocity) => new(default, velocity, 0, tick * Tick, Tick, 7, AircraftCondition.Sound, true, false);

    private static AircraftTraits Traits(UnitId unit) => AircraftTraits.TryGet(unit, out AircraftTraits traits) ? traits : throw new InvalidOperationException("The unit has no rotor.");
}
