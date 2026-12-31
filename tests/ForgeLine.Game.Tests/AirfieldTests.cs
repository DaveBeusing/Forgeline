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

public sealed class AirfieldTests
{
    private const int Second = 20;
    private const double Tank = 240;
    private static readonly PlayerId Blue = new(1);
    private static readonly Vector3 Place = new(1500, 0, 1800);

    /// <summary>It exists only here until the first real aircraft flies.</summary>
    internal static readonly UnitDefinition TestAircraft = DirectorateContent.CreateUnitCatalog()[UnitIds.ScoutVehicle] with
    {
        Id = new UnitId(901),
        Key = "directorate.unit.test_aircraft",
        DisplayName = "Test Aircraft",
        RequiredProductionCapability = UnitProductionCapability.Runway,
        RequiredTechnologyCapability = TechnologyCapabilityIds.JetPower,
        ProductionTicks = 40,
        Costs = [new(ResourceIds.Steel, 50), new(ResourceIds.Fuel, 20), new(ResourceIds.Ammunition, 10)],
        Flight = new AirMovement(85, 45, 12, 0.6f, 24, 7, 24, 60, 140, 1),
        VisualScale = new(12, 4, 14),
        Roles = UnitRole.Aircraft,
        TargetClass = TargetClass.Aircraft,
        FuelCapacity = Tank,
        FuelConsumptionPerMeter = 0,
        AmmunitionCapacity = 40,
        InitialFuelFraction = 0.1,
        InitialAmmunitionFraction = 0.1,
        SmokeCharges = 0,
        RadarDetectionRangeMeters = 0,
        RadarIdentificationRangeMeters = 0
    };

    [Fact]
    public void ItLandsTaxiesFillsUpAndStartsWithTheNextOrder()
    {
        var match = new Match();
        EntityId field = match.Field(Place), unit = match.Fly(Place + new Vector3(500, 0, -300), fuel: 120);
        match.Serve(unit);
        List<AircraftStep> steps = match.Follow(unit, AircraftStep.Ready, 240);
        Assert.Equal([AircraftStep.Queued, AircraftStep.Landing, AircraftStep.TaxiIn, AircraftStep.Service, AircraftStep.Ready], steps);
        Assert.Equal(Tank, match.Fuel(unit), 6);
        Assert.Equal(40, match.Ammunition(unit), 6);
        Assert.Equal(unit, match.State(field).Stand0);
        Assert.False(match.State(field).Runway.IsValid);
        Assert.Equal(AirfieldGeometry.DeckMeters + 2, match.Position(unit).Y, 2);
        // On the ground it is a target for tanks as well, and its engine is off.
        Assert.Equal(TargetClass.LightVehicle, match.Entities.GetComponent<Targetable>(unit).Class);
        match.Run(30 * Second);
        Assert.Equal(Tank, match.Fuel(unit), 6);

        match.Move(unit, Place + new Vector3(-900, 0, 900));
        steps = match.Follow(unit, AircraftStep.Free, 120);
        Assert.Equal([AircraftStep.TaxiOut, AircraftStep.TakeOff, AircraftStep.Free], steps);
        Assert.False(match.State(field).Stand0.IsValid);
        Assert.Equal(TargetClass.Aircraft, match.Entities.GetComponent<Targetable>(unit).Class);
        Vector3 before = match.Position(unit);
        match.Run(10 * Second);
        Assert.True(Vector3.Distance(match.Position(unit), Place + new Vector3(-900, 0, 900)) < Vector3.Distance(before, Place + new Vector3(-900, 0, 900)));
    }

    [Fact]
    public void ItNeverJumpsOnItsWayFromTheAirToTheStandAndBack()
    {
        var match = new Match();
        match.Field(Place);
        EntityId unit = match.Fly(Place + new Vector3(-700, 0, 500), fuel: 150);
        match.Serve(unit);
        Vector3 before = match.Position(unit);
        float heading = match.Flight(unit).HeadingRadians;
        bool sent = false;
        for (int tick = 0; tick < 300 * Second; tick++)
        {
            match.Run(1);
            Vector3 now = match.Position(unit);
            float turned = MathF.Abs(GroundMovementState.NormalizeAngle(match.Flight(unit).HeadingRadians - heading)), way = Vector2.Distance(Flat(now), Flat(before));
            AircraftStep step = match.Of(unit).Step;
            Assert.True(way <= 85 / 20f + 0.6f, $"{step} moves {way} m");
            Assert.True(MathF.Abs(now.Y - before.Y) <= 2.5f, $"{step} climbs {now.Y - before.Y} m");
            Assert.True(turned <= 0.12f, $"{step} turns {turned}");
            (before, heading) = (now, match.Flight(unit).HeadingRadians);
            if (step == AircraftStep.Ready && !sent) { match.Move(unit, Place + new Vector3(1000, 0, 0)); sent = true; }
        }

        Assert.True(sent);
    }

