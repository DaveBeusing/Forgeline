using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Presentation.Squads;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>How soldiers fight, stagger and fall, and what this may tell the player.</summary>
public sealed class CombatReactionTests
{
    private const double Tick = .05;
    private static readonly InfantryActionInput Live = new(true, false, false, false, false, 0, false, InfantryPosture.Standing);
    private static readonly SquadSurroundings Open = new(null, [], []);

    private static CombatEvent Hit(WeaponId weapon, Vector3 place) =>
        new(new SimulationTick(5), CombatEventType.DamageApplied, new EntityId(1, 1), new EntityId(2, 1), EntityId.Invalid, weapon, place, 10);

    private static CombatPresentationFacts Seen(Vector3 shooter, bool source, bool place = true) => new(true, place, source, true, source, true,
        new(shooter, Quaternion.Identity, Vector3.One), null, shooter, Quaternion.Identity, TargetClass.Infantry, default);

    [Fact]
    public void EveryKindOfHitPushesInItsOwnWay()
    {
        Vector3 place = new(10, 0, 10), shooter = new(10, 0, -90);
        Assert.Equal(new SquadHit(HitForce.Bullet, new(0, 1)), SquadHit.Of(Hit(DirectorateContent.WeaponIds.Rifle, place), Seen(shooter, true)));
        Assert.Equal(new SquadHit(HitForce.Blast, new(10, 10)), SquadHit.Of(Hit(DirectorateContent.WeaponIds.MainBattleCannon, place), Seen(shooter, true)));
        Assert.Equal(new SquadHit(HitForce.Blast, new(10, 10)), SquadHit.Of(Hit(DirectorateContent.WeaponIds.MobileArtillery, place), Seen(shooter, false)));
        // The strongest hit of a tick counts, in whatever order they come.
        var bullet = new SquadHit(HitForce.Bullet, new(0, 1)); var blast = new SquadHit(HitForce.Blast, new(3, 3));
        Assert.Equal(blast, bullet.Or(blast)); Assert.Equal(blast, blast.Or(bullet)); Assert.Equal(bullet, default(SquadHit).Or(bullet));
        Assert.Equal(Vector2.Zero, new SquadHit(HitForce.Unknown, new(1, 0)).PushAt(new(4, 4), Vector2.Zero));
    }

