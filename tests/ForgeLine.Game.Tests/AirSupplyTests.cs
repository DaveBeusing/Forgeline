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

public sealed class AirSupplyTests
{
    private const int Second = 20;
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Theory]
    [InlineData(CargoLoad.Ammunition)]
    [InlineData(CargoLoad.Fuel)]
    [InlineData(CargoLoad.Replacements)]
    [InlineData(CargoLoad.Materials)]
    public void ALoadComesFromTheRealStockAndBecomesASupplyPoint(CargoLoad load)
    {
        using var field = new Field();
        Vector3 goal = field.Open(600);
        EntityId unit = field.Helicopter();
        field.Match.Simulation.SubmitCommand(new SetAirCargoCommand(Blue, [unit], AirCargoSetting.Once, 1, field.Now), field.Now.Next());
        ResourceId[] resources = [.. AirSupplyRules.ContentsOf(load).Select(static item => item.Resource)];
        double[] before = [.. resources.Select(field.Stock)];
        field.Deliver([unit], load, goal);
        field.Until(60 * Second, () => field.Entities.HasComponent<SlungLoad>(unit), "loading");
        SlungLoad carried = field.Entities.GetComponent<SlungLoad>(unit);
        Assert.Equal(AirSupplyRules.LoadQuantity, field.Inventories.GetTotalQuantity(carried.InventoryId), 6);
        for (int index = 0; index < resources.Length; index++) Assert.Equal(before[index], field.Stock(resources[index]) + field.Inventories.GetQuantity(carried.InventoryId, resources[index]), 6);
        float fastest = 0;
        field.Until(80 * Second, () => { fastest = MathF.Max(fastest, field.Flight(unit).Velocity.Length()); return field.Crates().Length == 1; }, "delivery");
        Assert.InRange(fastest, 18, AirSupplyRules.LoadedSpeed * 1.35f);
        SupplyCrate crate = field.Entities.GetComponent<SupplyCrate>(field.Crates()[0]);
        Assert.Equal(AirSupplyRules.LoadQuantity, field.Inventories.GetTotalQuantity(crate.InventoryId), 6);
        Assert.InRange(AirSupplyRules.Distance(field.Position(field.Crates()[0]), goal), 0, AirLiftRules.SearchMeters);
        Assert.False(field.Inventories.Contains(carried.InventoryId));
        Assert.Equal(32, field.Entities.GetComponent<AirMovement>(unit).MaximumSpeed);
        field.Until(80 * Second, () => field.Entities.GetComponent<Helicopter>(unit).Step == HelicopterStep.Parked, "way back");
        field.Run(10 * Second);
        Assert.Single(field.Crates());
        Assert.False(field.Entities.HasComponent<LiftOrder>(unit));
    }

    [Fact]
    public void ARouteFliesAgainAndKeepsTheMinimumStock()
    {
        using var field = new Field();
        Vector3 goal = field.Open(500);
        EntityId unit = field.Helicopter();
        field.SetStock(ResourceIds.Steel, 400);
        field.Match.Simulation.SubmitCommand(new SetAirCargoCommand(Blue, [unit], AirCargoSetting.KeepsBack, 100, field.Now), field.Now.Next());
        field.Deliver([unit], CargoLoad.Materials, goal);
        field.Until(400 * Second, () => field.Entities.TryGetComponent(unit, out AirRoute route) && route.Waits == LiftBreak.NoStock, "the route waits");
        // 400 less 3 loads leaves 112, and that is too little above the minimum.
        Assert.Equal(400 - 3 * AirSupplyRules.LoadQuantity, field.Stock(ResourceIds.Steel), 6);
        Assert.Equal(3 * AirSupplyRules.LoadQuantity, Assert.Single(field.Crates().Select(crate => field.Inventories.GetTotalQuantity(field.Entities.GetComponent<SupplyCrate>(crate).InventoryId))), 6);
        field.SetStock(ResourceIds.Steel, 300);
        field.Until(60 * Second, () => field.Entities.HasComponent<SlungLoad>(unit), "it goes on");
        // Another order ends the route, and the load does not get lost.
        field.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [unit], field.Position(unit) + new Vector3(60, 0, 0), field.Now), field.Now.Next());
        field.Run(5);
        Assert.False(field.Entities.HasComponent<AirRoute>(unit));
        Assert.True(field.Entities.HasComponent<SlungLoad>(unit));
        double load = field.Inventories.GetTotalQuantity(field.Entities.GetComponent<SlungLoad>(unit).InventoryId);
        field.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [unit], field.Open(250), field.Now, shape: new() { Transport = TransportOrder.Land }), field.Now.Next());
        field.Until(90 * Second, () => !field.Entities.HasComponent<SlungLoad>(unit), "landing");
        Assert.Equal(300 + 3 * AirSupplyRules.LoadQuantity, field.Stock(ResourceIds.Steel) + field.Crates().Sum(crate => field.Inventories.GetTotalQuantity(field.Entities.GetComponent<SupplyCrate>(crate).InventoryId)), 6);
        Assert.True(load > 0);
    }

    [Fact]
    public void NothingComesFromNowhereWhileLoadsAreLostTakenAndUsed()
    {
        using var field = new Field();
        EntityId[] units = [field.Helicopter(), field.Helicopter(30)];
        double Total() => field.Match.Inventories.CaptureSnapshot().Inventories.Sum(item => field.Inventories.GetQuantity(item.InventoryId, ResourceIds.Steel));
        double before = Total();
        field.Deliver(units, CargoLoad.Materials, field.Open(500));
        double lost = 0;
        for (int tick = 0; tick < 200 * Second; tick++)
        {
            field.Run(1);
            Assert.Equal(before - lost, Total(), 5);
            if (tick == 120 * Second)
            {
                field.Until(60 * Second, () => units.Any(unit => field.Entities.HasComponent<SlungLoad>(unit)), "loaded");
                EntityId shot = units.First(field.Entities.HasComponent<SlungLoad>);
                lost += field.Inventories.GetTotalQuantity(field.Entities.GetComponent<SlungLoad>(shot).InventoryId);
                field.Destroy(shot);
                field.Run(3);
                Assert.False(field.Entities.IsAlive(shot));
            }
        }

        EntityId crate = field.Crates()[0];
        lost += field.Inventories.GetTotalQuantity(field.Entities.GetComponent<SupplyCrate>(crate).InventoryId);
        field.Destroy(crate);
        field.Run(3);
        Assert.False(field.Entities.IsAlive(crate));
        Assert.Equal(before - lost, Total(), 5);
    }

    [Fact]
    public void EnemiesTakeACrateThatNobodyGuardsAndOnlyFireAtItOnOrder()
    {
        using var field = new Field();
        EntityId crate = field.Crate(CargoLoad.Ammunition, field.Open(500));
        Vector3 place = field.Position(crate);
        EntityId guard = field.Unit(UnitIds.RifleSquad, Blue, place + new Vector3(8, 0, 0)), enemy = field.Unit(UnitIds.RifleSquad, Red, place + new Vector3(-8, 0, 0));
        foreach (EntityId squad in new[] { guard, enemy }) field.HoldFire(squad);
        field.Run(8 * Second);
        Assert.Equal(Blue, field.Entities.GetComponent<SupplyCrate>(crate).Owner);
        field.Destroy(guard);
        field.Run(4 * Second);
        Assert.Equal(Blue, field.Entities.GetComponent<SupplyCrate>(crate).Owner);
        field.Run(3 * Second);
        Assert.Equal(Red, field.Entities.GetComponent<SupplyCrate>(crate).Owner);
        Assert.Equal(Red, field.Entities.GetComponent<SupplyProvider>(crate).Owner);
        Assert.Equal(new FactionId(2), field.Entities.GetComponent<Combatant>(crate).Faction);

        // It supplies the new owner now, and the old one leaves it alone until there is an order.
        field.Destroy(enemy);
        EntityId tank = field.Unit(UnitIds.MainBattleTank, Blue, place + new Vector3(60, 0, 0));
        field.Fill(tank, 1);
        field.Run(10 * Second);
        Assert.Equal(SupplyCrate.Health, field.Entities.GetComponent<HealthState>(crate).Current);
        field.Match.Simulation.SubmitCommand(new AttackCommand(Blue, [tank], crate, field.Now), field.Now.Next());
        field.Until(30 * Second, () => !field.Entities.IsAlive(crate), "fire on order");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrucksKeepDrivingWhileACrateOrAHelicopterStandsOnTheGround(bool helicopter)
    {
        using var field = new Field();
        Vector3 start = field.Open(400);
        if (helicopter)
        {
            EntityId unit = field.Helicopter();
            UnitFuelState tank = field.Entities.GetComponent<UnitFuelState>(unit);
            field.Inventories.Remove(tank.InventoryId, ResourceIds.Fuel, field.Inventories.GetQuantity(tank.InventoryId, ResourceIds.Fuel) - .15 * tank.Capacity);
            field.Until(90 * Second, () => field.Entities.GetComponent<Helicopter>(unit).Step == HelicopterStep.Parked, "landing without a pad");
            Assert.Equal(SpatialMobility.Mobile, field.Entities.GetComponent<SpatialPresence>(unit).Metadata.Mobility);
        }
        else field.Crate(CargoLoad.Fuel, field.Open(700));

        // Far away from both, a truck has no reason to wait.
        EntityId truck = field.Unit(UnitIds.CargoTruck, Blue, start);
        field.Run(2);
        field.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [truck], start + new Vector3(0, 0, 80), field.Now), field.Now.Next());
        field.Run(30 * Second);
        Assert.InRange(Vector3.Distance(field.Position(truck), start), 65, 100);
    }

    [Fact]
    public void AnEmptyCrateDisappearsAndFullOnesSupplyTheTroopsAroundThem()
    {
        using var field = new Field();
        EntityId crate = field.Crate(CargoLoad.Ammunition, field.Open(500));
        InventoryId stock = field.Entities.GetComponent<SupplyCrate>(crate).InventoryId;
        EntityId near = field.Unit(UnitIds.RifleSquad, Blue, field.Position(crate) + new Vector3(30, 0, 0)), far = field.Unit(UnitIds.RifleSquad, Blue, field.Position(crate) + new Vector3(80, 0, 0));
        field.Fill(near, 0);
        field.Fill(far, 0);
        field.HoldFire(near);
        field.Run(5);
        Assert.Equal(1, field.Ammunition(near), 3);
        Assert.Equal(0, field.Ammunition(far), 3);
        field.Inventories.Remove(stock, ResourceIds.Ammunition, field.Inventories.GetQuantity(stock, ResourceIds.Ammunition));
        field.Run(3);
        Assert.False(field.Entities.IsAlive(crate));
        Assert.False(field.Inventories.Contains(stock));
    }

    [Fact]
    public void KnownAirDefenceOnTheWayEndsARouteAndSaysWhy()
    {
        foreach (bool pressesOn in new[] { false, true })
        {
            using var field = new Field();
            Vector3 goal = field.Open(900), middle = Vector3.Lerp(field.Position(field.Core), goal, 0.6f);
            EntityId unit = field.Helicopter();
            field.Match.Simulation.SubmitCommand(new SetLiftRiskCommand(Blue, [unit], pressesOn, field.Now), field.Now.Next());
            field.Deliver([unit], CargoLoad.Ammunition, goal);
            field.Run(5 * Second);
            Assert.True(field.Entities.HasComponent<AirRoute>(unit));
            foreach (int side in new[] { -20, 20 }) { EntityId gun = field.Unit(UnitIds.FlakTank, Red, middle + new Vector3(side, 0, 0)); field.Fill(gun, 1); field.HoldFire(gun); }
            EntityId scout = field.Unit(UnitIds.ReconTeam, Blue, middle + new Vector3(0, 0, 60));
            field.HoldFire(scout);
            field.Run(5 * Second);
            Assert.Equal(pressesOn, field.Entities.HasComponent<AirRoute>(unit));
            Assert.Equal(pressesOn ? LiftBreak.None : LiftBreak.AirDefence, field.Entities.GetComponent<AirLifter>(unit).Last);
            if (pressesOn) continue;
            field.Until(60 * Second, () => field.Entities.GetComponent<Helicopter>(unit).Step == HelicopterStep.Parked, "way home");
            Assert.False(field.Entities.HasComponent<SlungLoad>(unit));
        }
    }

    [Fact]
    public void SteelInACratePaysForFieldDefencesNextToIt()
    {
        using var field = new Field();
        EntityId crate = field.Crate(CargoLoad.Materials, field.Open(500));
        InventoryId stock = field.Entities.GetComponent<SupplyCrate>(crate).InventoryId;
        double core = field.Stock(ResourceIds.Steel), held = field.Inventories.GetQuantity(stock, ResourceIds.Steel);
        BuildingDefinition wall = field.Match.Services.BuildingDefinitions[BuildingIds.BarrierWall];
        double cost = wall.Costs.Single(static item => item.ResourceId == ResourceIds.Steel).Quantity;
        field.Unit(UnitIds.CombatEngineer, Blue, field.Position(crate) + new Vector3(0, 0, 14));
        field.Run(1);
        bool built = false;
        for (int x = 8; x < 50 && !built; x += 4)
        {
            Vector3 place = ConstructionGrid.Snap(field.Ground(field.Position(crate) + new Vector3(x, 0, 0)), wall, BuildingOrientation.North);
            if (!field.Match.Services.BuildingPlacement.Evaluate(field.Entities, Blue, wall.Id, place, BuildingOrientation.North, playerGrid: true).IsValid) continue;
            field.Match.Simulation.SubmitCommand(new BuildCommand(Blue, wall.Id, place, BuildingOrientation.North, field.Core, field.Now, playerGrid: true), field.Now.Next());
            built = true;
        }

        Assert.True(built);
        field.Run(3);
        Assert.Equal(core, field.Stock(ResourceIds.Steel), 6);
        Assert.Equal(held - cost, field.Inventories.GetAvailableQuantity(stock, ResourceIds.Steel), 6);
    }

    [Fact]
    public void TwoHelicoptersKeepACompanyBehindABrokenBridgeInTheFight()
    {
        foreach (bool supplied in new[] { true, false })
        {
            using var field = new Field();
            Vector3 goal = field.Open(900), front = new(0, 0, 40);
            field.Pad();
            EntityId[] units = [field.Helicopter(), field.Helicopter(30)];
            UnitId[] kinds = [UnitIds.RifleSquad, UnitIds.RifleSquad, UnitIds.RifleSquad, UnitIds.RifleSquad, UnitIds.MachineGunTeam, UnitIds.MachineGunTeam, UnitIds.AntiTankTeam, UnitIds.AntiTankTeam];
            EntityId[] company = [.. kinds.Select((kind, index) => field.Unit(kind, Blue, goal + front + new Vector3(index * 7 - 24, 0, 0)))];
            foreach (EntityId squad in company) field.Fill(squad, 1);
            if (supplied)
            {
                field.Deliver(units, CargoLoad.Ammunition, goal);
                field.Until(150 * Second, () => field.Crates().Length > 0, "first load");
            }

            double used = 0, lowest = 1, least = 1;
            double[] last = [.. company.Select(field.Ammunition)], capacity = [.. company.Select(squad => field.Entities.GetComponent<AmmunitionState>(squad).Capacity)];
            for (int tick = 0; tick < 600 * Second; tick++)
            {
                // A new attack every minute. Nobody gets through on the ground to the company, and it cannot leave either.
                if (tick % (60 * Second) == 0)
                {
                    EntityId[] wave = [.. Enumerable.Range(0, 4).Select(index => field.Unit(index == 0 ? UnitIds.LightTank : UnitIds.RifleSquad, Red, goal + front + new Vector3(index * 14 - 21, 0, 230)))];
                    foreach (EntityId enemy in wave) field.Fill(enemy, 1);
                    field.Match.Simulation.SubmitCommand(new AttackMoveCommand(Red, wave, goal, field.Now), field.Now.Next());
                }

                for (int index = 0; index < company.Length; index++)
                {
                    field.Entities.SetComponent(company[index], HealthState.Full(field.Entities.GetComponent<HealthState>(company[index]).Maximum));
                    if (AirSupplyRules.Distance(field.Position(company[index]), goal + front) > 30) field.Entities.SetComponent(company[index], field.Entities.GetComponent<WorldTransform>(company[index]) with { Position = field.Ground(goal + front + new Vector3(index * 7 - 24, 0, 0)) });
                }

                field.Run(1);
                double held = 0;
                for (int index = 0; index < company.Length; index++)
                {
                    double now = field.Ammunition(company[index]);
                    if (now < last[index]) used += (last[index] - now) * capacity[index];
                    last[index] = now;
                    held += now * capacity[index];
                }

                (lowest, least) = (Math.Min(lowest, held / capacity.Sum()), Math.Min(least, last.Min()));
            }

            double left = field.Crates().Sum(crate => field.Inventories.GetTotalQuantity(field.Entities.GetComponent<SupplyCrate>(crate).InventoryId));
            TestContext.Current.TestOutputHelper!.WriteLine($"supplied {supplied}: used {used:0}, company at least {lowest:P0}, worst squad {least:P0}, {left:0} left, helicopters {units.Count(field.Entities.IsAlive)}, routes {string.Join(' ', units.Where(field.Entities.IsAlive).Select(unit => field.Entities.TryGetComponent(unit, out AirRoute route) ? route.Waits : LiftBreak.Fuel))}");
            if (supplied) Assert.True(lowest > 0.4, $"{lowest:P0}");
            else Assert.True(lowest < 0.4, $"{lowest:P0}");
            if (supplied) Assert.All(units, unit => Assert.True(field.Entities.HasComponent<AirRoute>(unit)));
        }
    }

    [Fact]
    public void AMatchWithRoutesSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7713);
        MatchComposition basis = settings.Composition;
        EntityId unit = default;
        MatchComposition composition = basis with { Key = "supply-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player == Blue) unit = factory.Create(content.Units[UnitIds.TransportHelicopter], entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 40), Blue);
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        CancellationToken token = TestContext.Current.CancellationToken;
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, token);
        original.Simulation.RunTicks(5, token);
        EntityRegistry all = original.Simulation.Entities;
        original.Simulation.SubmitCommand(new SetAirCargoCommand(Blue, [unit], AirCargoSetting.KeepsBack, 200, original.Simulation.CurrentTick), original.Simulation.CurrentTick.Next());
        original.Simulation.SubmitCommand(new SetAirCargoCommand(Blue, [unit], AirCargoSetting.Priority, 1, original.Simulation.CurrentTick), original.Simulation.CurrentTick.Next());
        original.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [unit], all.GetComponent<WorldTransform>(unit).Position + new Vector3(250, 0, 0), original.Simulation.CurrentTick,
            shape: new() { Transport = TransportOrder.Deliver, Load = CargoLoad.Materials }), original.Simulation.CurrentTick.Next());
        var seen = new HashSet<LiftStage>();
        for (int tick = 0; tick < 150 * Second && seen.Count < 5; tick++)
        {
            original.Simulation.RunTicks(1, token);
            if (!all.TryGetComponent(unit, out LiftOrder order) || !seen.Add(order.Stage)) continue;
            var save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
            using var restored = MatchPersistenceService.Restore(save, Resolve);
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
            Assert.Equal(order, restored.Simulation.Entities.GetComponent<LiftOrder>(unit));
            Assert.Equal((true, 200), (restored.Simulation.Entities.GetComponent<AirLifter>(unit).HasPriority, restored.Simulation.Entities.GetComponent<AirLifter>(unit).KeepsBack));
            original.Simulation.RunTicks(20, token);
            restored.Simulation.RunTicks(20, token);
            Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        }

        Assert.Equal(5, seen.Count);
    }

    [Theory]
    [InlineData(-100, 100, 50, 100)]
    [InlineData(-100, 0, 50, 50)]
    [InlineData(-20, 20, 50, 40)]
    [InlineData(-100, -60, 50, 0)]
    public void TheWayInRangeIsTheChordOfTheCircle(float from, float to, float range, float expected) =>
        Assert.Equal(expected, AirLiftSystem.Inside(new(from, 0, 0), new(to, 30, 0), Vector3.Zero, range), 3);

    internal sealed class Field : IDisposable
    {
        private int _next;

        internal Field()
        {
            Match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 7713) with
                { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
            Run(2);
            foreach (EntityId core in Entities.Query<CommandFacility, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
                if (Entities.GetComponent<ControllableEntity>(core).Owner == Blue) Core = core;
            foreach (ResourceId resource in new[] { ResourceIds.Ammunition, ResourceIds.Fuel, ResourceIds.Steel, ResourceIds.Electronics }) SetStock(resource, 1000);
        }

        internal MatchRuntime Match { get; }
        internal EntityId Core { get; }
        internal EntityRegistry Entities => Match.Simulation.Entities;
        internal InventoryStore Inventories => Match.Inventories;
        internal SimulationTick Now => Match.Simulation.CurrentTick;
        private InventoryId CoreStock => Entities.GetComponent<InventoryStorage>(Core).InventoryId;
        public void Dispose() => Match.Dispose();
        internal void Run(int ticks) => Match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        internal Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        internal AirMovementState Flight(EntityId unit) => Entities.GetComponent<AirMovementState>(unit);
        internal double Stock(ResourceId resource) => Inventories.GetQuantity(CoreStock, resource);

        internal void SetStock(ResourceId resource, double quantity)
        {
            double now = Inventories.GetAvailableQuantity(CoreStock, resource);
            if (now > quantity) Inventories.Remove(CoreStock, resource, now - quantity);
            else if (now < quantity) Assert.True(Inventories.Add(CoreStock, resource, quantity - now).Succeeded, $"{resource} {now} {Inventories.GetRemainingCapacity(CoreStock)}");
        }

        internal Vector3 Ground(Vector3 place)
        {
            Assert.True(Match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            return place;
        }

        /// <summary>Open ground at this distance from the core.</summary>
        internal Vector3 Open(float distance)
        {
            NavigationGrid grid = Match.Services.Navigation.World.Grid;
            NavigationCapabilities heavy = NavigationCapabilities.For(NavigationMovementClass.Tracked);
            Vector3 center = Position(Core);
            for (int step = 0; step < 360; step++)
            {
                (float x, float z) = MathF.SinCos(step * MathF.Tau / 360);
                Vector3 place = center + new Vector3(x, 0, z) * distance;
                AxisAlignedBounds map = Match.Terrain.WorldBounds;
                if (place.X < map.Minimum.X + 150 || place.X > map.Maximum.X - 150 || place.Z < map.Minimum.Z + 150 || place.Z > map.Maximum.Z - 150) continue;
                bool free = true;
                for (int dx = -30; dx <= 30 && free; dx += 10)
                for (int dz = -30; dz <= 120 && free; dz += 10) free = grid.IsOpenGround(place + new Vector3(dx, 0, dz), heavy);
                if (free && Match.Services.LiftPlaces.IsFree(Entities, LiftTask.Deliver, Ground(place), 9, [], EntityId.Invalid)) return Ground(place);
            }

            throw new InvalidOperationException("No open ground.");
        }

        internal EntityId Unit(UnitId kind, PlayerId owner, Vector3 place) => Match.UnitFactory.Create(Match.Services.UnitDefinitions[kind], Ground(place), owner);

        internal EntityId Helicopter(int offset = 0)
        {
            Vector3 place = Position(Core) + new Vector3(70 + offset, 0, 50 + _next++);
            Assert.True(Match.Services.LiftPlaces.TryFind(Entities, LiftTask.Land, Ground(place), 9, [], EntityId.Invalid, out place));
            EntityId unit = Unit(UnitIds.TransportHelicopter, Blue, place);
            InventoryId fuel = Entities.GetComponent<UnitFuelState>(unit).InventoryId;
            Inventories.Add(fuel, ResourceIds.Fuel, Inventories.GetAddableQuantity(fuel, ResourceIds.Fuel, 1000));
            Run(1);
            return unit;
        }

        internal EntityId Pad()
        {
            InventoryId stock = Inventories.CreateInventory(new InventorySpecification(100_000));
            foreach (ResourceId resource in new[] { ResourceIds.Fuel, ResourceIds.Ammunition }) Inventories.Add(stock, resource, 20_000);
            Vector3 place = Position(Core) + new Vector3(-60, 0, 90);
            Assert.True(Match.Services.LiftPlaces.TryFind(Entities, LiftTask.Land, Ground(place), 14, [], EntityId.Invalid, out place));
            EntityId pad = Entities.CreateEntity();
            Entities.AddComponent(pad, new WorldTransform(place + new Vector3(0, 2.5f, 0), Quaternion.Identity, new(26, 5, 26)));
            Entities.AddComponent(pad, new SpatialPresence(new(13, 2.5f, 13), new SpatialEntryMetadata(Blue.Value, (ulong)ControllableEntityCategory.Building, SpatialMobility.Static)));
            Entities.AddComponent(pad, new Helipad(stock, Blue, EntityId.Invalid));
            Entities.AddComponent(pad, HealthState.Full(800));
            return pad;
        }

        internal EntityId Crate(CargoLoad load, Vector3 place)
        {
            InventoryId stock = Inventories.CreateInventory(new InventorySpecification(1000));
            foreach ((ResourceId resource, double share) in AirSupplyRules.ContentsOf(load)) Inventories.Add(stock, resource, share * AirSupplyRules.LoadQuantity);
            AirSupplyRules.Unpack(Entities, Inventories, stock, Blue, place);
            Inventories.DestroyInventory(stock);
            Run(1);
            return Crates()[^1];
        }

        internal EntityId[] Crates()
        {
            var crates = new List<EntityId>();
            foreach (EntityId crate in Entities.Query<SupplyCrate>(QueryIterationOrder.StableByEntityIndex)) crates.Add(crate);
            return [.. crates];
        }

        internal double Ammunition(EntityId unit)
        {
            AmmunitionState state = Entities.GetComponent<AmmunitionState>(unit);
            return Inventories.GetQuantity(state.InventoryId, ResourceIds.Ammunition) / state.Capacity;
        }

        internal void Fill(EntityId unit, double share)
        {
            AmmunitionState state = Entities.GetComponent<AmmunitionState>(unit);
            Inventories.Remove(state.InventoryId, ResourceIds.Ammunition, Inventories.GetQuantity(state.InventoryId, ResourceIds.Ammunition));
            if (share > 0) Inventories.Add(state.InventoryId, ResourceIds.Ammunition, share * state.Capacity);
        }

        internal void HoldFire(EntityId unit) => Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));

        internal void Destroy(EntityId target) => Match.Services.CombatRuntime.QueueDamage(EntityId.Invalid, target, EntityId.Invalid, default, Position(target), -Vector3.UnitY, new DamagePayload(100_000));

        internal void Deliver(EntityId[] units, CargoLoad load, Vector3 goal) =>
            Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, units, goal, Now, shape: new() { Transport = TransportOrder.Deliver, Load = load }), Now.Next());

        internal void Until(int ticks, Func<bool> done, string what)
        {
            for (int tick = 0; tick < ticks && !done(); tick++) Run(1);
            Assert.True(done(), $"{what}: " + string.Join('\n', Units().Select(unit => $"{Position(unit)} {Flight(unit).Status} {Entities.GetComponent<Helicopter>(unit)} {Entities.GetComponent<AirLifter>(unit)} {(Entities.TryGetComponent(unit, out LiftOrder order) ? order : null)} {(Entities.TryGetComponent(unit, out AirRoute route) ? route : null)}")));
        }

        private List<EntityId> Units()
        {
            var units = new List<EntityId>();
            foreach (EntityId unit in Entities.Query<AirLifter>(QueryIterationOrder.StableByEntityIndex)) units.Add(unit);
            return units;
        }
    }
}