    [Fact]
    public void EightShareOneRunwayForTwentyMinutes()
    {
        var match = new Match();
        EntityId field = match.Field(Place);
        match.Headquarters(fuel: 50_000);
        EntityId[] units = [.. Enumerable.Range(0, 8).Select(index => match.Fly(Place + new Vector3(index * 60 - 240, 0, -700), fuel: Tank))];
        var visits = new int[units.Length];
        var away = new int[units.Length];
        var held = new Dictionary<int, (EntityId Guest, int Ticks)>();
        float nearest = float.PositiveInfinity;
        for (int tick = 0; tick < 20 * 60 * Second; tick++)
        {
            for (int index = 0; index < units.Length; index++)
            {
                Aircraft state = match.Of(units[index]);
                if (state.Step == AircraftStep.Ready || state is { Step: AircraftStep.Away, WantsService: false } || tick == 0)
                {
                    if (!state.Called) visits[index]++;
                    match.Move(units[index], Place + new Vector3(600 + index * 60, 0, tick / Second % 7 * 100));
                }

                if (state.Step == AircraftStep.Away) away[index]++;
                Assert.NotEqual(FlightStatus.Sinking, match.Flight(units[index]).Status);
            }

            match.Run(1);
            Airfield now = match.State(field);
            int onRunway = units.Count(unit => match.Of(unit) is { Step: AircraftStep.TakeOff or AircraftStep.Landing });
            Assert.InRange(onRunway, 0, 1);
            for (int stand = 0; stand < AirfieldGeometry.Stands; stand++)
            {
                (EntityId before, int ticks) = held.GetValueOrDefault(stand);
                held[stand] = (now.Stand(stand), now.Stand(stand) == before ? ticks + 1 : 0);
                Assert.True(!now.Stand(stand).IsValid || held[stand].Ticks < 360 * Second, $"{now.Stand(stand)} blocks stand {stand}.");
            }

            for (int a = 0; a < units.Length; a++)
                for (int b = 0; b < a; b++)
                    if (match.Of(units[a]).Step != AircraftStep.Away && match.Of(units[b]).Step != AircraftStep.Away)
                        nearest = MathF.Min(nearest, Vector3.Distance(match.Position(units[a]), match.Position(units[b])));
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"visits {string.Join(' ', visits)}, seconds outside the map {string.Join(' ', away.Select(ticks => ticks / Second))}, nearest {nearest:0.0} m");
        Assert.All(units, unit => Assert.True(match.Entities.IsAlive(unit)));
        Assert.All(visits, count => Assert.InRange(count, 3, 40));
        // Two that pass above each other keep one layer.
        Assert.InRange(nearest, 11, 1000);
    }

    [Fact]
    public void TwoHolesCloseTheRunwayAndTheCrewOpensItAgainForSteel()
    {
        var match = new Match();
        EntityId field = match.Field(Place), ready = match.Fly(Place + new Vector3(0, 0, -600), fuel: 100);
        match.Serve(ready);
        match.Follow(ready, AircraftStep.Ready, 240);
        double steel = match.Stock(field, ResourceIds.Steel);
        match.Crater(field, new(AirfieldGeometry.RunwayX, 20));
        Assert.True(match.State(field).IsOpen);
        // Next to the runway a shell makes no hole in it.
        match.Crater(field, new(AirfieldGeometry.StandX, 20));
        Assert.Equal(1, match.State(field).Craters);
        match.Crater(field, new(AirfieldGeometry.RunwayX + 5, -40));
        Assert.False(match.State(field).IsOpen);

        match.Move(ready, Place + new Vector3(900, 0, 0));
        EntityId coming = match.Fly(Place + new Vector3(0, 0, -600), fuel: 200);
        match.Serve(coming);
        match.Run(20 * Second);
        Assert.Equal((AircraftStep.Ready, AircraftWait.Runway), (match.Of(ready).Step, match.Of(ready).Wait));
        Assert.Equal((AircraftStep.Queued, AircraftWait.Runway), (match.Of(coming).Step, match.Of(coming).Wait));

        match.Run((int)(AirfieldRules.FillSeconds + 10) * Second);
        Assert.True(match.State(field).IsOpen);
        Assert.NotEqual(AircraftStep.Ready, match.Of(ready).Step);
        match.Run((int)AirfieldRules.FillSeconds * Second);
        Assert.Equal(0, match.State(field).Craters);
        Assert.Equal(0, match.Entities.GetComponentCount<RunwayCrater>());
        Assert.Equal(2 * AirfieldRules.FillSteel, steel - match.Stock(field, ResourceIds.Steel), 1.0);
    }

