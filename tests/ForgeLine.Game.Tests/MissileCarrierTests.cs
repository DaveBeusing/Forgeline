using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class MissileCarrierTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly MatchContent Content = CentralDivideScenario.CreateContent();
    private static readonly UnitDefinition Carrier = Content.Units[UnitIds.MissileCarrier], Tank = Content.Units[UnitIds.MainBattleTank];
    private static readonly WeaponDefinition Missile = Content.Weapons.GetRequired(Carrier.WeaponId);

    [Fact]
    public void TwoCostAsMuchAsATankAndTheirMissilesOnlyHurtVehicles()
    {
        Assert.InRange(2 * UnitDuels.Cost(Carrier) / UnitDuels.Cost(Tank), .95, 1.05);
        TechnologyDefinition research = Content.Technologies.Definitions.Single(item => item.Unlocks.Contains(Carrier.RequiredTechnologyCapability));
        Assert.Equal(TechnologyIds.MechanizedSystems, research.Id);
        Assert.Contains(Carrier.DisplayName, research.EffectDescription);
        Assert.Equal(Content.Weapons.GetRequired(DirectorateContent.WeaponIds.AntiTankMissile).Damage, Missile.Damage);
        Assert.False(Missile.Effectiveness.CanEngage(TargetClass.Infantry));
        // Four are ready and four are in reserve.
        Assert.Equal(2 * Missile.MagazineSize * Missile.AmmunitionPerShot, Carrier.AmmunitionCapacity);
    }

    [Fact]
    public void AnAmbushDestroysATankOfTheSamePriceAndAnOpenFightDoesNot()
    {
        const int seeds = 12;
        UnitDuels.Arena arena = UnitDuels.Arena.Find(ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey));
        (double Tank, double Carriers)[] ambush = new (double, double)[seeds], open = new (double, double)[seeds];
        Parallel.For(0, seeds, seed => { ambush[seed] = Ambush(arena, seed); open[seed] = Open(arena, seed); });
        string report = "ambush " + string.Join(' ', ambush.Select(static item => $"{item.Tank:0.0}/{item.Carriers:0.0}")) + "; open " + string.Join(' ', open.Select(static item => $"{item.Tank:0.0}/{item.Carriers:0.0}"));
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.True(ambush.Count(static item => item.Tank == 0) >= seeds * 3 / 4, report);
        Assert.True(open.Count(static item => item.Tank > 0 && item.Carriers == 0) >= seeds * 3 / 4, report);
    }

    // A recon team sees a tank drive by. The carriers stand 330 m beside its way.
    internal static (double Tank, double Carriers) Ambush(UnitDuels.Arena arena, int seed, UnitId? kind = null, float scouts = 130)
    {
        using var field = new Field(arena, seed);
        EntityId tank = field.Unit(kind ?? UnitIds.MainBattleTank, new(0, -90), Red, new(0, 1));
        EntityId[] carriers = [field.Unit(Carrier.Id, new(330, -12), Blue, new(-1, 0)), field.Unit(Carrier.Id, new(330, 12), Blue, new(-1, 0))];
        EntityId team = field.Unit(UnitIds.ReconTeam, new(scouts, 0), Blue, new(-1, 0));
        field.Entities.SetComponent(team, new FirePolicyState(FirePolicy.HoldFire));
        field.Submit(new MoveEntitiesCommand(Red, [tank], field.Ground(new(0, 150)), field.Now));
        field.Run(1800, () => field.Left(tank) == 0 || carriers.All(unit => field.Left(unit) == 0));
        return (field.Left(tank), carriers.Sum(field.Left) / 2);
    }

    private static (double Tank, double Carriers) Open(UnitDuels.Arena arena, int seed)
    {
        using var field = new Field(arena, seed);
        EntityId tank = field.Unit(UnitIds.MainBattleTank, new(0, 0), Red, new(1, 0));
        EntityId[] carriers = [field.Unit(Carrier.Id, new(150, -12), Blue, new(-1, 0)), field.Unit(Carrier.Id, new(150, 12), Blue, new(-1, 0))];
        field.Run(1800, () => field.Left(tank) == 0 || carriers.All(unit => field.Left(unit) == 0));
        return (field.Left(tank), carriers.Sum(field.Left) / 2);
    }

    [Fact]
    public void ItFiresOnlyFromAHaltAndTurnsNothingButItsLauncher()
    {
        using var field = new Field(0);
        EntityId carrier = field.Unit(Carrier.Id, new(300, 0), Blue, new(0, 1)), tank = field.Dummy(new(0, 0));
        field.Entities.AddComponent(carrier, new AdvanceStyle(AdvanceBehaviour.Fast));
        Vector3 goal = field.Ground(new(300, 60));
        field.Submit(new MoveEntitiesCommand(Blue, [carrier], goal, field.Now));
        field.Run(400, () => Flat(field.Position(carrier) - goal) < 3 && !field.Entities.HasComponent<MovementOrder>(carrier) || field.Ready(carrier) < Missile.MagazineSize);
        Assert.Equal(Missile.MagazineSize, field.Ready(carrier));
        Quaternion before = field.Entities.GetComponent<WorldTransform>(carrier).Rotation;
        field.Run(200, () => field.Left(tank) < 1);
        Assert.True(field.Left(tank) < 1);
        Assert.InRange(MathF.Abs(Quaternion.Dot(before, field.Entities.GetComponent<WorldTransform>(carrier).Rotation)), .999f, 1.001f);
    }

    [Fact]
    public void ItLoadsOneMissileAfterTheOtherUntilItsReserveIsGone()
    {
        using var field = new Field(0);
        EntityId carrier = field.Unit(Carrier.Id, new(300, 0), Blue, new(-1, 0)), tank = field.Dummy(new(0, 0), 1e6);
        field.Entities.AddComponent(carrier, new AdvanceStyle(AdvanceBehaviour.Fast));
        field.Run(600, () => field.Ready(carrier) == 0 && field.Now.Value > 5);
        Assert.Equal(0, field.Ready(carrier));
        Assert.Equal(4 * Missile.AmmunitionPerShot, field.Ammunition(carrier), 6);
        // It fires the next one as soon as it is on the rack. That takes 12 seconds.
        ulong empty = field.Now.Value;
        field.Run(400, () => field.Ammunition(carrier) < 4 * Missile.AmmunitionPerShot);
        Assert.InRange(field.Now.Value - empty, 240UL, 330UL);
        // Without a target it fills the rack.
        Assert.True(field.Entities.DestroyEntity(tank));
        field.Run(900, () => field.Ready(carrier) == 3);
        Assert.Equal((3, 3 * Missile.AmmunitionPerShot), (field.Ready(carrier), Math.Round(field.Ammunition(carrier), 6)));
        // Every missile of the reserve is on the rack now.
        field.Run(300);
        Assert.Equal(3, field.Ready(carrier));
        Assert.False(field.Entities.GetComponent<MissileRack>(carrier).Loading);
    }

    [Theory]
    [InlineData(AdvanceBehaviour.Careful, 3)]
    [InlineData(AdvanceBehaviour.Balanced, 0)]
    [InlineData(AdvanceBehaviour.Fast, 0)]
    public void ItLeavesAsItWasToldAndNeverTowardsTheTarget(AdvanceBehaviour behaviour, int left)
    {
        using var field = new Field(0);
        EntityId carrier = field.Unit(Carrier.Id, new(240, 0), Blue, new(-1, 0)), tank = field.Dummy(new(0, 0), 1e6);
        if (behaviour != AdvanceBehaviour.Balanced) field.Entities.AddComponent(carrier, new AdvanceStyle(behaviour));
        Vector3 start = field.Position(carrier), enemy = field.Position(tank);
        field.Run(700, () => field.Entities.HasComponent<MovementOrder>(carrier));
        if (behaviour == AdvanceBehaviour.Fast)
        {
            Assert.False(field.Entities.HasComponent<MovementOrder>(carrier));
            Assert.Equal(start, field.Position(carrier));
            return;
        }
        Assert.Equal(left, field.Ready(carrier));
        Vector3 goal = field.Entities.GetComponent<MovementOrder>(carrier).WorldTarget;
        Assert.InRange(Flat(goal - start), 55, 155);
        float nearest = Flat(start - enemy) - 2;
        field.Run(400, () => { Assert.True(Flat(field.Position(carrier) - enemy) >= nearest); return Flat(field.Position(carrier) - goal) < 3; });
        Assert.InRange(Flat(field.Position(carrier) - goal), 0, 3);
        // The tank sees 250 m far.
        Assert.True(Flat(goal - enemy) > Tank.VisualSensorRangeMeters || !field.Sight.HasLineOfFire(enemy, goal));
    }

    [Fact]
    public void OrdersOfThePlayerComeFirst()
    {
        using var field = new Field(0);
        EntityId carrier = field.Unit(Carrier.Id, new(240, 0), Blue, new(-1, 0));
        field.Dummy(new(0, 0), 1e6);
        field.Submit(new HoldPositionCommand(Blue, [carrier], field.Now));
        Vector3 start = field.Position(carrier);
        field.Run(700);
        Assert.True(field.Ammunition(carrier) <= 4 * Missile.AmmunitionPerShot);
        Assert.InRange(Flat(field.Position(carrier) - start), 0, .5f);

        // The setting also counts for vehicles with a rack.
        PlayerTacticalActionCommand command = PlayerTacticalActionCommand.SetAdvance(Blue, [carrier], AdvanceBehaviour.Careful, field.Now, field.Match.Intelligence,
            field.Match.Services.Weapons, field.Match.Services.ArtilleryWeapons);
        field.Submit(command);
        field.Run(2);
        Assert.Equal(1, command.AcceptedTargetCount);
        Assert.Equal(AdvanceBehaviour.Careful, CoverAdvanceSystem.BehaviourOf(field.Entities, carrier));
    }

    [Fact]
    public void SmokeAndAHouseInBetweenStopTheMissile()
    {
        using var field = new Field(0);
        EntityId carrier = field.Unit(Carrier.Id, new(300, 0), Blue, new(-1, 0)), tank = field.Dummy(new(0, 0));
        field.Run(400, () => field.Entities.Query<GuidedMissile>().GetEnumerator().MoveNext());
        EntityId cloud = field.Entities.CreateEntity();
        field.Entities.AddComponent(cloud, new SmokeCloud(field.Ground(new(150, 0)), 14, field.Now, new(field.Now.Value + 400)));
        field.Run(100);
        Assert.Equal(1, field.Left(tank));
        Assert.Equal(MissileLoss.Smoke, field.Entities.GetComponent<MissileReport>(carrier).Loss);

        using var town = new SolidObstacleTests.Town("apartment_brick", 3000);
        EntityId hidden = town.Unit(Carrier.Id, Blue, new(0, 0, -90)), target = town.Unit(UnitIds.MainBattleTank, Red, new(0, 0, 60));
        town.Entities.SetComponent(target, new FirePolicyState(FirePolicy.HoldFire));
        Assert.False(town.LineOfFire(hidden, target));
        town.Run(200);
        Assert.Equal(town.FullHealth(target), town.Health(target));
    }

    [Fact]
    public void NobodyNoticesALaunchFromFarAway()
    {
        foreach (bool seen in (bool[])[true, false])
        {
            using var field = new Field(0);
            field.Unit(Carrier.Id, new(330, 0), Blue, new(-1, 0));
            EntityId tank = field.Dummy(new(0, 0), keepsSmoke: false);
            EntityId scouts = field.Unit(UnitIds.ReconTeam, new(130, 15), Blue, new(-1, 0));
            field.Entities.SetComponent(scouts, new FirePolicyState(FirePolicy.HoldFire));
            if (seen) field.Entities.SetComponent(field.Unit(UnitIds.RifleSquad, new(280, 10), Red, new(1, 0)), new FirePolicyState(FirePolicy.HoldFire));
            field.Run(130);
            Assert.Equal(Tank.SmokeCharges - (seen ? 1 : 0), field.Entities.GetComponent<SmokeLauncher>(tank).Charges);
            Assert.Equal(seen, field.Left(tank) == 1);
        }
    }

    [Fact]
    public void SaveAndReplayKeepTheRackWhileItLoads()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7697);
        MatchComposition basis = settings.Composition;
        EntityId carrier = default;
        MatchComposition composition = basis with { Key = "missile-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 30);
            carrier = factory.Create(content.Units[UnitIds.MissileCarrier], place, Blue);
            EntityId enemy = factory.Create(content.Units[UnitIds.CargoTruck], place + new Vector3(0, 0, 150), Red);
            entities.SetComponent(enemy, new HealthState(1e6, 1e6));
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        EntityRegistry entities = original.Simulation.Entities;
        MissileRack Rack() => entities.GetComponent<MissileRack>(carrier);
        for (int tick = 0; tick < 900 && !Rack().Moves; tick++) Run(1);
        Run(5);
        Check(Rack().Moves);
        for (int tick = 0; tick < 900 && !(Rack().Loading && Rack().Ready > 0); tick++) Run(1);
        Run(40);
        Check(Rack().Loading);

        void Run(int ticks) => original.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        void Check(bool stage)
        {
            Assert.True(stage);
            MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
            using var restored = MatchPersistenceService.Restore(save, Resolve);
            using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
            Assert.All((MatchRuntime[])[original, restored, replayed], runtime => Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256()));
            restored.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
            Run(60);
            Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        }
    }

    private static float Flat(Vector3 way) => MathF.Sqrt(way.X * way.X + way.Z * way.Z);

    private sealed class Field : IDisposable
    {
        private readonly MatchRuntime _match;
        private readonly Vector2 _middle, _ahead, _across;

        private static readonly Lazy<UnitDuels.Arena> s_arena = new(static () => UnitDuels.Arena.Find(ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey)));

        internal Field(int seed) : this(s_arena.Value, seed) { }

        internal Field(UnitDuels.Arena arena, int seed)
        {
            _match = arena.Create(DuelPlace.Open, seed);
            _middle = arena.Middle(DuelPlace.Open);
            var random = new Random(697 + seed);
            Sight = new(_match.Terrain);
            // Turned to every side, but always so that the ground between both is open.
            for (int i = 0; i < 200; i++)
            {
                (float sine, float cosine) = MathF.SinCos(random.NextSingle() * MathF.Tau);
                (_ahead, _across) = (new(sine, cosine), new(cosine, -sine));
                if (Sees(330, -20) && Sees(330, 20) && Sees(130, -20) && Sees(130, 20)) return;
            }
            Assert.Fail("There is no open ground.");

            bool Sees(float x, float z) => Sight.HasLineOfFire(Ground(new(x, 0)) + Vector3.UnitY, Ground(new(0, z)) + Vector3.UnitY);
        }

        internal MatchRuntime Match => _match;
        internal TerrainLineOfFirePolicy Sight { get; }
        internal Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        internal int Ready(EntityId carrier) => Entities.GetComponent<WeaponState>(carrier) is { MagazineInitialized: true } weapon ? weapon.MagazineShotsRemaining : Missile.MagazineSize;
        internal double Ammunition(EntityId unit) => _match.Inventories.GetQuantity(Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition);

        /// <summary>A tank that never fires.</summary>
        internal EntityId Dummy(Vector2 place, double? health = null, bool keepsSmoke = true)
        {
            EntityId tank = Unit(UnitIds.MainBattleTank, place, Red, new(1, 0));
            Entities.SetComponent(tank, new FirePolicyState(FirePolicy.HoldFire));
            if (keepsSmoke) Entities.AddComponent(tank, new KeepsSmoke());
            if (health is { } points) Entities.SetComponent(tank, new HealthState(points, points));
            // Somebody has to see it.
            EntityId scouts = Unit(UnitIds.ReconTeam, place + new Vector2(130, 40), Blue, new(-1, 0));
            Entities.SetComponent(scouts, new FirePolicyState(FirePolicy.HoldFire));
            return tank;
        }

        internal EntityRegistry Entities => _match.Simulation.Entities;
        internal SimulationTick Now => _match.Simulation.CurrentTick;

        internal Vector2 Place(Vector2 place) => _middle + _across * place.X + _ahead * place.Y;
        internal Vector3 Ground(Vector2 place) { Vector2 at = Place(place); return UnitDuels.Ground(_match.Terrain, at); }
        internal double Left(EntityId unit) => Entities.IsAlive(unit) && Entities.TryGetComponent(unit, out HealthState health) && !health.IsDepleted ? health.Current / health.Maximum : 0;
        internal void Submit(ISimulationCommand command) => _match.Simulation.SubmitCommand(command, Now.Next());

        internal void Run(int ticks, Func<bool>? done = null)
        {
            for (int tick = 0; tick < ticks && done?.Invoke() != true; tick++) _match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        }

        internal EntityId Unit(UnitId kind, Vector2 place, PlayerId owner, Vector2 way)
        {
            EntityId unit = _match.UnitFactory.Create(_match.Services.UnitDefinitions[kind], Ground(place), owner);
            Vector2 towards = _across * way.X + _ahead * way.Y;
            float heading = MathF.Atan2(towards.X, towards.Y);
            Entities.SetComponent(unit, Entities.GetComponent<WorldTransform>(unit) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
            Entities.SetComponent(unit, Entities.GetComponent<GroundMovementState>(unit) with { HeadingRadians = heading });
            Entities.SetComponent(unit, new FirePolicyState(FirePolicy.FireAtWill));
            if (Entities.HasComponent<AutomaticResupplyPolicy>(unit)) Entities.RemoveComponent<AutomaticResupplyPolicy>(unit);
            return unit;
        }

        public void Dispose() => _match.Dispose();
    }
}
