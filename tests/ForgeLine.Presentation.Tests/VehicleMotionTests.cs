using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Presentation.Vehicles;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class VehicleMotionTests
{
    private const double Tick = .05;

    public static TheoryData<UnitId> Vehicles => [UnitIds.MainBattleTank, UnitIds.MobileArtillery, UnitIds.ScoutVehicle, UnitIds.CargoTruck, UnitIds.SupplyTruck];

    [Theory, MemberData(nameof(Vehicles))]
    public void BrakingDropsTheBowAndTheHullRocksBackToRest(UnitId unit)
    {
        VehicleTraits traits = Traits(unit);
        VehicleBody body = Drive(traits, null, 60, Tick, _ => 8, _ => 0);
        Assert.InRange(MathF.Abs(body.Pitch), 0, .002f);
        float lowest = 0, highest = 0;
        for (int i = 0; i < 200; i++)
        {
            body = VehicleBody.Advance(body, traits, Step(Math.Max(0, 8 - (i + 1) * .4) * Tick));
            lowest = MathF.Max(lowest, body.Pitch); highest = MathF.Min(highest, body.Pitch);
        }
        Assert.InRange(lowest, .035f, .14f);
        Assert.InRange(highest, -.08f, -.005f);
        Assert.Equal(0, body.Pitch);
        Assert.Equal(default, body.Swing);
        // At rest the same object stays, so that nothing is sent again.
        body = body with { Alert = 0, Hatch = 1 };
        Assert.Same(body, VehicleBody.Advance(body, traits, Step(0)));
    }

    [Theory, MemberData(nameof(Vehicles))]
    public void SpringsStayStableFromHalfToFourfoldSpeed(UnitId unit)
    {
        VehicleTraits traits = Traits(unit);
        foreach (double step in new[] { Tick * .5, Tick, Tick * 2, Tick * 4, 1 })
        {
            VehicleBody? body = null; float most = 0;
            for (int i = 0; i < 4_000; i++)
            {
                // Full acceleration, full braking and the sharpest turns, with a shot at every chance.
                double speed = i % 40 < 20 ? 14 : -6;
                body = VehicleBody.Advance(body, traits, new(default, speed * step, (i % 14 < 7 ? 2.5 : -2.5) * step, step, traits.Lift, i % 9 == 0, i * .7f));
                Assert.True(float.IsFinite(body.Pitch) && float.IsFinite(body.Roll) && float.IsFinite(body.Rise));
                most = MathF.Max(most, MathF.Max(MathF.Abs(body.Pitch), MathF.Abs(body.Roll)));
                Assert.InRange(body.Antenna.Length(), 0, .501f);
            }
            Assert.InRange(most, .02f, .45f);
        }
    }

    [Fact]
    public void TheSameWayLooksTheSameInLongerSteps()
    {
        VehicleTraits traits = Traits(UnitIds.MainBattleTank);
        VehicleBody fine = Drive(traits, null, 81, Tick, i => Math.Min(8, i * .25), _ => 0), coarse = Drive(traits, null, 21, Tick * 4, i => Math.Min(8, i), _ => 0);
        Assert.InRange(MathF.Abs(fine.Pitch - coarse.Pitch), 0, .01f);
    }

    [Theory]
    [InlineData(0f, -1, 0)]
    [InlineData(MathF.PI / 2, 0, 1)]
    [InlineData(-MathF.PI / 2, 0, -1)]
    [InlineData(MathF.PI, 1, 0)]
    public void AShotRocksTheHullAgainstItsDirection(float aim, int pitch, int roll)
    {
        VehicleTraits traits = Traits(UnitIds.MobileArtillery);
        VehicleBody body = Drive(traits, null, 5, Tick, _ => 0, _ => 0);
        body = VehicleBody.Advance(body, traits, Step(0) with { Shot = true, AimYaw = aim });
        Vector2 peak = default;
        for (int i = 0; i < 6; i++)
        {
            Vector2 now = new(body.Pitch, body.Roll);
            if (now.Length() > peak.Length()) peak = now;
            body = VehicleBody.Advance(body, traits, Step(0));
        }
        Assert.InRange(peak.Length(), traits.Recoil * .6f, traits.Recoil * 1.4f);
        Assert.InRange(Vector2.Dot(Vector2.Normalize(peak), new(pitch, roll)), .99f, 1.001f);
        Assert.True(traits.Recoil > Traits(UnitIds.MainBattleTank).Recoil);
    }

    [Fact]
    public void TheHullLeansOutOfATurnAndBackwardsTheOtherWay()
    {
        VehicleTraits traits = Traits(UnitIds.CargoTruck);
        // To the left the left side comes up.
        Assert.InRange(Drive(traits, null, 80, Tick, _ => 9, _ => .8).Roll, .02f, .1f);
        Assert.InRange(Drive(traits, null, 80, Tick, _ => -9, _ => .8).Roll, -.1f, -.02f);
    }

    [Fact]
    public void TheGroundTiltsTheVehicleAndTheGunKeepsItsAim()
    {
        // Rises 1 m on 5 m ahead and 1 m on 10 m to the left.
        var ground = new VehicleGround(new Plane(.1f, .2f), null, null);
        foreach (float yaw in new[] { 0f, .7f, 2.4f, -1.9f })
        {
            GroundBoard board = ground.Below(new(40, 40 * .1f + 60 * .2f, 60), yaw, new(1.7f, 2.7f), .1f);
            Vector3 normal = Vector3.Transform(Vector3.UnitY, VehiclePose.Tilt(board.Pitch, board.Roll, 0, 0) * Matrix4x4.CreateRotationY(yaw));
            Assert.InRange(Vector3.Dot(normal, Vector3.Normalize(new(-.1f, 1, -.2f))), .9995f, 1.0001f);
            for (int i = 0; i < 5; i++) Assert.InRange(MathF.Abs(board.Left[i]), 0, .08f);

            var pose = new VehiclePose(VehicleBody.AtRest(board, 1.5f));
            foreach (float aim in new[] { 0f, 1.1f, 3f, -1.6f })
            {
                Vector3 barrel = Vector3.Transform(Vector3.UnitZ, Matrix4x4.CreateRotationX(-pose.GunCorrection(aim)) * Matrix4x4.CreateRotationY(aim) *
                    VehiclePose.Tilt(board.Pitch, board.Roll, 0, 0));
                Assert.InRange(MathF.Abs(barrel.Y), 0, .012f);
            }
        }
    }

    [Fact]
    public void ABridgeStaysLevelAndCratersLiftTheWheels()
    {
        var marks = new GroundMarkField();
        var ground = new VehicleGround(new Plane(0, 0), marks, null);
        Assert.Equal(default, ground.Below(new(10, 4, 10), 0, new(1.7f, 2.7f), .1f));
        GroundBoard before = ground.Below(new(10, 0, 10), 0, new(1.7f, 2.7f), .1f);
        // The wall of the crater is below the front wheels.
        marks.Add(new(GroundMarkKind.Crater, new(10, 0, 16), Vector3.UnitY, 5, 1));
        GroundBoard climbs = ground.Below(new(10, 0, 10), 0, new(1.7f, 2.7f), .1f);
        Assert.InRange(climbs.Pitch - before.Pitch, -.1f, -.02f);
        marks.Add(new(GroundMarkKind.Scorch, new(60, 0, 60), Vector3.UnitY, 5, 1));
        Assert.Equal(ground.Below(new(60, 0, 60), 0, new(1.7f, 2.7f), .1f), new VehicleGround(new Plane(0, 0), null, null).Below(new(60, 0, 60), 0, new(1.7f, 2.7f), .1f));
    }

    [Fact]
    public void WheelsStayOnTheGroundWhileTheHullSwingsAndTracksRunApartInATurn()
    {
        VehicleTraits traits = Traits(UnitIds.MainBattleTank);
        VehicleBody body = VehicleBody.AtRest(default, traits.Lift) with { Pitch = .06f, Roll = -.04f, Turned = .5 };
        var scale = new Vector3(4, 3, 7.2f);
        var instance = new RenderInstance(new EntityId(1, 1), new(new(0, 1.5f, 0), Quaternion.Identity, scale), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
            UnitFeature: new(UnitIds.MainBattleTank, UnitPresentationDamageState.Intact), MechanicalPose: new MechanicalPose(true, 2, 0, 0, -1, 0, 0) { Vehicle = new(body) });
        MechanicalPartBinding[] parts =
        [
            Part("body", MechanicalMotionKind.Static, default, -1, 1, 0),
            Part("left", MechanicalMotionKind.Wheel, new(.43f, -.3f, .2f), 0, 1.5f, 0),
            Part("right", MechanicalMotionKind.Wheel, new(-.43f, -.3f, .2f), 0, 1.5f, 0),
            Part("run", MechanicalMotionKind.TrackRun, new(.43f, -.5f, 0), 0, 0, .3f)
        ];
        var transforms = new Matrix4x4[4];
        Matrix4x4 world = instance.MechanicalPose.Vehicle.Hull(scale) * instance.Transform.ToMatrix();
        MechanicalTransforms.Compose(parts, instance, world, transforms);
        foreach (int wheel in new[] { 1, 2 })
        {
            Vector3 hub = Vector3.Transform(parts[wheel].Pivot, transforms[wheel]);
            Assert.InRange(Vector3.Distance(hub, new Vector3(0, 1.5f, 0) + parts[wheel].Pivot * scale), 0, 1e-3f);
        }
        // The left side went back while the tank turned to the left.
        float left = Angle(transforms[1]), right = Angle(transforms[2]);
        Assert.InRange(MathF.Abs(MathF.IEEERemainder(right - left - 2 * .5f * 1.72f * 1.5f, MathF.Tau)), 0, .01f);
        double links = (2 - .5 * 1.72) / VehiclePose.LinkMeters;
        Vector3 link = Vector3.Transform(parts[3].Pivot, transforms[3]);
        Assert.InRange(MathF.Abs(link.Z - (float)((links - Math.Floor(links)) * .3)), 0, 1e-3f);
        Assert.InRange(MathF.Abs(Vector3.Transform(new Vector3(0, -.5f, 0), transforms[0]).Y), 0, 1e-3f);
        Assert.True(Vector3.Transform(new Vector3(0, -.5f, .5f), transforms[0]).Y < -.15f);

        static float Angle(Matrix4x4 matrix) { Vector3 spoke = Vector3.TransformNormal(new(0, 1 / 3f, 0), matrix); return MathF.Atan2(spoke.Z, spoke.Y); }
    }

    [Theory]
    [InlineData(1, -1.9f)]
    [InlineData(-1, 1.9f)]
    public void SideDoorsSwingOutwardsAroundTheirUprightEdge(int side, float travel)
    {
        var scale = new Vector3(3.2f, 2.7f, 7.4f);
        Vector3 hinge = new(side * .48f, 0, .06f), edge = hinge - new Vector3(0, 0, .12f);
        MechanicalPartBinding[] parts = [Part("body", MechanicalMotionKind.Static, default, -1, 1, 0), Part("door", MechanicalMotionKind.Gate, hinge, 0, 1, travel)];
        Vector3 closed = Place(0), open = Place(1), pivot = hinge * scale;
        Assert.InRange(Vector3.Distance(closed, edge * scale), 0, 1e-3f);
        Assert.True(side * (open.X - closed.X) > .7f);
        Assert.InRange(open.Y - closed.Y, -1e-3f, 1e-3f);
        Assert.InRange(Vector3.Distance(open, pivot) - Vector3.Distance(closed, pivot), -1e-3f, 1e-3f);

        Vector3 Place(float spade)
        {
            VehicleBody body = VehicleBody.AtRest(default, 0) with { Spade = spade };
            var instance = new RenderInstance(new EntityId(1, 1), new(default, Quaternion.Identity, scale), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
                UnitFeature: new(UnitIds.ArmouredCarrier, UnitPresentationDamageState.Intact), MechanicalPose: new MechanicalPose(true, 0, 0, 0, -1, 0, 0) { Vehicle = new(body) });
            var transforms = new Matrix4x4[2];
            MechanicalTransforms.Compose(parts, instance, instance.Transform.ToMatrix(), transforms);
            return Vector3.Transform(edge, transforms[1]);
        }
    }

    [Fact]
    public void AMissileComesForwardWhileItIsLoadedAndIsGoneAfterTheLaunch()
    {
        VehicleTraits traits = Traits(UnitIds.MissileCarrier);
        VehicleBody full = VehicleBody.Advance(null, traits, Step(0) with { Missiles = 4 }), fired = VehicleBody.Advance(full, traits, Step(0) with { Missiles = 3 });
        // It does not slide back between two ticks.
        Assert.Equal(3, VehiclePose.Interpolate(new(full), new(fired), .1f).Missiles);
        VehicleBody half = VehicleBody.Advance(fired, traits, Step(0) with { Missiles = 3.5f });
        Assert.Equal(3.25f, VehiclePose.Interpolate(new(fired), new(half), .5f).Missiles);

        const float Travel = .2f;
        MechanicalPartBinding[] parts = [Part("body", MechanicalMotionKind.Static, default, -1, 1, 0), Part("third", MechanicalMotionKind.Missile, default, 0, 3, Travel), Part("fourth", MechanicalMotionKind.Missile, default, 0, 4, Travel)];
        Assert.Equal((0f, 1f), Look(4, 2));
        Assert.Equal((0f, 1f), Look(3, 1));
        Assert.InRange(Look(3, 2).Size, 0, .01f);
        Assert.InRange(Look(0, 1).Size, 0, .01f);
        Assert.InRange(Look(3.5f, 2).Place, -.51f * Travel, -.49f * Travel);
        Assert.Equal(1, Look(3.5f, 2).Size);

        (float Place, float Size) Look(float missiles, int part)
        {
            VehicleBody body = VehicleBody.AtRest(default, 0) with { Missiles = missiles };
            var instance = new RenderInstance(new EntityId(1, 1), new(default, Quaternion.Identity, Vector3.One), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
                UnitFeature: new(UnitIds.MissileCarrier, UnitPresentationDamageState.Intact), MechanicalPose: new MechanicalPose(true, 0, 0, 0, -1, 0, 0) { Vehicle = new(body) });
            var transforms = new Matrix4x4[3];
            MechanicalTransforms.Compose(parts, instance, instance.Transform.ToMatrix(), transforms);
            return (transforms[part].M43, transforms[part].M11);
        }
    }

    private static MechanicalPartBinding Part(string name, MechanicalMotionKind kind, Vector3 pivot, int parent, float rate, float travel) =>
        new(new(name, 0, 3, parent, kind, name, rate, travel), pivot);

    [Fact]
    public void SpadeGoesDownBeforeTheShotAndTheHatchOpensWhenItIsQuiet()
    {
        VehicleTraits traits = Traits(UnitIds.MobileArtillery);
        VehicleBody body = VehicleBody.Advance(null, traits, Step(0) with { Alert = true });
        Assert.Equal((0f, 0f), (body.Spade, body.Hatch));
        for (int i = 0; i < 30; i++) body = VehicleBody.Advance(body, traits, Step(0) with { Deployed = true, Alert = true });
        Assert.Equal((1f, 0f), (body.Spade, body.Hatch));
        body = VehicleBody.Advance(body, traits, Step(.2) with { Deployed = true });
        Assert.InRange(body.Spade, 0, .99f);
        body = Drive(traits, body, 400, Tick, _ => 0, _ => 0);
        Assert.Equal((0f, 1f), (body.Spade, body.Hatch));
    }

    private static VehicleTraits Traits(UnitId unit) { Assert.True(VehicleTraits.TryGet(unit, out VehicleTraits traits)); return traits; }
    private static VehicleStep Step(double travel) => new(default, travel, 0, Tick, 1.4f, false, 0);

    private static VehicleBody Drive(VehicleTraits traits, VehicleBody? body, int count, double step, Func<int, double> speed, Func<int, double> turn)
    {
        for (int i = 0; i < count; i++) body = VehicleBody.Advance(body, traits, new(default, speed(i) * step, turn(i) * step, step, traits.Lift, false, 0));
        return body!;
    }

    [Fact]
    public void InAMatchVehiclesBrakeOnTheirSpringsAndAReplayShowsTheSame()
    {
        VehicleBody[] first = Play(), second = Play();
        Assert.Equal(first, second);
        // It drives level, dives when it stops and comes to rest.
        Assert.InRange(first[..40].Max(static body => body.Pitch - body.Ground.Pitch) + .2f, .2f, .24f);
        Assert.InRange(first[40..].Max(static body => body.Pitch - body.Ground.Pitch), .03f, .2f);
        Assert.Same(first[^2], first[^1]);

        static VehicleBody[] Play()
        {
            using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
            EntityRegistry entities = match.Simulation.Entities;
            WorldTransform near = entities.GetComponent<WorldTransform>(match.GetBase(new PlayerId(1)).StartingUnits[0]);
            UnitDefinition definition = match.Services.UnitDefinitions[UnitIds.MainBattleTank];
            EntityId tank = match.UnitFactory.Create(definition, near.Position, new PlayerId(1));
            PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new PresentationInteractionState());
            var bodies = new VehicleBody[340];
            float way = 0;
            for (int tick = 0; tick < bodies.Length; tick++)
            {
                // 7 m/s, then it brakes with 8 m/s².
                way += Math.Clamp((57 - tick) * .02f, 0, .35f);
                Vector3 place = near.Position + Vector3.UnitZ * way;
                Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out float height));
                entities.SetComponent(tank, new WorldTransform(place with { Y = height + definition.Movement.HeightOffset }, Quaternion.Identity, definition.VisualScale));
                match.Simulation.AdvanceOneTick();
                Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
                bodies[tick] = snapshot.Instances.ToArray().Single(instance => instance.Entity == tank).MechanicalPose.Vehicle.Now!;
            }
            return bodies;
        }
    }

    [Fact]
    public void TheReferenceSceneShowsAllSituationsAndIsAlwaysTheSame()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.VehicleMotion, terrain);
        Assert.Equal(scene.Fingerprint, VisualReferenceScene.Create(VisualReferenceSceneKind.VehicleMotion, terrain).Fingerprint);
        VehicleBody[] bodies = [.. Enumerable.Range(0, 8).Select(i => scene.Snapshot.GetInstance(i).MechanicalPose.Vehicle.Now!)];
        // Relative to the ground: the tank dives, the truck leans out of its turn, the gun rocks back.
        Assert.InRange(bodies[0].Pitch - bodies[0].Ground.Pitch, .03f, .2f);
        Assert.InRange(MathF.Abs(bodies[1].Roll - bodies[1].Ground.Roll), .03f, .2f);
        Assert.InRange(bodies[2].Pitch - bodies[2].Ground.Pitch, -.2f, -.02f);
        Assert.Equal(1, bodies[2].Spade);
        Assert.InRange(MathF.Abs(bodies[4].Roll - bodies[4].Ground.Roll), .015f, .2f);
        Assert.All(new[] { bodies[3], bodies[5] }, body => Assert.InRange(MathF.Abs(body.Ground.Pitch) + MathF.Abs(body.Ground.Roll), .03f, .6f));
        Assert.Equal(1, bodies[6].Hatch);
        Assert.NotEqual(0, bodies[7].Turned);
    }

    private sealed class Plane(float x, float z) : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => new(new(-1e4f), new(1e4f));
        public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = worldX * x + worldZ * z; return true; }
        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.Normalize(new(-x, 1, -z)); return true; }
    }
}