    [Fact]
    public void EngineersFillHolesFaster()
    {
        int Seconds(int engineers)
        {
            var match = new Match();
            EntityId field = match.Field(Place);
            for (int index = 0; index < engineers; index++) match.Engineer(Place + new Vector3(60, 0, index * 10));
            match.Crater(field, new(AirfieldGeometry.RunwayX, 0));
            int ticks = 0;
            for (; match.State(field).Craters > 0; ticks++) match.Run(1);
            return ticks / Second;
        }

        Assert.InRange(Seconds(0), 37, 39);
        Assert.InRange(Seconds(2), 17, 19);
    }

    [Fact]
    public void WhoeverHasTheLeastFuelLandsFirst()
    {
        var match = new Match();
        match.Field(Place);
        EntityId full = match.Fly(Place + new Vector3(0, 0, -500), fuel: Tank), empty = match.Fly(Place + new Vector3(100, 0, -700), fuel: 55);
        match.Serve(full);
        match.Run(1);
        match.Serve(empty);
        for (int tick = 0; tick < 60 * Second && match.Of(full).Step != AircraftStep.Landing && match.Of(empty).Step != AircraftStep.Landing; tick++) match.Run(1);
        Assert.Equal(AircraftStep.Landing, match.Of(empty).Step);
        match.Follow(empty, AircraftStep.Service, 120);
        match.Follow(full, AircraftStep.Service, 120);
    }

    [Fact]
    public void WithoutAnAirfieldItIsServedOutsideTheMapForAHigherPrice()
    {
        var match = new Match();
        EntityId core = match.Headquarters(fuel: 5_000), unit = match.Fly(new(400, 0, 1500), fuel: 60);
        double before = match.Stock(core, ResourceIds.Fuel);
        match.Follow(unit, AircraftStep.Away, 120);
        double left = match.Fuel(unit);
        Assert.False(match.Entities.HasComponent<Targetable>(unit));
        Assert.False(match.Entities.HasComponent<SpatialPresence>(unit));
        match.Run(90 * Second);
        Assert.Equal((AircraftStep.Away, AircraftWait.NoField), (match.Of(unit).Step, match.Of(unit).Wait));
        Assert.Equal((Tank - left) * AirfieldRules.AwayPrice, before - match.Stock(core, ResourceIds.Fuel), 3);

        // An order brings it back from the border.
        match.Move(unit, new(900, 0, 1500));
        match.Run(2);
        Assert.Equal(AircraftStep.Free, match.Of(unit).Step);
        Assert.True(match.Entities.HasComponent<Targetable>(unit));
        Assert.True(match.Flight(unit).IsAirborne);
        match.Run(5 * Second);
        Assert.True(match.Position(unit).X > 150);
    }

    [Fact]
    public void ADestroyedFieldDamagesItsGuestsAndTheOthersFlyToTheNextOne()
    {
        var match = new Match();
        EntityId field = match.Field(Place), guest = match.Fly(Place + new Vector3(0, 0, -500), fuel: 80);
        match.Serve(guest);
        match.Follow(guest, AircraftStep.Service, 200);
        EntityId second = match.Field(Place + new Vector3(500, 0, 0)), other = match.Fly(Place + new Vector3(0, 0, -900), fuel: 200);
        match.Serve(other);
        match.Run(Second);
        Assert.Equal(field, match.Of(other).Field);
        match.Destroy(field);
        match.Run(3);
        Assert.False(match.Entities.IsAlive(guest));
        Assert.True(match.Entities.IsAlive(other));
        match.Follow(other, AircraftStep.Service, 200);
        Assert.Equal(second, match.Of(other).Field);
    }

