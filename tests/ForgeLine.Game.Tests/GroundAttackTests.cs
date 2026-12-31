using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class GroundAttackTests
{
    private const int Second = FixedTickClock.DefaultTicksPerSecond;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly UnitDefinition Definition = DirectorateContent.CreateUnitCatalog()[UnitIds.GroundAttackAircraft];
    private static readonly ArtilleryWeaponCatalog Loads = DirectorateContent.CreateArtilleryWeaponCatalog();

    [Fact]
    public void EveryLoadFillsTheSameStockAndItCostsNearlyThreeTanks()
    {
        WeaponDefinition gun = DirectorateContent.CreateWeaponCatalog().GetRequired(Definition.WeaponId);
        foreach (AircraftLoad load in Enum.GetValues<AircraftLoad>())
            Assert.Equal(Definition.AmmunitionCapacity, gun.MagazineSize * gun.AmmunitionPerShot + AircraftLoadRules.CountOf(load) * Loads.GetRequired(Definition.Loads!.Value.Of(load)).AmmunitionPerShot, 6);
        double tank = DirectorateContent.CreateUnitCatalog()[UnitIds.MainBattleTank].Costs.Sum(static cost => cost.Quantity);
        Assert.InRange(Definition.Costs.Sum(static cost => cost.Quantity) / tank, 2.7, 2.9);
    }

    [Theory]
    [InlineData(AircraftLoad.Bombs)]
    [InlineData(AircraftLoad.Clusters)]
    [InlineData(AircraftLoad.Rockets)]
    public void TheHitsLieOnALineAcrossTheTarget(AircraftLoad load)
    {
        using var field = new FortificationTests.Field();
        Vector3 middle = Middle(field);
        EntityId unit = Fly(field, Away(field, middle, 700), load);
        Strike(field, [unit], default, middle, heading: MathF.PI / 2);
        var hits = new List<Vector3>();
        var falling = new Dictionary<EntityId, Vector3>();
        float slowest = float.PositiveInfinity, fastest = 0, speed = 0;
        for (int tick = 0; tick < 60 * Second; tick++)
        {
            field.Run(1);
            hits.AddRange(field.Match.Services.CombatRuntime.Events.Where(item => item.Type == CombatEventType.Impact && item.Source == unit).Select(static item => item.Position));
            foreach (EntityId bomb in field.Entities.Query<IndirectFireProjectileState>())
            {
                if (field.Entities.GetComponent<IndirectFireProjectileState>(bomb) is not { HasImpacted: false } state || state.Source != unit) continue;
                Vector3 place = field.Position(bomb);
                if (falling.TryGetValue(bomb, out Vector3 last)) { float pace = Flat(place - last) * Second; slowest = MathF.Min(slowest, pace); fastest = MathF.Max(fastest, pace); }
                else speed = Flat(field.Entities.GetComponent<AirMovementState>(unit).Velocity);
                falling[bomb] = place;
            }
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{load}: speed {speed:0}, {slowest:0.0} to {fastest:0.0}; " + string.Join(" ", hits.Select(hit => $"({hit.X - middle.X:0},{hit.Z - middle.Z:0})")));
        Assert.Equal(AircraftLoadRules.CountOf(load), hits.Count);
        Assert.Equal(0, field.Entities.GetComponent<AircraftPayload>(unit).Left);
        Assert.All(hits, hit => Assert.InRange(hit.Z - middle.Z, load == AircraftLoad.Clusters ? -22 : -14, load == AircraftLoad.Clusters ? 22 : 14));
        Assert.InRange(hits.Average(hit => hit.X) - middle.X, -12, 12);
        if (load != AircraftLoad.Rockets) { Assert.InRange(slowest, speed - 16, speed); Assert.InRange(fastest, speed - 2, speed + 16); }
    }

    [Fact]
    public void TwoAircraftDestroyABridge()
    {
        using var field = new FortificationTests.Field();
        EntityId bridge = default;
        foreach (EntityId crossing in field.Entities.Query<BridgeCombat>()) { bridge = crossing; break; }
        EntityId[] units = [Fly(field, Away(field, field.Position(bridge), 600)), Fly(field, Away(field, field.Position(bridge), 700))];
        Watch(field, bridge);
        Strike(field, units, bridge, field.Position(bridge));
        double least = Least(field, bridge, 90);
        TestContext.Current.TestOutputHelper!.WriteLine($"left {least}");
        Assert.Equal(0, least);
    }

    [Fact]
    public void EachOfTwoAircraftDestroysABunker()
    {
        using var field = new FortificationTests.Field();
        BuildingDefinition definition = field.Match.Services.BuildingDefinitions[BuildingIds.Bunker];
        EntityId[] bunkers = [field.Build(BuildingIds.Bunker, field.Center), field.Build(BuildingIds.Bunker, field.Center + new Vector3(0, 0, -40))];
        foreach (EntityId bunker in bunkers) field.Entities.SetComponent(bunker, new Combatant(new((uint)Red.Value)));
        EntityId[] units = [Fly(field, Away(field, field.Center, 600)), Fly(field, Away(field, field.Center, 700))];
        for (int index = 0; index < 2; index++) Strike(field, [units[index]], default, field.Position(bunkers[index]));
        double[] least = [definition.MaximumHealth, definition.MaximumHealth];
        for (int tick = 0; tick < 60 * Second; tick++)
        {
            field.Run(1);
            for (int index = 0; index < 2; index++) least[index] = field.Entities.IsAlive(bunkers[index]) && field.Entities.TryGetComponent(bunkers[index], out HealthState health) ? Math.Min(least[index], health.Current) : 0;
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"left {least[0]}, {least[1]}");
        Assert.All(least, static left => Assert.Equal(0, left));
    }

    [Fact]
    public void AirDefenceAlongTheWayStopsHalfOfTheFlights()
    {
        int rounds = int.TryParse(Environment.GetEnvironmentVariable("FORGELINE_ROUNDS"), out int wanted) ? wanted : 8, stopped = 0, lost = 0, released = 0;
        var random = new Random(717);
        for (int round = 0; round < rounds; round++)
        {
            using var field = new FortificationTests.Field();
            Vector3 middle = Middle(field), way = Direction(random.NextSingle() * MathF.Tau), side = new(way.Z, 0, -way.X);
            // Two flak tanks and a team with missiles stand along the last part of the way.
            foreach ((UnitId kind, float before) in new[] { (UnitIds.FlakTank, 160f), (UnitIds.FlakTank, 300f), (UnitIds.AirDefenceTeam, 230f) })
                field.Unit(kind, middle - way * before + side * (random.NextSingle() * 160 - 80), Red);
            EntityId[] units = [Fly(field, middle - way * 800 + side * 40), Fly(field, middle - way * 830 - side * 40)];
            field.Submit(new MoveEntitiesCommand(Blue, units, middle, field.Match.Simulation.CurrentTick, shape: new MoveShape(MathF.Atan2(way.X, way.Z)) { Flight = FlightOrderKind.AttackRun }));
            for (int tick = 0; tick < 45 * Second; tick++) field.Run(1);
            int bombs = 0, dead = 0;
            foreach (EntityId unit in units)
                if (!field.Entities.IsAlive(unit) || !field.Entities.TryGetComponent(unit, out AircraftPayload payload)) dead++;
                else if (payload.Left == 0) bombs++;
            // One load is not enough for a bridge, so the flight has failed when one of them is stopped.
            if (bombs < units.Length) stopped++;
            lost += dead;
            released += bombs;
            TestContext.Current.TestOutputHelper!.WriteLine($"round {round}: lost {dead}, released {bombs}, health {string.Join(' ', units.Select(unit => field.Entities.IsAlive(unit) && field.Entities.TryGetComponent(unit, out HealthState health) ? health.Current : 0))}");
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{stopped} of {rounds} flights stopped, {lost} aircraft lost, {released} came home after the attack");
        Assert.True(stopped * 2 >= rounds);
    }

    [Fact]
    public void TheCrewChangesTheLoadOnTheAirfieldAndPutsTheOldOneBack()
    {
        using var field = new FortificationTests.Field();
        Vector3 middle = Middle(field), half = new(AirfieldGeometry.WidthMeters / 2, 1.5f, AirfieldGeometry.LengthMeters / 2);
        InventoryId stock = field.Match.Inventories.CreateInventory(new InventorySpecification(1e6));
        foreach (ResourceId resource in new[] { ResourceIds.Fuel, ResourceIds.Ammunition, ResourceIds.Steel }) field.Match.Inventories.Add(stock, resource, 10_000);
        EntityId airfield = field.Entities.CreateEntity();
        field.Entities.AddComponent(airfield, new WorldTransform(field.Ground(middle) + new Vector3(0, half.Y, 0), Quaternion.Identity, half * 2));
        field.Entities.AddComponent(airfield, new ControllableEntity(Blue, ControllableEntityCategory.Building));
        field.Entities.AddComponent(airfield, new Airfield(stock, Blue, false, default, default, default, default, default));
        field.Entities.AddComponent(airfield, HealthState.Full(1800));
        EntityId unit = Fly(field, middle + new Vector3(0, 0, 500));
        Until(field, 120, () => Step() == AircraftStep.Ready);
        AircraftPayload payload = field.Entities.GetComponent<AircraftPayload>(unit);
        Assert.Equal((AircraftLoad.Bombs, 4, 300), (payload.Load, payload.Left, payload.Rounds));

        double before = Ammunition();
        field.Submit(new SetAircraftLoadCommand(Red, [unit], AircraftLoad.Rockets, field.Match.Simulation.CurrentTick));
        Assert.Equal(AircraftLoad.Bombs, field.Entities.GetComponent<AircraftPayload>(unit).Wanted);
        field.Submit(new SetAircraftLoadCommand(Blue, [unit], AircraftLoad.Rockets, field.Match.Simulation.CurrentTick));
        field.Run(2);
        Assert.Equal(AircraftStep.Service, Step());
        payload = field.Entities.GetComponent<AircraftPayload>(unit);
        Assert.Equal(AircraftLoad.Rockets, payload.Load);
        Assert.InRange(payload.Left, 0, 7);
        Assert.True(Ammunition() > before);
        Until(field, 90, () => Step() == AircraftStep.Ready);
        Assert.Equal(8, field.Entities.GetComponent<AircraftPayload>(unit).Left);
        Assert.Equal(before, Ammunition(), 3);

        // In the air it keeps what it has. It gets the other load after its return.
        Strike(field, [unit], default, middle + new Vector3(300, 0, 300));
        Until(field, 90, () => Step() == AircraftStep.Free && field.Position(unit).Y > field.Ground(field.Position(unit)).Y + 30);
        field.Submit(new SetAircraftLoadCommand(Blue, [unit], AircraftLoad.Clusters, field.Match.Simulation.CurrentTick));
        field.Run(5);
        payload = field.Entities.GetComponent<AircraftPayload>(unit);
        Assert.Equal((AircraftLoad.Rockets, 8, AircraftLoad.Clusters), (payload.Load, payload.Left, payload.Wanted));
        Until(field, 240, () => Step() == AircraftStep.Ready);
        payload = field.Entities.GetComponent<AircraftPayload>(unit);
        Assert.Equal((AircraftLoad.Clusters, 20), (payload.Load, payload.Left));

        AircraftStep Step() => field.Entities.GetComponent<Aircraft>(unit).Step;
        double Ammunition() => field.Match.Inventories.GetQuantity(stock, ResourceIds.Ammunition);
    }

    [Theory]
    [InlineData(AircraftLoad.Bombs, 4)]
    [InlineData(AircraftLoad.Clusters, 0)]
    [InlineData(AircraftLoad.Rockets, 0)]
    public void OnlyLargeBombsLeaveCratersThatGiveCover(AircraftLoad load, int craters)
    {
        using var field = new FortificationTests.Field();
        Vector3 middle = Middle(field);
        EntityId unit = Fly(field, Away(field, middle, 600), load);
        Strike(field, [unit], default, middle);
        field.Run(50 * Second);
        Assert.Equal(0, field.Entities.GetComponent<AircraftPayload>(unit).Left);
        Vector3[] holes = field.Match.Services.DerivedCover.CaptureCraters();
        Assert.Equal(craters, holes.Length);
        Assert.All(holes, hole => Assert.True(field.Match.Services.Cover.ProtectionAt(hole).DamageMultiplier < 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASquadThatSeesTheAircraftComeRunsIntoCoverUnlessItHasToStay(bool stays)
    {
        using var field = new FortificationTests.Field();
        Vector3 middle = field.Center;
        field.Match.Services.Cover.SetSpots((9_999, 0), [new CoverSpot(field.Ground(middle + new Vector3(12, 0, 0)), Vector2.Zero, CoverKind.Crater, 1)]);
        EntityId squad = field.Place(Red, middle), unit = Fly(field, Away(field, middle, 700), AircraftLoad.Clusters);
        if (stays) field.Entities.AddComponent(squad, default(StayInPlace));
        Strike(field, [unit], default, middle);
        bool ran = false;
        for (int tick = 0; tick < 40 * Second && field.Entities.GetComponent<AircraftPayload>(unit).Left == 20; tick++)
        {
            field.Run(1);
            ran |= field.Entities.TryGetComponent(squad, out CoverReaction reaction) && reaction.Status is CoverReactionStatus.Moving or CoverReactionStatus.InCover;
        }

        Assert.True(field.Entities.GetComponent<AircraftPayload>(unit).Left < 20);
        Assert.Equal(!stays, ran);
    }

    [Fact]
    public void ABadlyHitAircraftBreaksOffAndKeepsItsLoad()
    {
        using var field = new FortificationTests.Field();
        Vector3 middle = Middle(field);
        EntityId unit = Fly(field, Away(field, middle, 700));
        Strike(field, [unit], default, middle);
        field.Run(2 * Second);
        field.Entities.SetComponent(unit, field.Entities.GetComponent<HealthState>(unit).ApplyDamage(new DamagePayload(Definition.MaximumHealth * .7), out _));
        field.Run(2 * Second);
        Assert.False(field.Entities.HasComponent<FlightMember>(unit));
        field.Run(25 * Second);
        Assert.Equal(4, field.Entities.GetComponent<AircraftPayload>(unit).Left);
    }

    [Fact]
    public void AnAttackWithRocketsSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7717);
        MatchComposition basis = settings.Composition;
        EntityId unit = default;
        Vector3 target = default;
        MatchComposition composition = basis with { Key = "ground-attack-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 middle = (terrain.WorldBounds.Minimum + terrain.WorldBounds.Maximum) / 2;
            terrain.TrySampleHeight(middle.X, middle.Z, out float height);
            target = middle with { Y = height };
            Vector3 place = target + new Vector3(-500, 60, 0);
            unit = factory.Create(content.Units[UnitIds.GroundAttackAircraft], place, Blue);
            entities.SetComponent(unit, AirMovementState.At(place));
            inventories.Add(entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition, Definition.AmmunitionCapacity - inventories.GetQuantity(entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition));
            entities.SetComponent(unit, default(AircraftPayload) with { Wanted = AircraftLoad.Rockets });
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(4, TestContext.Current.CancellationToken);
        SimulationTick now = original.Simulation.CurrentTick;
        original.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [unit], target, now, shape: new MoveShape { Flight = FlightOrderKind.Strike }), now.Next());
        original.Simulation.SubmitCommand(new SetAircraftLoadCommand(Blue, [unit], AircraftLoad.Clusters, now), now.Next());
        for (int tick = 0; tick < 1200 && Of(original).Left == 8; tick++) original.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.InRange(Of(original).Left, 1, 7);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            runtime.Simulation.RunTicks(100, TestContext.Current.CancellationToken);
            Assert.Equal((0, AircraftLoad.Rockets, AircraftLoad.Clusters), (Of(runtime).Left, Of(runtime).Load, Of(runtime).Wanted));
        }

        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());

        AircraftPayload Of(MatchRuntime runtime) => runtime.Simulation.Entities.GetComponent<AircraftPayload>(unit);
    }

    private static void Until(FortificationTests.Field field, int seconds, Func<bool> reached)
    {
        for (int tick = 0; tick < seconds * Second && !reached(); tick++) field.Run(1);
        Assert.True(reached());
    }

    private static double Least(FortificationTests.Field field, EntityId target, int seconds)
    {
        double least = double.PositiveInfinity;
        for (int tick = 0; tick < seconds * Second; tick++)
        {
            field.Run(1);
            least = field.Entities.IsAlive(target) && field.Entities.TryGetComponent(target, out HealthState health) ? Math.Min(least, health.Current) : 0;
        }

        return least;
    }

    private static void Strike(FortificationTests.Field field, EntityId[] units, EntityId target, Vector3 place, float? heading = null)
    {
        var shape = new MoveShape(heading) { Flight = heading.HasValue ? FlightOrderKind.AttackRun : FlightOrderKind.Strike };
        if (target.IsValid) shape = shape with { FlightTarget = target };
        field.Submit(new MoveEntitiesCommand(Blue, units, place, field.Match.Simulation.CurrentTick, shape: shape));
    }

    /// <summary>An aircraft in the air with full tanks and this load.</summary>
    private static EntityId Fly(FortificationTests.Field field, Vector3 place, AircraftLoad load = AircraftLoad.Bombs)
    {
        EntityId unit = field.Unit(UnitIds.GroundAttackAircraft, place, Blue);
        place = field.Ground(place) + new Vector3(0, 50, 0);
        field.Entities.SetComponent(unit, field.Entities.GetComponent<WorldTransform>(unit) with { Position = place });
        field.Entities.SetComponent(unit, AirMovementState.At(place));
        field.Entities.SetComponent(unit, default(AircraftPayload) with { Wanted = load });
        foreach ((InventoryId inventory, ResourceId resource, double capacity) in new[]
            { (field.Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition, Definition.AmmunitionCapacity), (field.Entities.GetComponent<UnitFuelState>(unit).InventoryId, ResourceIds.Fuel, Definition.FuelCapacity) })
            field.Match.Inventories.Add(inventory, resource, capacity - field.Match.Inventories.GetQuantity(inventory, resource));
        field.Run(2);
        return unit;
    }

    /// <summary>Somebody of the own side sees the target.</summary>
    private static void Watch(FortificationTests.Field field, EntityId target)
    {
        EntityId eyes = field.Entities.CreateEntity();
        field.Entities.AddComponent(eyes, new WorldTransform(field.Position(target) + new Vector3(0, 30, 10), Quaternion.Identity, Vector3.One));
        field.Entities.AddComponent(eyes, new VisualSensorState(new((uint)Blue.Value), 100));
        field.Run(2);
    }

    private static Vector3 Middle(FortificationTests.Field field) => ((field.Match.Terrain.WorldBounds.Minimum + field.Match.Terrain.WorldBounds.Maximum) / 2) with { Y = 0 };

    /// <summary>A place at this distance, in the direction where the map has more room.</summary>
    private static Vector3 Away(FortificationTests.Field field, Vector3 place, float meters)
    {
        Vector3 way = (Middle(field) - place) with { Y = 0 };
        return place + (way.Length() > 1 ? Vector3.Normalize(way) : Vector3.UnitZ) * meters;
    }

    private static Vector3 Direction(float heading) => new(MathF.Sin(heading), 0, MathF.Cos(heading));

    private static float Flat(Vector3 way) => new Vector2(way.X, way.Z).Length();
}
