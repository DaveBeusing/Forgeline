using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class LightTankTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly MatchContent Content = CentralDivideScenario.CreateContent();
    private static readonly UnitDefinition Light = Content.Units[UnitIds.LightTank], Tank = Content.Units[UnitIds.MainBattleTank];
    private static readonly WeaponDefinition Gun = Content.Weapons.GetRequired(Light.WeaponId);

    [Fact]
    public void AtEqualCostItLosesToTanksFromTheFrontAndBeatsThemFromTheSide()
    {
        const int seeds = 20;
        Assert.InRange(UnitDuels.Cost(Light) / UnitDuels.Cost(Tank), .58, .62);
        (int Tank, int Light)[] front = new (int, int)[seeds], flank = new (int, int)[seeds];
        Parallel.For(0, seeds, seed => { front[seed] = Fight(seed, new(1, 0)); flank[seed] = Fight(seed, new(0, 1)); });
        string report = "front " + string.Join(' ', front) + "; flank " + string.Join(' ', flank);
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.True(front.Count(static item => item.Tank > 0) >= seeds * .7, report);
        Assert.True(flank.Count(static item => item.Light > 0) >= seeds * .6, report);
    }

    // Three tanks look along their way. Five light tanks for the same price stand 200 m away.
    private static (int Tank, int Light) Fight(int seed, Vector2 way)
    {
        using var field = new Field(seed);
        EntityId[] tanks = [.. Enumerable.Range(-1, 3).Select(i => field.Unit(Tank.Id, new(0, i * 14), Red, way))];
        EntityId[] light = [.. Enumerable.Range(-2, 5).Select(i => field.Unit(Light.Id, new(200, i * 12), Blue, new(-1, 0)))];
        field.Run(2400, () => tanks.All(unit => field.Left(unit) == 0) || light.All(unit => field.Left(unit) == 0));
        return (tanks.Count(unit => field.Left(unit) > 0), light.Count(unit => field.Left(unit) > 0));
    }

    [Fact]
    public void ItFiresWhileItDrivesAndAttackMoveDoesNotStopIt()
    {
        using var field = new Field(0);
        EntityId light = field.Unit(Light.Id, new(200, -60), Blue, new(0, 1));
        EntityId target = field.Harmless(UnitIds.ScoutVehicle, new(60, 0));
        double ammunition = field.Ammunition(light);
        field.Submit(new AttackMoveCommand(Blue, [light], field.Ground(new(200, 60)), field.Now));
        int still = 0;
        float fastest = 0;
        field.Run(200, () =>
        {
            fastest = Math.Max(fastest, field.Speed(light));
            if (fastest > 10 && field.Speed(light) < 5) still++;
            return Flat(field.Position(light), field.Ground(new(200, 60))) < 20;
        });
        Assert.InRange(ammunition - field.Ammunition(light), 2 * Gun.AmmunitionPerShot, double.MaxValue);
        Assert.Equal((0, true), (still, fastest > 10));
        Assert.True(field.Left(target) < 1);

        // It loses a part of its rate of fire by it, and none while it stands.
        Assert.Equal(1 / Light.DrivingFire, TransportRules.FireTime(field.Entities, light), 1e-6);
        field.Submit(new StopCombatCommand(Blue, [light], field.Now));
        field.Run(60);
        Assert.Equal(1, TransportRules.FireTime(field.Entities, light));
    }

    [Fact]
    public void HuntersFollowLightTargetsAndNeverLeaveTheirArea()
    {
        for (int seed = 0; seed < 2; seed++)
        {
            using var field = new Field(seed);
            EntityId[] light = [field.Unit(Light.Id, new(0, -20), Blue, new(0, 1)), field.Unit(Light.Id, new(14, -20), Blue, new(0, 1))];
            Vector3 area = field.Ground(default);
            EntityId prey = field.Harmless(UnitIds.CargoTruck, new(0, 180), 100_000);
            field.Hunt(light, area);
            field.Run(3);
            field.Run(600, () => light.All(unit => field.Order(unit).Status == HuntStatus.Chasing && Flat(field.Position(unit), field.Position(prey)) < 160));
            Assert.All(light, unit => Assert.Equal(HuntStatus.Chasing, field.Order(unit).Status));
            Assert.True(field.Left(prey) < 1);

            // The truck flees far beyond the area.
            field.Submit(new MoveEntitiesCommand(Red, [prey], field.Ground(new(0, 420)), field.Now));
            float farthest = 0;
            field.Run(1600, () => { farthest = Math.Max(farthest, light.Max(unit => Flat(field.Position(unit), area))); return false; });
            TestContext.Current.TestOutputHelper?.WriteLine($"farthest {farthest:0} m, truck {Flat(field.Position(prey), area):0} m");
            Assert.InRange(farthest, 60, HuntSystem.AreaMeters);
            Assert.All(light, unit => Assert.True(field.Order(unit).Status == HuntStatus.Watching && Flat(field.Position(unit), area) < 60, field.Order(unit).ToString()));
        }
    }

    [Fact]
    public void HuntersBreakOffWhenAnIdentifiedTankAppears()
    {
        int survived = 0;
        for (int seed = 0; seed < 4; seed++)
        {
            using var field = new Field(seed);
            EntityId light = field.Unit(Light.Id, new(0, 0), Blue, new(0, 1));
            Vector3 area = field.Ground(default);
            field.Harmless(UnitIds.CargoTruck, new(0, 150), 100_000);
            field.Hunt([light], area);
            field.Run(3);
            field.Run(300, () => field.Order(light).Status == HuntStatus.Chasing);
            Assert.Equal(HuntStatus.Chasing, field.Order(light).Status);

            EntityId tank = field.Unit(Tank.Id, new(0, 330), Red, new(0, -1));
            field.Submit(new MoveEntitiesCommand(Red, [tank], field.Ground(new(0, 200)), field.Now));
            field.Run(900, () => field.Order(light).Status == HuntStatus.Evading);
            Assert.Equal(HuntStatus.Evading, field.Order(light).Status);
            float farthest = 0;
            field.Run(900, () => { farthest = Math.Max(farthest, Flat(field.Position(light), area)); return field.Left(light) == 0; });
            if (field.Left(light) > 0) survived++;
            Assert.InRange(farthest, 0, HuntSystem.AreaMeters);
        }
        Assert.True(survived >= 3, $"{survived} of 4");
    }

    [Fact]
    public void OnlyLightTanksHuntAndEveryOtherOrderEndsTheHunt()
    {
        using var field = new Field(0);
        EntityId light = field.Unit(Light.Id, new(0, 0), Blue, new(0, 1)), tank = field.Unit(Tank.Id, new(20, 0), Blue, new(0, 1));
        MoveEntitiesCommand hunt = field.Hunt([light, tank], field.Ground(new(0, 60)));
        field.Run(3);
        Assert.Equal((1, 1), (hunt.AcceptedTargetCount, hunt.RejectedTargetCount));
        Assert.False(field.Entities.HasComponent<HuntOrder>(tank));

        foreach (ISimulationCommand order in new ISimulationCommand[]
        {
            new MoveEntitiesCommand(Blue, [light], field.Ground(new(0, 90)), field.Now), new AttackMoveCommand(Blue, [light], field.Ground(new(0, 90)), field.Now),
            new HoldPositionCommand(Blue, [light], field.Now), new StopCombatCommand(Blue, [light], field.Now)
        })
        {
            field.Hunt([light], field.Ground(new(0, 60)));
            field.Run(3);
            Assert.True(field.Entities.HasComponent<HuntOrder>(light));
            field.Submit(order);
            field.Run(3);
            Assert.False(field.Entities.HasComponent<HuntOrder>(light), order.GetType().Name);
        }
    }

    [Fact]
    public void ItCrossesWhateverATankCrosses()
    {
        Assert.Equal(Tank.MovementClass, Light.MovementClass);
        Assert.InRange(Light.Movement.Radius, 0, Tank.Movement.Radius);
        Assert.InRange(Light.Movement.MaximumSlopeDegrees, Tank.Movement.MaximumSlopeDegrees, 90);
    }

    [Fact]
    public void NoWayRoundAnObstacleLeadsHuntersOutOfTheirArea()
    {
        UnitDuels.Arena arena = UnitDuels.Arena.Find(ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey));
        var farthest = new float[16];
        int chased = 0;
        Parallel.For(0, farthest.Length, seed =>
        {
            using var field = new Field(arena, 0);
            var random = new Random(seed);
            // Anywhere on the map: at rivers, in woods and between houses.
            Vector2 middle = default, target = default;
            for (int i = 0; i < 1000; i++)
            {
                middle = new(random.Next(200, 1800), random.Next(200, 1800));
                target = middle + Vector2.Transform(new(0, random.Next(160, 300)), Matrix3x2.CreateRotation(random.NextSingle() * MathF.Tau));
                if (field.IsOpen(middle) && field.IsOpen(target)) break;
            }
            EntityId light = field.Put(Light.Id, middle, Blue), prey = field.Put(UnitIds.CargoTruck, target, Red), scouts = field.Put(UnitIds.ReconTeam, target + new Vector2(5, 5), Blue);
            field.Entities.SetComponent(scouts, new FirePolicyState(FirePolicy.HoldFire));
            field.Entities.SetComponent(prey, new HealthState(1e6, 1e6));
            Vector3 area = field.Position(light);
            field.Hunt([light], area);
            field.Run(3);
            bool chases = false;
            field.Run(1200, () =>
            {
                chases |= field.Order(light).Status == HuntStatus.Chasing;
                farthest[seed] = Math.Max(farthest[seed], Flat(field.Position(light), area));
                return false;
            });
            if (chases) Interlocked.Increment(ref chased);
        });
        string report = string.Join(' ', farthest.Select(static value => $"{value:0}")) + $"; {chased} chased";
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.True(chased >= farthest.Length / 2, report);
        Assert.All(farthest, value => Assert.InRange(value, 0, HuntSystem.AreaMeters));
    }

    [Fact]
    public void SaveAndReplayKeepTheHunt()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7698);
        MatchComposition basis = settings.Composition;
        EntityId light = default;
        Vector3 area = default;
        MatchComposition composition = basis with { Key = "hunt-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 30);
            area = place;
            light = factory.Create(content.Units[UnitIds.LightTank], place, Blue);
            EntityId enemy = factory.Create(content.Units[UnitIds.CargoTruck], place + new Vector3(0, 0, 190), Red);
            entities.SetComponent(enemy, new HealthState(1e6, 1e6));
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        EntityRegistry entities = original.Simulation.Entities;
        original.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [light], area, original.Simulation.CurrentTick, shape: new MoveShape { Hunt = true }), original.Simulation.CurrentTick.Next());
        Run(3);
        for (int tick = 0; tick < 900 && Order().Status != HuntStatus.Chasing; tick++) Run(1);
        Run(5);
        Check(Order().Status == HuntStatus.Chasing);

        HuntOrder Order() => entities.GetComponent<HuntOrder>(light);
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

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    internal sealed class Field : IDisposable
    {
        private readonly MatchRuntime _match;
        private readonly Vector2 _middle, _ahead, _across;

        private static readonly Lazy<UnitDuels.Arena> s_arena = new(static () => UnitDuels.Arena.Find(ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey)));

        internal Field(int seed) : this(s_arena.Value, seed) { }

        internal Field(UnitDuels.Arena arena, int seed)
        {
            _match = arena.Create(DuelPlace.Open, seed);
            _middle = arena.Middle(DuelPlace.Open);
            var random = new Random(698 + seed);
            Sight = new(_match.Terrain);
            // Turned to every side, but always so that the ground between both is open.
            for (int i = 0; i < 200; i++)
            {
                (float sine, float cosine) = MathF.SinCos(random.NextSingle() * MathF.Tau);
                (_ahead, _across) = (new(sine, cosine), new(cosine, -sine));
                Vector2 far = Place(new(0, 420));
                if (_match.Terrain.TrySampleHeight(far.X, far.Y, out _) && Sees(200, -40) && Sees(200, 40) && Sees(120, 0) && Sees(-120, 0) && Sees(0, 150)) return;
            }
            Assert.Fail("There is no open ground.");

            bool Sees(float x, float z) => Sight.HasLineOfFire(Ground(new(x, 0)) + Vector3.UnitY, Ground(new(0, z)) + Vector3.UnitY);
        }

        internal MatchRuntime Match => _match;
        internal TerrainLineOfFirePolicy Sight { get; }
        internal Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;

        internal double Ammunition(EntityId unit) => _match.Inventories.GetQuantity(Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition);
        internal float Speed(EntityId unit) => Entities.GetComponent<GroundMovementState>(unit).Velocity.Length();
        internal HuntOrder Order(EntityId unit) => Entities.GetComponent<HuntOrder>(unit);

        internal MoveEntitiesCommand Hunt(EntityId[] units, Vector3 area)
        {
            var order = new MoveEntitiesCommand(Blue, units, area, Now, shape: new MoveShape { Hunt = true });
            Submit(order);
            return order;
        }

        /// <summary>An enemy that never fires.</summary>
        internal EntityId Harmless(UnitId kind, Vector2 place, double? health = null)
        {
            EntityId unit = Unit(kind, place, Red, new(0, 1));
            if (Entities.HasComponent<FirePolicyState>(unit)) Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            if (health is { } points) Entities.SetComponent(unit, new HealthState(points, points));
            return unit;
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

        /// <summary>Whether a tank can stand there. The place is one of the map and not of the field.</summary>
        internal bool IsOpen(Vector2 at)
        {
            NavigationGrid grid = _match.Services.Navigation.World.Grid;
            return grid.TryWorldToCell(new(at.X, 0, at.Y), out NavigationCellCoordinate cell) && grid.IsTraversable(cell, new NavigationAgent(NavigationMovementClass.Tracked).Capabilities);
        }

        internal EntityId Put(UnitId kind, Vector2 at, PlayerId owner)
        {
            EntityId unit = _match.UnitFactory.Create(_match.Services.UnitDefinitions[kind], UnitDuels.Ground(_match.Terrain, at), owner);
            // A hunter leaves its area for supplies.
            if (Entities.HasComponent<AutomaticResupplyPolicy>(unit)) Entities.RemoveComponent<AutomaticResupplyPolicy>(unit);
            return unit;
        }

        internal EntityId Unit(UnitId kind, Vector2 place, PlayerId owner, Vector2 way)
        {
            EntityId unit = _match.UnitFactory.Create(_match.Services.UnitDefinitions[kind], Ground(place), owner);
            Vector2 towards = _across * way.X + _ahead * way.Y;
            float heading = MathF.Atan2(towards.X, towards.Y);
            Entities.SetComponent(unit, Entities.GetComponent<WorldTransform>(unit) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
            Entities.SetComponent(unit, Entities.GetComponent<GroundMovementState>(unit) with { HeadingRadians = heading });
            if (Entities.HasComponent<FirePolicyState>(unit)) Entities.SetComponent(unit, new FirePolicyState(FirePolicy.FireAtWill));
            if (Entities.HasComponent<AutomaticResupplyPolicy>(unit)) Entities.RemoveComponent<AutomaticResupplyPolicy>(unit);
            return unit;
        }

        public void Dispose() => _match.Dispose();
    }
}