    [Fact]
    public void NewAircraftStartOnAStandAndWaitWhenAllAreTaken()
    {
        var match = new Match();
        EntityId field = match.Field(Place);
        match.Produce(field, 5);
        match.Run(20 * Second);
        Assert.Equal(AirfieldGeometry.Stands, match.Units().Length);
        Assert.Equal(UnitProductionBlockReason.OutputBlocked, match.Entities.GetComponent<UnitProductionFacility>(field).BlockReason);
        for (int a = 0; a < 4; a++)
            for (int b = 0; b < a; b++) Assert.True(Vector3.Distance(match.Position(match.Units()[a]), match.Position(match.Units()[b])) > 30);
        match.Run(40 * Second);
        match.Move(match.Units()[2], Place + new Vector3(900, 0, 0));
        match.Run(40 * Second);
        Assert.Equal(5, match.Units().Length);
    }

    [Fact]
    public void WithoutPowerOrFuelItWaits()
    {
        var match = new Match();
        EntityId dark = match.Field(Place, power: false), unit = match.Fly(Place + new Vector3(0, 0, -500), fuel: 100);
        match.Serve(unit);
        match.Follow(unit, AircraftStep.Service, 200);
        match.Run(5 * Second);
        Assert.Equal(AircraftWait.Power, match.Of(unit).Wait);
        match.Power(dark);
        match.Follow(unit, AircraftStep.Ready, 60);

        match = new Match();
        EntityId empty = match.Field(Place, fuel: 0);
        unit = match.Fly(Place + new Vector3(0, 0, -500), fuel: 100);
        match.Serve(unit);
        match.Follow(unit, AircraftStep.Service, 200);
        match.Run(5 * Second);
        Assert.Equal(AircraftWait.Fuel, match.Of(unit).Wait);
        match.Fill(empty, ResourceIds.Fuel, 500);
        match.Follow(unit, AircraftStep.Ready, 60);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(500)]
    public void TheSameOrdersGiveTheSameFlightInEveryStep(int ticks)
    {
        // A saved match keeps only the orders.
        Vector3[] ends = [.. Enumerable.Range(0, 2).Select(_ =>
        {
            var match = new Match();
            EntityId field = match.Field(Place);
            EntityId[] units = [match.Fly(Place + new Vector3(200, 0, -400), 160), match.Fly(Place + new Vector3(260, 0, -700), 160)];
            match.Run(ticks);
            foreach (EntityId unit in units) match.Serve(unit);
            match.Run(ticks);
            match.Crater(field, new(AirfieldGeometry.RunwayX, 5));
            match.Run(ticks);
            match.Move(units[0], Place + new Vector3(-300, 0, 0));
            match.Run(ticks);
            return match.Position(units[0]) + match.Position(units[1]);
        })];
        Assert.Equal(ends[0], ends[1]);
    }

    [Fact]
    public void TurnPathsEndWhereTheyShould()
    {
        var random = new Random(7);
        for (int round = 0; round < 300; round++)
        {
            Vector2 start = new(random.Next(-900, 900), random.Next(-900, 900)), goal = new(random.Next(-900, 900), random.Next(-900, 900));
            float from = random.NextSingle() * 6 - 3, to = random.NextSingle() * 6 - 3;
            TurnPath[] paths = TurnPath.Between(start, from, goal, to, 80);
            Assert.True(paths.Length >= 2);
            foreach (TurnPath path in paths)
            {
                (Vector2 place, float heading) = path.At(path.Length);
                Assert.InRange(Vector2.Distance(place, goal), 0, 0.6f);
                Assert.InRange(MathF.Abs(GroundMovementState.NormalizeAngle(heading - to)), 0, 0.01f);
                Assert.InRange(Vector2.Distance(path.At(path.Length / 2).Place, path.At(path.Length / 2 + 1).Place), 0, 1.01f);
            }
        }
    }

