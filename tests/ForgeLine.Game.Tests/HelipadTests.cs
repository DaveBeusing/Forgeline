using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class HelipadTests
{
    private const int Second = 20;
    private static readonly PlayerId Blue = new(1);
    private static readonly Vector3 Base = new(1000, 0, 1000);

    /// <summary>It exists only here until the first real helicopter flies.</summary>
    internal static readonly UnitDefinition TestHelicopter = DirectorateContent.CreateUnitCatalog()[UnitIds.ScoutVehicle] with
    {
        Id = new UnitId(900),
        Key = "directorate.unit.test_helicopter",
        DisplayName = "Test Helicopter",
        RequiredProductionCapability = UnitProductionCapability.Air,
        RequiredTechnologyCapability = TechnologyCapabilityIds.RotorFlight,
        ProductionTicks = 40,
        Costs = [new(ResourceIds.Steel, 50), new(ResourceIds.Fuel, 20), new(ResourceIds.Ammunition, 10)],
        Flight = new AirMovement(32, 0, 7, 1.4f, 9, 6, 20, 45, 110, 0.5),
        VisualScale = new(3, 4, 12),
        Roles = UnitRole.Helicopter,
        TargetClass = TargetClass.Helicopter,
        FuelCapacity = 100,
        FuelConsumptionPerMeter = 0,
        AmmunitionCapacity = 40,
        InitialFuelFraction = 0.1,
        InitialAmmunitionFraction = 0.1,
        SmokeCharges = 0,
        RadarDetectionRangeMeters = 0,
        RadarIdentificationRangeMeters = 0
    };

    [Fact]
    public void ItReturnsInTimeFillsUpAndLeavesWithTheNextOrder()
    {
        var field = new Airfield();
        EntityId pad = field.Pad(Base), unit = field.Fly(Base + new Vector3(500, 0, 0), fuel: 70);
        field.Move(unit, Base + new Vector3(900, 0, 0));
        var steps = new List<HelicopterStep>();
        for (int tick = 0; tick < 240 * Second && (steps.Count == 0 || steps[^1] != HelicopterStep.Ready); tick++)
        {
            field.Run(1);
            HelicopterStep step = field.State(unit).Step;
            if (steps.Count == 0 || steps[^1] != step) steps.Add(step);
            Assert.NotEqual(FlightStatus.Sinking, field.Flight(unit).Status);
        }

        Assert.Equal([HelicopterStep.Free, HelicopterStep.Queued, HelicopterStep.Inbound, HelicopterStep.Landing, HelicopterStep.Service, HelicopterStep.Ready], steps);
        Assert.Equal(100.0, field.Fuel(unit), 6);
        Assert.Equal(40.0, field.Ammunition(unit), 6);
        Assert.Equal(unit, field.Occupant(pad));
        Assert.InRange(Vector2.Distance(Flat(field.Position(unit)), Flat(Base)), 0, 1.5f);
        Assert.Equal(Helipad.DeckMeters + 2, field.Position(unit).Y, 2);
        // The engine is off.
        field.Run(30 * Second);
        Assert.Equal(100.0, field.Fuel(unit), 6);

        field.Move(unit, Base + new Vector3(0, 0, 400));
        field.Run(30 * Second);
        Assert.Equal(HelicopterStep.Free, field.State(unit).Step);
        Assert.False(field.Occupant(pad).IsValid);
        Assert.InRange(Vector2.Distance(Flat(field.Position(unit)), Flat(Base + new Vector3(0, 0, 400))), 0, 5);
    }

    [Fact]
    public void EightShareTwoPadsForTwentyMinutes()
    {
        var field = new Airfield();
        EntityId[] pads = [field.Pad(Base), field.Pad(Base + new Vector3(60, 0, 0))];
        EntityId[] units = [.. Enumerable.Range(0, 8).Select(index => field.Fly(Base + new Vector3(index * 40, 0, 300), fuel: 100))];
        var visits = new int[units.Length];
        var longest = new int[units.Length];
        var waits = new int[units.Length];
        var held = new Dictionary<EntityId, (EntityId Guest, int Ticks)>();
        for (int tick = 0; tick < 20 * 60 * Second; tick++)
        {
            for (int index = 0; index < units.Length; index++)
            {
                EntityId unit = units[index];
                Helicopter state = field.State(unit);
                // Whoever is ready gets work at once.
                if (state.Step == HelicopterStep.Ready || state is { Step: HelicopterStep.Parked, WantsService: false } || tick == 0)
                {
                    visits[index]++;
                    field.Move(unit, Base + new Vector3(600 + index * 60, 0, tick / Second % 7 * 100));
                }

                waits[index] = state.WantsService ? waits[index] + 1 : 0;
                longest[index] = Math.Max(longest[index], waits[index]);
                Assert.NotEqual(FlightStatus.Sinking, field.Flight(unit).Status);
            }

            field.Run(1);
            foreach (EntityId pad in pads)
            {
                EntityId guest = field.Occupant(pad);
                if (guest.IsValid) Assert.Equal(pad, field.State(guest).Pad);
                (EntityId before, int ticks) = held.GetValueOrDefault(pad);
                held[pad] = (guest, guest == before ? ticks + 1 : 0);
                Assert.True(!guest.IsValid || held[pad].Ticks < 90 * Second, $"{guest} blocks a pad.");
            }
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"visits {string.Join(' ', visits)}, longest wait {string.Join(' ', longest.Select(ticks => ticks / Second))} s");
        Assert.All(visits, count => Assert.InRange(count, 4, 100));
        Assert.All(longest, ticks => Assert.InRange(ticks, 0, 240 * Second));
    }

    [Fact]
    public void ADestroyedPadDamagesItsGuestAndTheOthersFindAnotherOne()
    {
        var field = new Airfield();
        EntityId pad = field.Pad(Base), second = field.Pad(Base + new Vector3(700, 0, 0));
        EntityId guest = field.Fly(Base, fuel: 40), waiting = field.Fly(Base + new Vector3(80, 0, 0), fuel: 90);
        field.Serve(guest);
        while (!field.State(guest).IsOnGround) field.Run(1);
        Assert.Equal(HelicopterStep.Service, field.State(guest).Step);
        EntityId other = field.Fly(Base + new Vector3(650, 0, 0), fuel: 30);
        field.Serve(other);
        field.Run(2 * Second);
        field.Serve(waiting);
        field.Run(1);
        Assert.Equal((HelicopterStep.Queued, HelicopterWait.Pad), (field.State(waiting).Step, field.State(waiting).Wait));

        double health = field.Health(guest);
        field.Destroy(pad);
        field.Run(3);
        Assert.False(field.Entities.IsAlive(pad));
        Assert.Equal(health - TestHelicopter.MaximumHealth * HelicopterRules.CollapseDamage, field.Health(guest), 3);
        field.Run(120 * Second);
        Assert.All((EntityId[])[guest, waiting, other], unit =>
        {
            Assert.True(field.Fuel(unit) > 90, $"{field.State(unit)}");
            Assert.True(field.State(unit).IsOnGround);
        });

        field.Destroy(second);
        field.Run(60 * Second);
        Assert.All((EntityId[])[guest, waiting, other], unit =>
        {
            if (!field.Entities.IsAlive(unit)) return;
            Assert.Equal(HelicopterStep.Parked, field.State(unit).Step);
            Assert.Equal(FlightStatus.Down, field.Flight(unit).Status);
        });
        field.Move(waiting, Base + new Vector3(0, 0, 500));
        field.Run(40 * Second);
        Assert.InRange(Vector2.Distance(Flat(field.Position(waiting)), Flat(Base + new Vector3(0, 0, 500))), 0, 5);
    }

    [Theory]
    [InlineData(false, true, HelicopterWait.Fuel)]
    [InlineData(true, false, HelicopterWait.Power)]
    public void NothingTakesOffWithoutFuelOrPower(bool fuel, bool power, HelicopterWait reason)
    {
        var field = new Airfield();
        EntityId pad = field.Pad(Base, fuel: fuel ? 500 : 0, power: power);
        EntityId unit = field.Fly(Base + new Vector3(30, 0, 0), fuel: 25);
        field.Serve(unit);
        field.Run(40 * Second);
        field.Move(unit, Base + new Vector3(0, 0, 400));
        field.Run(20 * Second);
        Assert.Equal((HelicopterStep.Service, reason), (field.State(unit).Step, field.State(unit).Wait));
        Assert.Equal(FlightStatus.Down, field.Flight(unit).Status);
        Assert.True(field.Entities.HasComponent<MovementOrder>(unit));

        if (!fuel) field.Stock(pad, ResourceIds.Fuel, 300);
        else field.Power(pad);
        field.Run(40 * Second);
        Assert.Equal((HelicopterStep.Free, HelicopterWait.None), (field.State(unit).Step, field.State(unit).Wait));
        Assert.InRange(Vector2.Distance(Flat(field.Position(unit)), Flat(Base + new Vector3(0, 0, 400))), 0, 5);
    }

    [Fact]
    public void FuelAndAmmunitionComeFromTheStockOfThePad()
    {
        var field = new Airfield();
        EntityId pad = field.Pad(Base, fuel: 200, ammunition: 100);
        EntityId unit = field.Fly(Base + new Vector3(30, 0, 0), fuel: 30, ammunition: 2);
        // Little ammunition is reason enough to turn back.
        field.Run(60 * Second);
        Assert.Equal(HelicopterStep.Ready, field.State(unit).Step);
        InventoryId stock = field.Entities.GetComponent<Helipad>(pad).InventoryId;
        Assert.InRange(field.Inventories.GetQuantity(stock, ResourceIds.Fuel), 100, 130);
        Assert.Equal(62, field.Inventories.GetQuantity(stock, ResourceIds.Ammunition), 6);
    }

    [Fact]
    public void ANewHelicopterFillsUpOnTheDeckAndMakesRoomForTheNextOne()
    {
        var field = new Airfield();
        EntityId pad = field.Pad(Base, factory: true);
        field.Produce(pad, 3);
        field.Run(3 * Second);
        EntityId first = Assert.Single(field.Units());
        Assert.Equal((HelicopterStep.Service, FlightStatus.Down), (field.State(first).Step, field.Flight(first).Status));
        Assert.True(field.Fuel(first) < 20);
        field.Run(100 * Second);
        EntityId[] units = field.Units();
        Assert.Equal(3, units.Length);
        Assert.All(units, unit => Assert.True(field.Fuel(unit) > 85 && field.Ammunition(unit) > 39.99));
        Assert.Equal(2, units.Count(unit => field.State(unit).Step == HelicopterStep.Parked));
        for (int a = 0; a < units.Length; a++)
        for (int b = 0; b < a; b++)
            Assert.True(Vector2.Distance(Flat(field.Position(units[a])), Flat(field.Position(units[b]))) >= 14);
    }

    [Fact]
    public void WithoutAPadItLandsBeforeTheTankIsEmptyAndATruckCanFillIt()
    {
        var field = new Airfield();
        EntityId unit = field.Fly(Base, fuel: 30);
        field.Run(60 * Second);
        Assert.Equal((HelicopterStep.Parked, HelicopterWait.NoPad), (field.State(unit).Step, field.State(unit).Wait));
        Assert.True(field.Fuel(unit) > 1);
        Assert.Equal(2, field.Position(unit).Y, 2);
        Assert.Equal(SpatialMobility.Mobile, field.Entities.GetComponent<SpatialPresence>(unit).Metadata.Mobility);

        field.Provider(field.Position(unit), 200);
        field.Run(5 * Second);
        Assert.Equal(100.0, field.Fuel(unit));
        field.Move(unit, Base + new Vector3(300, 0, 0));
        field.Run(30 * Second);
        Assert.Equal(SpatialMobility.Airborne, field.Entities.GetComponent<SpatialPresence>(unit).Metadata.Mobility);
        Assert.InRange(Vector2.Distance(Flat(field.Position(unit)), Flat(Base + new Vector3(300, 0, 0))), 0, 5);
    }

    [Fact]
    public void ItNeverLandsOnSlopesObstaclesOrLoadingLanes()
    {
        var field = new Airfield((x, _) => x < 900 ? (900 - x) * 0.4f : 0);
        Vector3 edge = new(860, 0, 1000);
        field.Block(new Vector3(930, 0, 1000), new Vector3(20, 5, 60));
        Assert.True(field.Ground.TryFind(field.Entities, edge, 9, 300, [], EntityId.Invalid, out Vector3 place));
        Assert.True(place.X >= 899);
        Assert.False(MathF.Abs(place.X - 930) < 29 && MathF.Abs(place.Z - 1000) < 69);
        Assert.True(field.Ground.TryFind(field.Entities, edge, 9, 300, [place], EntityId.Invalid, out Vector3 second));
        Assert.True(Vector3.Distance(place, second) >= 18);
        Assert.False(field.Ground.IsFree(field.Entities, new(2, 0, 1000), 9, [], EntityId.Invalid));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(300)]
    [InlineData(700)]
    public void TheSameOrdersGiveTheSameFlightInEveryStep(int ticks)
    {
        // A saved match keeps only the orders.
        Vector3[] ends = [.. Enumerable.Range(0, 2).Select(_ =>
        {
            var field = new Airfield();
            field.Pad(Base);
            EntityId[] units = [field.Fly(Base + new Vector3(200, 0, 0), 60), field.Fly(Base + new Vector3(260, 0, 30), 60)];
            field.Run(ticks);
            foreach (EntityId unit in units) field.Serve(unit);
            field.Run(ticks);
            field.Move(units[0], Base + new Vector3(-300, 0, 0));
            field.Run(ticks);
            return field.Position(units[0]) + field.Position(units[1]);
        })];
        Assert.Equal(ends[0], ends[1]);
    }

    [Fact]
    public void ThePadNeedsResearchAndIsFilledByTrucks()
    {
        using var field = new FortificationTests.Field();
        BuildingDefinitionCatalog buildings = field.Match.Services.BuildingDefinitions;
        BuildingDefinition main = buildings[BuildingIds.Helipad], forward = buildings[BuildingIds.FieldHelipad];
        Assert.Equal((260.0, 110.0, 25.0), (main.Costs[0].Quantity, main.Costs[1].Quantity, main.PowerDemand));
        Assert.All(forward.Costs, (cost, index) => Assert.Equal(main.Costs[index].Quantity / 2, cost.Quantity));
        Assert.Equal(TechnologyIds.RotorFlight, field.Match.Services.TechnologyDefinitions.Definitions.Single(item => item.Unlocks.Contains(main.RequiredTechnologyCapability)).Id);

        BuildingPlacementResult Try() => field.Match.Services.BuildingPlacement.Evaluate(field.Entities, Blue, BuildingIds.FieldHelipad,
            ConstructionGrid.Snap(field.Center, forward, BuildingOrientation.North), BuildingOrientation.North, playerGrid: true);
        Assert.Equal(BuildingPlacementFailureReason.TechnologyRequired, Try().Failure);
        field.Entities.AddComponent(field.Entities.CreateEntity(), new TechnologyCapabilityUnlock(Blue, TechnologyCapabilityIds.RotorFlight, TechnologyIds.RotorFlight, field.Match.Simulation.CurrentTick));
        // Troops nearby are enough, like for an aid station.
        Assert.Equal(BuildingPlacementFailureReason.None, Try().Failure);
        // Trucks of the base bring fuel, ammunition and steel for repairs.
        Vector3 home = field.Position(field.Match.GetBase(Blue).CommandCore);
        EntityId[] pads = [.. new[] { BuildingIds.Helipad, BuildingIds.FieldHelipad }.Select((id, index) => field.Build(id, FindPlace(field, id, home, 5 + index * 5)))];
        double Fuel(EntityId pad) => field.Match.Inventories.GetQuantity(field.Entities.GetComponent<InventoryStorage>(pad).InventoryId, ResourceIds.Fuel);
        for (int step = 0; step < 24 && pads.Any(pad => Fuel(pad) <= 0); step++) field.Run(20 * Second);
        Assert.All(pads, pad => Assert.True(Fuel(pad) > 0));
    }

    private static Vector3 FindPlace(FortificationTests.Field field, BuildingId id, Vector3 home, int ring)
    {
        BuildingDefinition definition = field.Match.Services.BuildingDefinitions[id];
        for (; ring < 24; ring++)
        for (int step = 0; step < 16; step++)
        {
            (float x, float z) = MathF.SinCos(step * MathF.PI / 8);
            Vector3 place = ConstructionGrid.Snap(field.Ground(home + new Vector3(x, 0, z) * (ring * 12)), definition, BuildingOrientation.North);
            if (field.Match.Services.BuildingPlacement.Evaluate(field.Entities, Blue, id, place, BuildingOrientation.North, playerGrid: true).IsValid) return place;
        }

        throw new InvalidOperationException("The base has no room.");
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);

    internal sealed class Airfield
    {
        private readonly UnitFactory _factory;

        internal Airfield(Func<float, float, float>? height = null)
        {
            var terrain = new Terrain(height ?? ((_, _) => 0));
            var index = new SpatialGridIndex();
            Ground = new LandingGround(terrain, index);
            WeaponCatalog weapons = DirectorateContent.CreateWeaponCatalog();
            var units = new UnitDefinitionCatalog([.. DirectorateContent.CreateUnitCatalog().Definitions, TestHelicopter]);
            _factory = new UnitFactory(Entities, Inventories, new CargoTransportSystem(new LogisticsNetwork(), Inventories), terrain);
            Simulation.RegisterSystem(new HelipadSystem(Inventories, Runtime, Ground));
            Simulation.RegisterSystem(new AirMovementSystem(terrain, Inventories));
            Simulation.RegisterSystem(new SpatialIndexSystem(new SpatialIndexSynchronizer(index)));
            Simulation.RegisterSystem(new CombatDamageResolutionSystem(Runtime, weapons, DirectorateContent.CreateArmorCatalog(), spatialIndex: index));
            Simulation.RegisterSystem(new BattlefieldSupplySystem(Inventories));
            Simulation.RegisterSystem(new PowerNetworkSystem());
            Simulation.RegisterSystem(new RepairRecoverySystem(Inventories));
            Simulation.RegisterSystem(new UnitProductionSystem(units, Inventories, _factory));
            Simulation.RegisterSystem(new CombatEntityLifecycleSystem(Runtime, index));
            Entities.AddComponent(Entities.CreateEntity(), new TechnologyCapabilityUnlock(Blue, TechnologyCapabilityIds.RotorFlight, TechnologyIds.RotorFlight, Now));
        }

        internal LandingGround Ground { get; }
        internal InventoryStore Inventories { get; } = new();
        internal CombatRuntime Runtime { get; } = new();
        internal SimulationCoordinator Simulation { get; } = new(ticksPerSecond: Second);
        internal EntityRegistry Entities => Simulation.Entities;
        internal SimulationTick Now => Simulation.CurrentTick;

        internal EntityId Pad(Vector3 place, double fuel = 20_000, double ammunition = 20_000, bool power = true, bool factory = false)
        {
            InventoryId stock = Inventories.CreateInventory(new InventorySpecification(100_000));
            if (fuel > 0) Inventories.Add(stock, ResourceIds.Fuel, fuel);
            Inventories.Add(stock, ResourceIds.Ammunition, ammunition);
            Inventories.Add(stock, ResourceIds.Steel, 1000);
            EntityId pad = Entities.CreateEntity();
            Entities.AddComponent(pad, new WorldTransform(place + new Vector3(0, 2.5f, 0), Quaternion.Identity, new(26, 5, 26)));
            Entities.AddComponent(pad, new SpatialPresence(new(13, 2.5f, 13), new SpatialEntryMetadata(Blue.Value, (ulong)ControllableEntityCategory.Building, SpatialMobility.Static)));
            Entities.AddComponent(pad, new ControllableEntity(Blue, ControllableEntityCategory.Building));
            Entities.AddComponent(pad, new Helipad(stock, Blue, EntityId.Invalid));
            Entities.AddComponent(pad, new RepairProvider(stock, Blue, 8, 1, ResourceIds.Steel, 0.2));
            Entities.AddComponent(pad, HealthState.Full(800));
            Entities.AddComponent(pad, new PowerConsumer(25, PowerPriority.Industrial));
            if (factory) Entities.AddComponent(pad, new UnitProductionFacility(stock, UnitProductionCapability.Air, Blue, default, Now));
            Entities.AddComponent(pad, new PowerNetworkMembership(new PowerNetworkId(pad.Index + 1)));
            if (power) Power(pad);
            Run(1);
            return pad;
        }

        internal void Power(EntityId pad) => Entities.AddComponent(pad, new PowerGenerator(25));
        internal void Stock(EntityId pad, ResourceId resource, double quantity) => Assert.True(Inventories.Add(Entities.GetComponent<Helipad>(pad).InventoryId, resource, quantity).Succeeded);
        internal void Provider(Vector3 place, double fuel)
        {
            InventoryId stock = Inventories.CreateInventory(new InventorySpecification(1000));
            Inventories.Add(stock, ResourceIds.Fuel, fuel);
            Inventories.Add(stock, ResourceIds.Ammunition, fuel);
            EntityId truck = Entities.CreateEntity();
            Entities.AddComponent(truck, new WorldTransform(place + new Vector3(10, 0, 0), Quaternion.Identity, Vector3.One));
            Entities.AddComponent(truck, new SupplyProvider(stock, Blue, 16));
        }

        internal void Block(Vector3 center, Vector3 half)
        {
            EntityId wall = Entities.CreateEntity();
            Entities.AddComponent(wall, new WorldTransform(center, Quaternion.Identity, half * 2));
            Entities.AddComponent(wall, new SpatialPresence(half, new SpatialEntryMetadata(0, 0, SpatialMobility.Static)));
            Run(1);
        }

        internal EntityId Fly(Vector3 place, double fuel, double ammunition = 40)
        {
            EntityId unit = _factory.Create(TestHelicopter with { InitialFuelFraction = fuel / 100, InitialAmmunitionFraction = ammunition / 40 }, place, Blue);
            Run(1);
            return unit;
        }

        internal void Move(EntityId unit, Vector3 target) => Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [unit], target, Now), Now.Next());
        internal void Serve(EntityId unit) => Simulation.SubmitCommand(new ResupplyCommand(Blue, [unit], Now), Now.Next());
        internal void Produce(EntityId pad, int count)
        {
            for (int index = 0; index < count; index++)
                Entities.AddComponent(Entities.CreateEntity(), new UnitProductionRequest(pad, TestHelicopter.Id, ProductionPriority.Normal, Now));
        }

        internal void Destroy(EntityId building) => Runtime.QueueDamage(EntityId.Invalid, building, EntityId.Invalid, default, Position(building), -Vector3.UnitY, new DamagePayload(100_000));
        internal Helicopter State(EntityId unit) => Entities.GetComponent<Helicopter>(unit);
        internal AirMovementState Flight(EntityId unit) => Entities.GetComponent<AirMovementState>(unit);
        internal EntityId Occupant(EntityId pad) => Entities.GetComponent<Helipad>(pad).Occupant;
        internal Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        internal double Health(EntityId unit) => Entities.GetComponent<HealthState>(unit).Current;
        internal double Fuel(EntityId unit) => Inventories.GetQuantity(Entities.GetComponent<UnitFuelState>(unit).InventoryId, ResourceIds.Fuel);
        internal double Ammunition(EntityId unit) => Inventories.GetQuantity(Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition);
        internal void Run(int ticks) { for (int tick = 0; tick < ticks; tick++) Simulation.AdvanceOneTick(); }

        internal EntityId[] Units()
        {
            var units = new List<EntityId>();
            foreach (EntityId unit in Entities.Query<Helicopter>(QueryIterationOrder.StableByEntityIndex)) units.Add(unit);
            return [.. units];
        }

        private sealed class Terrain(Func<float, float, float> shape) : ITerrainQuery
        {
            public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new(3000, 400, 3000));
            public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = shape(worldX, worldZ); return true; }
            public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
        }
    }
}