    [Fact]
    public void AHiddenShooterLeavesNoTraceOfHisDirection()
    {
        SquadSoldiers squad = Standing();
        foreach (WeaponId weapon in (WeaponId[])[DirectorateContent.WeaponIds.Rifle, DirectorateContent.WeaponIds.ScoutAutocannon, DirectorateContent.WeaponIds.MainBattleCannon])
        {
            (Soldier[] Fallen, InfantryAction[] Staggered)? first = null;
            for (int i = 0; i < 8; i++)
            {
                (float sine, float cosine) = MathF.SinCos(i * MathF.PI / 4);
                // A shell bursts on the side from which it comes.
                SquadHit hit = SquadHit.Of(Hit(weapon, new(sine, 0, cosine)), Seen(new(100 * sine, 0, 100 * cosine), false));
                Soldier[] fallen = SquadMovement.Fall(squad, hit, Vector3.Zero, Quaternion.Identity, Open).All.ToArray();
                InfantryAction[] staggered = [.. squad.All.ToArray().Select(soldier => hit.Stagger(soldier.Place, Vector2.Zero, soldier.Turn))];
                first ??= (fallen, staggered);
                Assert.Equal(first.Value.Fallen, fallen); Assert.Equal(first.Value.Staggered, staggered);
            }
        }
        // Not even the place of an explosion that nobody saw.
        Assert.Equal(new SquadHit(HitForce.Unknown), SquadHit.Of(Hit(DirectorateContent.WeaponIds.MobileArtillery, Vector3.One), Seen(default, true, place: false)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SoldiersFallAwayFromWhatHitThem(bool explosion)
    {
        SquadSoldiers squad = Standing(.7f);
        var actions = new HashSet<InfantryAction>();
        for (int i = 0; i < 12; i++)
        {
            (float sine, float cosine) = MathF.SinCos(i * MathF.PI / 6 + .1f);
            var hit = explosion ? new SquadHit(HitForce.Blast, new Vector2(sine, cosine) * 4) : new(HitForce.Bullet, new(sine, cosine));
            SquadSoldiers fallen = SquadMovement.Lying(SquadMovement.Fall(squad, hit, Vector3.Zero, Quaternion.Identity, Open), 1, 0);
            Vector3[][] bodies = Bodies(fallen);
            for (int soldier = 0; soldier < SquadSoldiers.Count; soldier++)
            {
                Vector2 place = squad[soldier].Place, push = hit.PushAt(place, Vector2.Zero);
                // The middle of the body, seen from where the feet were.
                Vector3 middle = bodies[soldier].Aggregate((a, b) => a + b) / bodies[soldier].Length;
                float away = Vector2.Dot(new Vector2(middle.X, middle.Z) - place, push);
                Assert.True(away > (explosion ? .9f : .1f), $"{fallen[soldier].Pose.Action} {i} {soldier}: {away} m");
                actions.Add(fallen[soldier].Pose.Action);
            }
        }
        InfantryAction[] expected = explosion ? [InfantryAction.BlownAhead, InfantryAction.BlownBack] : [InfantryAction.FallAhead, InfantryAction.FallBack, InfantryAction.FallLeft, InfantryAction.FallRight];
        Assert.Equal(expected, actions.Order());
    }

    [Fact]
    public void AWallStopsTheFlight()
    {
        SquadSoldiers squad = Standing();
        var wall = new SquadSurroundings(null, [GroundBox.Of(new AxisAlignedBounds(new(-9, 0, 4), new(9, 3, 5)))], []);
        SquadSoldiers fallen = SquadMovement.Fall(squad, new(HitForce.Blast, new(0, -3)), Vector3.Zero, Quaternion.Identity, wall);
        Assert.Equal(InfantryAction.FallAhead, fallen[0].Pose.Action);
        Assert.Contains(fallen.All.ToArray(), static soldier => soldier.Pose.Action is InfantryAction.BlownAhead);
    }

    [Fact]
    public void NoBodyFloatsOrSinksOnASlopeOf30Degrees()
    {
        SquadSoldiers squad = Standing(.9f);
        for (int i = 0; i < 12; i++)
        {
            (float sine, float cosine) = MathF.SinCos(i * MathF.PI / 6);
            var hill = new Hill(new Vector2(sine, cosine) * MathF.Tan(MathF.PI / 6));
            var ground = new SquadSurroundings(hill, [], []);
            Soldier[] placed = [.. squad.All.ToArray().Select(soldier => soldier with { Rise = ground.RiseAt(soldier.Place, Vector3.Zero) })];
            foreach (HitForce force in (HitForce[])[HitForce.Unknown, HitForce.Bullet, HitForce.Around])
            {
                SquadSoldiers fallen = SquadMovement.Lying(SquadMovement.Fall(new(placed), new(force, new(0, 1)), Vector3.Zero, Quaternion.Identity, ground), 1, 0);
                Vector3[][] bodies = Bodies(fallen);
                for (int soldier = 0; soldier < SquadSoldiers.Count; soldier++)
                {
                    float[] above = [.. bodies[soldier].Select(point => (point.Y - hill.HeightAt(point.X, point.Z)) * MathF.Cos(MathF.PI / 6)).Order()];
                    // Something touches the ground and nothing worth seeing is below it. Only the loose weapon lies a little lower.
                    Assert.True(above[0] is > -.1f and < .04f && above[above.Length / 50] > -.055f, $"{fallen[soldier].Pose.Action} on slope {i}: {above[0]} to {above[^1]} m");
                    Assert.True(above[^1] < .75f, $"{fallen[soldier].Pose.Action} on slope {i} stands {above[^1]} m high");
                }
            }
        }
    }

    [Fact]
    public void EveryWeaponHasItsOwnPoseInAFirefight()
    {
        var squad = new Fight(); squad.Pass(20); squad.Aims = true; squad.Pass(40);
        Assert.Equal([InfantryAction.Aim, InfantryAction.ProneFire, InfantryAction.CrouchFire, InfantryAction.Aim], squad.Actions);
        // The launcher is for vehicles and buildings.
        squad.Armor = true; squad.Pass(20);
        Assert.Equal(InfantryAction.LauncherAim, squad.Actions[3]);
        squad.Reloads = true; squad.Pass(10);
        Assert.Equal([InfantryAction.Reload, InfantryAction.ProneReload, InfantryAction.CrouchReload, InfantryAction.LauncherAim], squad.Actions);
        squad.Reloads = false;
        // A short pause without a target does not make everybody get up.
        squad.Aims = false; squad.Pass(40);
        Assert.Equal(InfantryAction.ProneFire, squad.Actions[1]);
        squad.Pass(80);
        Assert.Equal([InfantryAction.Idle, InfantryAction.Idle, InfantryAction.Idle, InfantryAction.Idle], squad.Actions);
        // Engineers have neither of the two weapons.
        var engineers = new Fight { Support = false, Aims = true, Armor = true }; engineers.Pass(60);
        Assert.Equal([InfantryAction.Aim, InfantryAction.Aim, InfantryAction.CrouchFire, InfantryAction.Aim], engineers.Actions);
        // Nobody lies down behind a wall.
        var wall = new Fight(new(null, [GroundBox.Of(new AxisAlignedBounds(new(-6, 0, 1), new(6, 2, 2)))], [])) { Aims = true }; wall.Pass(80);
        Assert.Equal(InfantryAction.CrouchFire, wall.Actions[1]);
    }

    [Fact]
    public void WhoeverLiesGetsUpBeforeHeWalks()
    {
        var squad = new Fight { Aims = true }; squad.Pass(60);
        squad.Aims = false;
        Assert.Equal(InfantryAction.ProneFire, squad.Actions[1]);
        for (int tick = 0; tick < 40; tick++)
        {
            Vector2 before = squad.PlaceOf(1);
            squad.March(new(0, 1.4f));
            InfantryAnimationPose pose = squad.Soldiers[1].Pose;
            bool down = InfantryGaits.Height(pose.Action) == 2 || pose.FromShare > .5 && InfantryGaits.Height(pose.From) == 2;
            if (down) Assert.True(Vector2.Distance(before, squad.PlaceOf(1)) < .01f, $"Tick {tick}: moves {Vector2.Distance(before, squad.PlaceOf(1))} m while lying");
        }
        Assert.Equal(InfantryAction.Walk, squad.Actions[1]);
    }

    [Fact]
    public void TheLeaderWavesHisSquadOn()
    {
        var squad = new Fight(); squad.Pass(20);
        squad.March(new(0, 2)); squad.March(new(0, 2)); squad.March(new(0, 2));
        Assert.Equal(InfantryAction.Signal, squad.Soldiers[0].Pose.Upper);
        Assert.All(squad.Soldiers.All[1..].ToArray(), static soldier => Assert.NotEqual(InfantryAction.Signal, soldier.Pose.Upper));
        for (int tick = 0; tick < 50; tick++) squad.March(new(0, 2));
        Assert.Equal(0, squad.Soldiers[0].Pose.UpperShare);
        // Under fire he has something else to do.
        var fight = new Fight { Aims = true }; fight.Pass(20); fight.March(new(0, 2)); fight.March(new(0, 2));
        Assert.NotEqual(InfantryAction.Signal, fight.Soldiers[0].Pose.Upper);
    }

    [Fact]
    public void ABulletHitsOneOrTwoAndAnExplosionShakesAll()
    {
        int Staggering(SquadHit hit, int wait)
        {
            var squad = new Fight(); squad.Pass(20 + wait);
            squad.Hit = hit; squad.Pass(1);
            return squad.Actions.Count(InfantryGaits.IsHit);
        }
        for (int wait = 0; wait < 20; wait++) Assert.InRange(Staggering(new(HitForce.Bullet, new(0, -1)), wait), 1, 2);
        Assert.Equal(4, Staggering(new(HitForce.Blast, new(0, 5)), 0));
        // Three directions, seen from the soldier.
        var pushed = new SquadHit(HitForce.Bullet, new(1, 0));
        Assert.Equal([InfantryAction.HitLeft, InfantryAction.HitAhead, InfantryAction.HitRight, InfantryAction.Hit],
            ((float[])[0, MathF.PI / 2, MathF.PI, -MathF.PI / 2]).Select(look => pushed.Stagger(default, default, look)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSoldiersOfADestroyedSquadStayAsBodiesUntilTheirTimeIsUp(bool stay)
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        EntityId squad = match.GetBase(new PlayerId(1)).StartingUnits.First(entities.HasComponent<SuppressionProfile>);
        var snapshots = new PresentationSnapshotBuffer();
        var extractor = new PresentationExtractor(snapshots, new PresentationExtractionContext(match, new PlayerId(1), new PresentationInteractionState(),
            new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity))) { FallenSoldiersStay = stay };
        match.Simulation.AttachTickObserver(extractor);
        PresentationSnapshot Next()
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(snapshots.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }
        _ = Next(); _ = Next();
        // Enemies next to a squad that has only one hit left.
        WorldTransform place = entities.GetComponent<WorldTransform>(squad);
        entities.SetComponent(squad, new HealthState(1, entities.GetComponent<HealthState>(squad).Maximum));
        EntityId enemy = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.RifleSquad], place.Position + new Vector3(0, 0, 30), new PlayerId(2));
        entities.SetComponent(enemy, new FirePolicyState(FirePolicy.FireAtWill));
        for (int tick = 0; tick < 600 && entities.IsAlive(squad); tick++) _ = Next();
        Assert.False(entities.IsAlive(squad));
        Assert.True(snapshots.TryReadLatest(out PresentationSnapshot now));
        EntityId wreck = Assert.Single(now.Instances.ToArray(), one => one.UnitFeature.IsWreck && one.MechanicalPose.Infantry.IsSpecified).Entity;
        InfantryAnimationPose Pose() => Next().Instances.ToArray().Single(one => one.Entity == wreck).MechanicalPose.Infantry;
        for (int tick = 0; tick < 30; tick++) Assert.Equal(InfantryAction.Death, Pose().Action);
        InfantryAnimationPose lying = Pose();
        Assert.Equal(1, lying.Phase);
        // A moment ago all four were standing. The shooter was in sight, so they fall in a direction.
        foreach (Soldier soldier in lying.Soldiers!.All)
        {
            Assert.True(soldier.IsPresent);
            Assert.InRange(soldier.Pose.Action, InfantryAction.FallAhead, InfantryAction.FallRight);
            Assert.Equal(1, soldier.Pose.Phase);
        }
        for (int tick = 0; tick < 60; tick++) lying = Pose();
        Assert.Equal(stay, lying.IsSpecified);
        if (!stay) return;
        for (int tick = 0; tick < (int)(FallenSoldiers.Seconds * 20); tick++) lying = Pose();
        // Only what they carried is left.
        Assert.False(lying.IsSpecified);
    }

    [Fact]
    public void NeverMoreThanTwoHundredLieOnTheMapAndTheOldestGoFirst()
    {
        var fallen = new FallenSoldiers();
        for (uint i = 1; i <= 80; i++)
        {
            fallen.AddWreck(new EntityId(i, 1), Standing(), i * .1);
            Assert.InRange(fallen.Count, 0, FallenSoldiers.Maximum);
        }
        Assert.Null(fallen.SunkOf(new EntityId(1, 1), 8));
        Assert.Equal(0, fallen.SunkOf(new EntityId(80, 1), 8));
        fallen.Stay = false;
        fallen.AddWreck(new EntityId(100, 1), Standing(), 9);
        Assert.True(fallen.SunkOf(new EntityId(100, 1), 9 + FallenSoldiers.FallSeconds + 1) > 0);
        Assert.Null(fallen.SunkOf(new EntityId(100, 1), 9 + FallenSoldiers.FallSeconds + FallenSoldiers.SinkSeconds));
    }

    private static SquadSoldiers Standing(float turn = 0) => new([.. ((Vector2[])[new(0, 1.5f), new(1.9f, -.1f), new(-1.9f, -.4f), new(.3f, -2)])
        .Select((place, i) => new Soldier(true, place, turn * i, 0, new(true, InfantryAction.Idle, 0, true), default))]);

    /// <summary>The vertices of every soldier in metres. The squad stands at the origin and looks along Z.</summary>
    private static Vector3[][] Bodies(SquadSoldiers soldiers)
    {
        RuntimeSkinBinding skin = SoldierPosesTests.Levels.Value[1];
        var joints = new Vector4[skin.Parents.Length * 3];
        var pose = new InfantryAnimationPose(true, InfantryAction.Death, 1, false) { Soldiers = soldiers };
        SoldierPoses.Pose(new(1, skin, pose, new EntityId(1, 1), 0, 1, 100, true, false), joints);
        uint[] influences = skin.PackInfluences();
        var bodies = new List<Vector3>[] { [], [], [], [] };
        for (int vertex = 0; vertex < skin.Data.Mesh.Vertices.Count; vertex++)
        {
            RuntimeMeshVertex bind = skin.Data.Mesh.Vertices[vertex];
            (Vector3 position, _) = SoldierPosesTests.Move(joints, influences.AsSpan(vertex * 2, 2), new(bind.X, bind.Y, bind.Z), Vector3.UnitY);
            bodies[skin.Figures[skin.Data.Influences[vertex].A]].Add(position * 1.8f + new Vector3(0, .9f, 0));
        }
        return [.. bodies.Select(static body => body.ToArray())];
    }

    private sealed class Hill(Vector2 slope) : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => new(new(-100, -100, -100), new(100, 100, 100));
        internal float HeightAt(float x, float z) => x * slope.X + z * slope.Y;
        public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = HeightAt(worldX, worldZ); return true; }
        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.Normalize(new(-slope.X, 1, -slope.Y)); return true; }
    }

    /// <summary>One squad in a firefight that is moved by hand.</summary>
    private sealed class Fight(SquadSurroundings? ground = null)
    {
        private int _tick;
        private SquadSoldiers? _soldiers;
        private Vector2 _position;
        internal bool Aims { get; set; }
        internal bool Armor { get; set; }
        internal bool Reloads { get; set; }
        internal bool Support { get; init; } = true;
        internal SquadHit Hit { get; set; }
        internal SquadSoldiers Soldiers => _soldiers!;
        internal InfantryAction[] Actions => [.. Soldiers.All.ToArray().Select(static soldier => soldier.Pose.Action)];
        internal Vector2 PlaceOf(int soldier) => _position + Soldiers[soldier].Place;
        internal void Pass(int ticks) { for (int i = 0; i < ticks; i++) March(default); }
        internal void March(Vector2 velocity)
        {
            Vector2 old = _position; _position += velocity * (float)Tick;
            _soldiers = SquadMovement.Advance(_soldiers, new(old.X, 0, old.Y), Quaternion.Identity,
                new(new(_position.X, 0, _position.Y), Quaternion.Identity, _position - old, _tick * Tick, _soldiers is null ? 0 : Tick, 4, 77,
                    Live with { Aiming = Aims, Reloading = Reloads, ReloadRemainingSeconds = Reloads ? 2 : 0 }, -1)
                { Hit = Hit, HasSupport = Support, AimsAtArmor = Armor }, ground ?? Open);
            _tick++;
        }
    }
}