    [Fact]
    public void ItNeedsResearchLevelGroundNearTheBaseAndRoomToFly()
    {
        using var field = new FortificationTests.Field();
        BuildingPlacementService placement = field.Match.Services.BuildingPlacement;
        BuildingDefinition definition = field.Match.Services.BuildingDefinitions[BuildingIds.Airfield];
        Assert.Equal((520.0, 260.0, 60.0), (definition.Costs[0].Quantity, definition.Costs[1].Quantity, definition.PowerDemand));
        Assert.Equal(TechnologyIds.JetPower, field.Match.Services.TechnologyDefinitions.Definitions.Single(item => item.Unlocks.Contains(definition.RequiredTechnologyCapability)).Id);
        Assert.Empty(AirfieldSites.Find(placement, field.Entities, Blue, 1));
        field.Entities.AddComponent(field.Entities.CreateEntity(), new TechnologyCapabilityUnlock(Blue, TechnologyCapabilityIds.JetPower, TechnologyIds.JetPower, field.Match.Simulation.CurrentTick));

        Vector3 home = field.Position(field.Match.GetBase(Blue).CommandCore);
        IReadOnlyList<BuildingPlacementResult> sites = AirfieldSites.Find(placement, field.Entities, Blue, 3);
        TestContext.Current.TestOutputHelper!.WriteLine(string.Join(", ", sites.Select(site => $"{site.GroundPosition} {site.Orientation}")));
        Assert.NotEmpty(sites);
        Assert.All(sites, site => Assert.InRange(Vector2.Distance(Flat(site.GroundPosition), Flat(home)), 0, AirfieldSites.BaseRadiusMeters));

        var reasons = new HashSet<BuildingPlacementFailureReason>();
        AxisAlignedBounds map = field.Match.Terrain.WorldBounds;
        for (float x = map.Minimum.X + 60; x < map.Maximum.X; x += 60)
            for (float z = map.Minimum.Z + 60; z < map.Maximum.Z; z += 60)
                reasons.Add(placement.Evaluate(field.Entities, Blue, BuildingIds.Airfield, ConstructionGrid.Snap(field.Ground(new(x, 0, z)), definition, BuildingOrientation.North), BuildingOrientation.North, playerGrid: true).Failure);
        Assert.Contains(BuildingPlacementFailureReason.GroundNotLevel, reasons);
        Assert.Contains(BuildingPlacementFailureReason.TooFarFromBase, reasons);
        Assert.Contains(BuildingPlacementFailureReason.NoRoomToFly, reasons);
    }

    [Fact]
    public void ABuiltFieldServesAircraftIsHitByArtilleryAndSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7715);
        MatchComposition basis = settings.Composition;
        EntityId unit = default, gun = default;
        MatchComposition composition = basis with
        {
            Key = "airfield-persistence",
            Content = basis.Content with { Units = new UnitDefinitionCatalog([.. basis.Content.Units.Definitions, TestAircraft]) },
            CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
            {
                var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
                if (start.Player != Blue) return result;
                Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position;
                entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(Blue, TechnologyCapabilityIds.JetPower, TechnologyIds.JetPower, default));
                unit = factory.Create(TestAircraft with { InitialFuelFraction = 1 }, place, Blue);
                gun = factory.Create(content.Units[UnitIds.MobileArtillery], place, Blue);
                return result;
            }
        };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        EntityRegistry entities = original.Simulation.Entities;
        void Run(int ticks) => original.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        void Submit(ISimulationCommand command) => original.Simulation.SubmitCommand(command, original.Simulation.CurrentTick.Next());
        BuildingPlacementResult site = AirfieldSites.Find(original.Services.BuildingPlacement, entities, Blue, 1).Single();
        Submit(new BuildCommand(Blue, BuildingIds.Airfield, site.GroundPosition, site.Orientation, original.GetBase(Blue).CommandCore, original.Simulation.CurrentTick, playerGrid: true));
        Run(2);
        Assert.True(original.Services.BuildingCommands.TryGetLastResult(Blue, out BuildCommandResult built));
        Assert.True(built.Accepted, $"{built.RejectionReason} {built.PlacementFailure}");
        EntityId field = built.CreatedSite;
        for (int tick = 0; tick < 120 * Second && !entities.HasComponent<Airfield>(field); tick++) Run(1);
        // Without an order it lands by itself.
        for (int tick = 0; tick < 240 * Second && !entities.GetComponent<Aircraft>(unit).IsOnGround; tick++) Run(1);
        Assert.True(entities.GetComponent<Aircraft>(unit).IsOnGround);

        // Real shells, one after the other. The own gun is the only one that nobody shoots at here.
        for (int shot = 0; shot < 30 && entities.GetComponent<Airfield>(field).IsOpen; shot++)
        {
            Submit(PlayerTacticalActionCommand.FireMissionCoordinate(Blue, [gun], AirfieldGeometry.ToWorld(entities.GetComponent<WorldTransform>(field), false, new(AirfieldGeometry.RunwayX, shot % 5 * 20 - 40), site.GroundPosition.Y), 1, original.Simulation.CurrentTick, original.Intelligence, original.Services.Weapons, original.Services.ArtilleryWeapons));
            Run(10 * Second);
        }

        Assert.False(entities.GetComponent<Airfield>(field).IsOpen);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(entities.GetComponent<Airfield>(field), restored.Simulation.Entities.GetComponent<Airfield>(field));
        Run(20 * Second);
        restored.Simulation.RunTicks(20 * Second, TestContext.Current.CancellationToken);
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);

    internal sealed class Match
    {
        private readonly UnitFactory _factory;
        private EntityId _headquarters;

        internal Match()
        {
            var terrain = new Terrain();
            var index = new SpatialGridIndex();
            WeaponCatalog weapons = DirectorateContent.CreateWeaponCatalog();
            var units = new UnitDefinitionCatalog([.. DirectorateContent.CreateUnitCatalog().Definitions, TestAircraft]);
            _factory = new UnitFactory(Entities, Inventories, new CargoTransportSystem(new LogisticsNetwork(), Inventories), terrain);
            Simulation.RegisterSystem(new QueuedOrderSystem(Intelligence, weapons, DirectorateContent.CreateArtilleryWeaponCatalog()));
            Simulation.RegisterSystem(Flights = new AirFlightSystem(Inventories, Intelligence, null, terrain));
            Simulation.RegisterSystem(new AirfieldSystem(Inventories, Runtime, terrain, units) { HeadquartersOf = _ => _headquarters });
            Simulation.RegisterSystem(new AirMovementSystem(terrain, Inventories));
            Simulation.RegisterSystem(new SpatialIndexSystem(new SpatialIndexSynchronizer(index)));
            Simulation.RegisterSystem(new CombatDamageResolutionSystem(Runtime, weapons, DirectorateContent.CreateArmorCatalog(), spatialIndex: index));
            Simulation.RegisterSystem(new RunwayDamageSystem(Inventories, Runtime, DirectorateContent.CreateArtilleryWeaponCatalog()));
            Simulation.RegisterSystem(new PowerNetworkSystem());
            Simulation.RegisterSystem(new UnitProductionSystem(units, Inventories, _factory));
            Simulation.RegisterSystem(new CombatEntityLifecycleSystem(Runtime, index));
            Entities.AddComponent(Entities.CreateEntity(), new TechnologyCapabilityUnlock(Blue, TechnologyCapabilityIds.JetPower, TechnologyIds.JetPower, Now));
        }

        internal AirFlightSystem Flights { get; }
        internal FactionIntelligenceStore Intelligence { get; } = new();
        internal InventoryStore Inventories { get; } = new();
        internal CombatRuntime Runtime { get; } = new();
        internal SimulationCoordinator Simulation { get; } = new(ticksPerSecond: Second);
        internal EntityRegistry Entities => Simulation.Entities;
        internal SimulationTick Now => Simulation.CurrentTick;

        internal EntityId Field(Vector3 place, double fuel = 50_000, bool power = true)
        {
            var half = new Vector3(AirfieldGeometry.WidthMeters / 2, 1.5f, AirfieldGeometry.LengthMeters / 2);
            InventoryId stock = Inventories.CreateInventory(new InventorySpecification(200_000));
            if (fuel > 0) Inventories.Add(stock, ResourceIds.Fuel, fuel);
            Inventories.Add(stock, ResourceIds.Ammunition, 20_000);
            Inventories.Add(stock, ResourceIds.Steel, 1000);
            EntityId field = Entities.CreateEntity();
            Entities.AddComponent(field, new WorldTransform(place + new Vector3(0, half.Y, 0), Quaternion.Identity, half * 2));
            Entities.AddComponent(field, new SpatialPresence(half, new SpatialEntryMetadata(Blue.Value, (ulong)ControllableEntityCategory.Building, SpatialMobility.Static)));
            Entities.AddComponent(field, new ControllableEntity(Blue, ControllableEntityCategory.Building));
            Entities.AddComponent(field, new Airfield(stock, Blue, false, default, default, default, default, default));
            Entities.AddComponent(field, HealthState.Full(1800));
            Entities.AddComponent(field, new PowerConsumer(60, PowerPriority.Industrial));
            Entities.AddComponent(field, new UnitProductionFacility(stock, UnitProductionCapability.Runway, Blue, default, Now));
            Entities.AddComponent(field, new PowerNetworkMembership(new PowerNetworkId(field.Index + 1)));
            if (power) Power(field);
            Run(1);
            return field;
        }

        internal EntityId Headquarters(double fuel)
        {
            InventoryId stock = Inventories.CreateInventory(new InventorySpecification(200_000));
            Inventories.Add(stock, ResourceIds.Fuel, fuel);
            Inventories.Add(stock, ResourceIds.Ammunition, fuel);
            _headquarters = Entities.CreateEntity();
            Entities.AddComponent(_headquarters, new InventoryStorage(stock));
            return _headquarters;
        }

        internal EntityId Fly(Vector3 place, double fuel, double ammunition = 20)
        {
            EntityId unit = _factory.Create(TestAircraft with { InitialFuelFraction = fuel / Tank, InitialAmmunitionFraction = ammunition / 40 }, place, Blue);
            Run(1);
            return unit;
        }

        internal void Engineer(Vector3 place) => _factory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.CombatEngineer], place, Blue);
        internal void Power(EntityId field) => Entities.AddComponent(field, new PowerGenerator(60));
        internal void Fill(EntityId field, ResourceId resource, double quantity) => Assert.True(Inventories.Add(State(field).InventoryId, resource, quantity).Succeeded);
        internal double Stock(EntityId building, ResourceId resource) => Inventories.GetQuantity(Entities.TryGetComponent(building, out Airfield field) ? field.InventoryId : Entities.GetComponent<InventoryStorage>(building).InventoryId, resource);
        internal void Crater(EntityId field, Vector2 place) => RunwayDamageSystem.Hit(Entities, AirfieldGeometry.ToWorld(Entities.GetComponent<WorldTransform>(field), false, place, 0), Now);
        internal void Move(EntityId unit, Vector3 target) => Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [unit], target, Now), Now.Next());
        internal void Serve(EntityId unit) => Simulation.SubmitCommand(new ResupplyCommand(Blue, [unit], Now), Now.Next());
        internal void Destroy(EntityId building) => Runtime.QueueDamage(EntityId.Invalid, building, EntityId.Invalid, default, Position(building), -Vector3.UnitY, new DamagePayload(100_000));
        internal Aircraft Of(EntityId unit) => Entities.GetComponent<Aircraft>(unit);
        internal Airfield State(EntityId field) => Entities.GetComponent<Airfield>(field);
        internal AirMovementState Flight(EntityId unit) => Entities.GetComponent<AirMovementState>(unit);
        internal Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        internal double Fuel(EntityId unit) => Inventories.GetQuantity(Entities.GetComponent<UnitFuelState>(unit).InventoryId, ResourceIds.Fuel);
        internal double Ammunition(EntityId unit) => Inventories.GetQuantity(Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition);
        internal void Run(int ticks) { for (int tick = 0; tick < ticks; tick++) Simulation.AdvanceOneTick(); }

        internal void Produce(EntityId field, int count)
        {
            for (int index = 0; index < count; index++)
                Entities.AddComponent(Entities.CreateEntity(), new UnitProductionRequest(field, TestAircraft.Id, ProductionPriority.Normal, Now));
        }

        /// <summary>All steps until the wanted one.</summary>
        internal List<AircraftStep> Follow(EntityId unit, AircraftStep until, int seconds)
        {
            var steps = new List<AircraftStep>();
            for (int tick = 0; tick < seconds * Second; tick++)
            {
                Run(1);
                AircraftStep step = Of(unit).Step;
                if (steps.Count == 0 || steps[^1] != step) steps.Add(step);
                if (step == until) return steps;
            }

            Assert.Fail($"{unit} is {Of(unit)} at {Position(unit)} after {string.Join(", ", steps)}.");
            return steps;
        }

        internal EntityId[] Units()
        {
            var units = new List<EntityId>();
            foreach (EntityId unit in Entities.Query<Aircraft>(QueryIterationOrder.StableByEntityIndex)) units.Add(unit);
            return [.. units];
        }

        private sealed class Terrain : ITerrainQuery
        {
            public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new(3000, 400, 3000));
            public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = 0; return true; }
            public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
        }
    }
}
