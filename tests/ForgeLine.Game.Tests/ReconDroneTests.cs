using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class ReconDroneTests
{
    private const int Second = 20;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly FactionId BlueSide = new(1), RedSide = new(2);
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();
    private static readonly Vector3 Home = new(1000, 0, 1000);

    [Fact]
    public void ADroneNeedsATeamAndNoBuildingMakesIt()
    {
        UnitDefinition drone = Units[UnitIds.ReconDrone], team = Units[UnitIds.ReconTeam];
        Assert.Equal(UnitIds.ReconDrone, team.LaunchedDrone);
        Assert.All(DirectorateContent.CreateBuildingCatalog().Definitions,
            building => Assert.Equal(UnitProductionCapability.None, building.UnitProductionCapabilities & drone.RequiredProductionCapability));
        // The team pays for its first drone.
        Assert.All(drone.Costs, cost => Assert.True(team.Costs.Single(own => own.ResourceId == cost.ResourceId).Quantity > cost.Quantity));
        Assert.Throws<InvalidOperationException>(() => (drone with { Link = null }).Validate());
        Assert.Throws<InvalidOperationException>(() => (drone with { RequiredProductionCapability = UnitProductionCapability.Infantry }).Validate());
        Assert.Throws<InvalidOperationException>(() => (drone with { Flight = null }).Validate());
    }

    [Fact]
    public void ItRisesFliesThereWatchesAndComesBackInTime()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        EntityId drone = land.Launch(team, Home + new Vector3(300, 0, 0));
        Assert.InRange(land.Position(drone).Y, 0, 5);
        land.Run(35 * Second);
        Assert.InRange(Flat(land.Position(drone), Home + new Vector3(300, 0, 0)), 0, 3);
        Assert.Equal(60, land.Position(drone).Y, .5f);

        int ticks = 0;
        while (land.Entities.IsAlive(drone) && ticks < 70 * Second) { land.Run(1); ticks++; }
        Assert.InRange(ticks, 25 * Second, 55 * Second);
        DroneLauncher launcher = land.Entities.GetComponent<DroneLauncher>(team);
        Assert.Equal((false, 1.0), (launcher.Active.IsValid, launcher.Stock));
        Assert.False(launcher.CanStart(land.Now));
        land.Run(DroneLauncher.BatteryTicks);
        Assert.True(land.Entities.GetComponent<DroneLauncher>(team).CanStart(land.Now));
    }

    [Theory]
    [InlineData(700)]
    [InlineData(1500)]
    public void FromTheEdgeOfTheLinkItStillComesBack(float distance)
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        EntityId drone = land.Launch(team, Home + new Vector3(0, 0, distance));
        float farthest = 0;
        while (land.Entities.IsAlive(drone))
        {
            farthest = MathF.Max(farthest, Flat(land.Position(drone), Home));
            land.Run(1);
        }

        Assert.InRange(farthest, 550, 700);
        Assert.Equal(1.0, land.Entities.GetComponent<DroneLauncher>(team).Stock);
    }

    [Fact]
    public void ItCirclesAnArea()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        Vector3 center = Home + new Vector3(200, 0, 0);
        EntityId drone = land.Launch(team, center, DroneOrderKind.Circle);
        land.Run(20 * Second);
        var seen = new HashSet<int>();
        for (int tick = 0; tick < 40 * Second; tick++)
        {
            land.Run(1);
            Vector3 way = land.Position(drone) - center;
            Assert.InRange(new Vector2(way.X, way.Z).Length(), DroneRules.CircleRadiusMeters * .7f, DroneRules.CircleRadiusMeters * 1.3f);
            seen.Add((int)((MathF.Atan2(way.X, way.Z) + MathF.PI) / (MathF.PI / 2)));
        }

        Assert.True(seen.Count >= 4);
    }

    [Fact]
    public void ItFollowsATargetOnlyWhileItsSideSeesIt()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue), truck = land.Add(UnitIds.CargoTruck, Home + new Vector3(150, 0, 0), Red);
        land.Run(5);
        EntityId drone = land.Launch(team, default, DroneOrderKind.Follow, truck);
        land.Run(10 * Second);
        for (int tick = 0; tick < 10 * Second; tick++)
        {
            land.Shift(truck, new Vector3(0, 0, .5f));
            land.Run(1);
        }

        Assert.InRange(Flat(land.Position(drone), land.Position(truck)), 0, 25);
        // It drives on, but nobody sees it any more.
        Vector3 last = land.Position(truck);
        land.Entities.RemoveComponent<IntelligenceSignature>(truck);
        land.Run(1 * Second);
        land.Shift(truck, new Vector3(0, 0, 90));
        land.Run(10 * Second);
        Assert.InRange(Flat(land.Position(drone), last), 0, 15);
        Assert.Equal(DroneOrderKind.Watch, land.Entities.GetComponent<DroneLink>(drone).Order);
    }

    [Fact]
    public void PlainOrdersReplaceTheTaskAndStopLeavesItWhereItIs()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        EntityId drone = land.Launch(team, Home + new Vector3(200, 0, 0), DroneOrderKind.Circle);
        land.Run(20 * Second);
        land.Order(new MoveEntitiesCommand(Blue, [drone], Home + new Vector3(0, 0, 150), land.Now));
        land.Run(20 * Second);
        Assert.InRange(Flat(land.Position(drone), Home + new Vector3(0, 0, 150)), 0, 3);
        land.Order(new MoveEntitiesCommand(Blue, [drone], Home + new Vector3(0, 0, -300), land.Now));
        land.Run(4 * Second);
        land.Order(new StopMovementCommand(Blue, [drone], land.Now));
        land.Run(8 * Second);
        Vector3 place = land.Position(drone);
        land.Run(3 * Second);
        Assert.InRange(Flat(land.Position(drone), place), 0, 1.5f);
        land.Order(land.Command([team], default, DroneOrderKind.Return));
        land.Run(20 * Second);
        Assert.False(land.Entities.IsAlive(drone));
        Assert.Equal(1.0, land.Entities.GetComponent<DroneLauncher>(team).Stock);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutItsLinkItLandsAndIsLost(bool teamDies)
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        EntityId drone = land.Launch(team, Home + new Vector3(300, 0, 0));
        land.Run(25 * Second);
        if (teamDies) land.Entities.DestroyEntity(team);
        else land.Shift(team, new Vector3(-600, 0, 0));
        land.Run(1);
        Assert.Equal(DronePhase.Lost, land.Entities.GetComponent<DroneLink>(drone).Phase);
        // Nobody can stop that any more.
        land.Order(new MoveEntitiesCommand(Blue, [drone], Home, land.Now));
        land.Run(12 * Second);
        Assert.False(land.Entities.IsAlive(drone));
        if (!teamDies) Assert.Equal(0.0, land.Entities.GetComponent<DroneLauncher>(team).Stock);
        Assert.Equal(0, land.Entities.GetComponentCount<UnitWreckPresentationIdentity>());
    }

    [Fact]
    public void ItLandsNextToATeamThatWalksOn()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        EntityId drone = land.Launch(team, Home + new Vector3(100, 0, 0));
        land.Run(15 * Second);
        land.Order(land.Command([team], default, DroneOrderKind.Return));
        for (int tick = 0; tick < 40 * Second && land.Entities.IsAlive(drone); tick++)
        {
            land.Shift(team, new Vector3(0, 0, 7.6f / Second));
            land.Run(1);
        }

        Assert.False(land.Entities.IsAlive(drone));
        Assert.Equal(1.0, land.Entities.GetComponent<DroneLauncher>(team).Stock);
    }

    [Fact]
    public void AReplacementComesFromTheStockOfAPlaceNearby()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        land.Entities.SetComponent(team, land.Entities.GetComponent<DroneLauncher>(team) with { Stock = 0 });
        InventoryId stock = land.Provider(Home + new Vector3(20, 0, 0), Blue, 50, 5);
        land.Run(DroneLauncher.ReplacementTicks);
        // The electronics are used up, so the drone waits half finished.
        double arrived = land.Entities.GetComponent<DroneLauncher>(team).Stock;
        Assert.Equal(5.0 / 14.0, arrived, 2);
        Assert.Equal(50 - 6 * arrived, land.Inventories.GetQuantity(stock, ResourceIds.Steel), 3);
        land.Inventories.Add(stock, ResourceIds.Electronics, 40);
        land.Run(DroneLauncher.ReplacementTicks);
        Assert.Equal(1.0, land.Entities.GetComponent<DroneLauncher>(team).Stock);
        Assert.Equal(44, land.Inventories.GetQuantity(stock, ResourceIds.Steel), 3);
        Assert.Equal(31, land.Inventories.GetQuantity(stock, ResourceIds.Electronics), 3);
    }

    [Fact]
    public void ATeamHasOneDroneAndNobodyElseCommandsIt()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue), rifles = land.Add(UnitIds.RifleSquad, Home + new Vector3(10, 0, 0), Blue);
        MoveEntitiesCommand foreign = land.Command([team], Home, DroneOrderKind.Watch, issuer: Red);
        land.Order(foreign);
        land.Run(2);
        Assert.Equal((0, 0), (foreign.AcceptedTargetCount, land.Entities.GetComponentCount<DroneLink>()));
        MoveEntitiesCommand own = land.Command([team, rifles], Home, DroneOrderKind.Watch);
        land.Order(own);
        land.Run(2);
        Assert.Equal((1, 1), (own.AcceptedTargetCount, own.RejectedTargetCount));
        land.Order(land.Command([team], Home + new Vector3(50, 0, 0), DroneOrderKind.Watch));
        land.Run(2);
        Assert.Equal(1, land.Entities.GetComponentCount<DroneLink>());
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(140, false)]
    public void EyesFindItOnlyFromCloseBy(float distance, bool seen)
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        EntityId drone = land.Launch(team, Home + new Vector3(0, 0, 300));
        land.Run(30 * Second);
        land.Add(UnitIds.RifleSquad, Home + new Vector3(distance, 0, 300), Red);
        land.Run(5);
        Assert.Equal(seen, land.Knowledge.IsEntityCurrentlyIdentified(RedSide, drone));
    }

    [Fact]
    public void ItFindsAGunBehindAHillAndTheMarkBringsShellsCloser()
    {
        var land = new Land(hill: true);
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        EntityId gun = land.Add(UnitIds.MobileArtillery, Home + new Vector3(200, 0, 0), Red);
        ArtilleryWeaponDefinition weapon = DirectorateContent.CreateArtilleryWeaponCatalog().GetRequired(DirectorateContent.WeaponIds.MobileArtillery);
        land.Run(100);
        Assert.False(land.Knowledge.IsEntityCurrentlyIdentified(BlueSide, gun));
        EntityId drone = land.Launch(team, Home + new Vector3(180, 0, 0));
        land.Run(25 * Second);
        Assert.True(land.Knowledge.IsEntityCurrentlyIdentified(BlueSide, gun));
        Assert.Equal(gun, land.Entities.GetComponent<TargetMarker>(drone).Target);
        Assert.Equal(weapon.ObservedDispersionRadiusMeters / 2,
            ArtilleryFireMissionSystem.ScatterRadius(land.Knowledge, BlueSide, weapon, land.Position(gun)));
    }

    [Fact]
    public void RiflesNeedSecondsAndAFlakTankNeedsOneBurst()
    {
        double[] each = [.. Enumerable.Range(0, 24).Select(seed => SecondsToShootDown(UnitIds.RifleSquad, seed))];
        double[] bursts = [.. Enumerable.Range(0, 24).Select(seed => SecondsToShootDown(UnitIds.MachineGunTeam, seed))];
        double rifles = each.Average(), guns = bursts.Average();
        TestContext.Current.TestOutputHelper!.WriteLine($"{string.Join(' ', each)} | {string.Join(' ', bursts)}");
        double flak = Enumerable.Range(0, 24).Average(seed => SecondsToShootDown(UnitIds.FlakTank, seed));
        TestContext.Current.TestOutputHelper!.WriteLine($"rifles {rifles:F1} s, machine gun {guns:F1} s, flak {flak:F1} s");
        Assert.InRange(rifles, 3, 15);
        Assert.InRange(guns, 2, 15);
        Assert.InRange(flak, 0, 1.5);
    }

    /// <summary>Nobody can see the small drone from there, so the gun depends on the radar in every tick.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AFlakTankHitsADroneThatOnlyItsRadarFinds(int late)
    {
        var land = new Land(fight: true);
        land.Run(late);
        EntityId flak = land.Add(UnitIds.FlakTank, Home, Red);
        EntityId drone = land.Add(UnitIds.ReconDrone, Home + new Vector3(280, 0, 0), Blue);
        land.Shift(drone, Vector3.UnitY * 50);
        land.Entities.SetComponent(drone, AirMovementState.At(land.Position(drone)));
        for (int tick = 0; tick < 15 * Second && land.Entities.IsAlive(drone); tick++) land.Run(1);
        Assert.False(land.Entities.IsAlive(drone));
        Assert.True(land.Entities.IsAlive(flak));
    }

    private static double SecondsToShootDown(UnitId shooter, int seed)
    {
        var land = new Land(fight: true);
        EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
        EntityId drone = land.Launch(team, Home + new Vector3(0, 0, 250));
        land.Run(25 * Second + seed * 7);
        EntityId gun = land.Add(shooter, Home + new Vector3(40, 0, 250 + seed), Red);
        // Facing the drone. A machine gun sets up the way it stands.
        if (land.Entities.TryGetComponent(gun, out GroundMovementState stance)) land.Entities.SetComponent(gun, stance with { HeadingRadians = -MathF.PI / 2 });
        int shots = -1, ticks = 0;
        // A squad can use up its rounds without a hit.
        while (land.Entities.IsAlive(drone) && ticks < 20 * Second)
        {
            land.Run(1);
            ticks++;
            if (shots < 0 && land.Runtime.Events.Any(item => item.Type == CombatEventType.ShotFired && item.Source == gun)) shots = ticks;
        }

        return (ticks - shots) / (double)Second;
    }

    [Fact]
    public void SixtyDronesAtOnceStayCheap()
    {
        var land = new Land();
        var teams = new List<EntityId>();
        for (int index = 0; index < 60; index++) teams.Add(land.Add(UnitIds.ReconTeam, new(300 + index % 10 * 150, 0, 300 + index / 10 * 250), index % 2 == 0 ? Blue : Red));
        land.Run(2);
        foreach (EntityId team in teams)
            land.Order(land.Command([team], land.Position(team) + new Vector3(120, 0, 120), DroneOrderKind.Circle, issuer: land.Entities.GetComponent<ControllableEntity>(team).Owner));
        land.Run(10 * Second);
        Assert.Equal(60, land.Entities.GetComponentCount<DroneLink>());
        // The fastest second counts, because other tests share the machine.
        double perTick = double.MaxValue;
        for (int second = 0; second < 20; second++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            land.Run(Second);
            perTick = Math.Min(perTick, watch.Elapsed.TotalMilliseconds / Second);
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{perTick:F3} ms per tick");
        Assert.True(perTick < 40, $"{perTick:F2} ms per tick");
        land.Run(80 * Second);
        Assert.Equal(0, land.Entities.GetComponentCount<DroneLink>());
        Assert.All(teams, team => Assert.Equal(1.0, land.Entities.GetComponent<DroneLauncher>(team).Stock));
    }

    [Fact]
    public void LinkTimeAndMarkSurviveSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7707);
        MatchComposition basis = settings.Composition;
        EntityId team = default, target = default;
        MatchComposition composition = basis with { Key = "drone-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14);
            team = factory.Create(content.Units[UnitIds.ReconTeam], place, Blue);
            target = factory.Create(content.Units[UnitIds.CargoTruck], place + new Vector3(0, 0, 200), Red);
            // Out of reach of the rifles. The team marks one truck and the drone the other.
            factory.Create(content.Units[UnitIds.CargoTruck], place + new Vector3(12, 0, 200), Red);
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
        Vector3 there = original.Simulation.Entities.GetComponent<WorldTransform>(target).Position;
        original.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [team], there, original.Simulation.CurrentTick, shape: new MoveShape { Drone = DroneOrderKind.Follow, DroneTarget = target }),
            original.Simulation.CurrentTick.Next());
        original.Simulation.RunTicks(300, TestContext.Current.CancellationToken);
        EntityId drone = original.Simulation.Entities.GetComponent<DroneLauncher>(team).Active;
        Assert.True(original.Simulation.Entities.GetComponent<TargetMarker>(drone).Target.IsValid);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        var ends = new HashSet<string>();
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            Assert.Equal(original.Simulation.Entities.GetComponent<DroneLink>(drone).EndsAt, runtime.Simulation.Entities.GetComponent<DroneLink>(drone).EndsAt);
            runtime.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
            if (!ReferenceEquals(runtime, replayed)) ends.Add(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
        }

        Assert.Single(ends);
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>Open ground, with a ridge on request.</summary>
    private sealed class Land
    {
        private readonly UnitFactory _factory;

        internal Land(bool hill = false, bool fight = false)
        {
            var ground = new Ground(hill);
            var index = new SpatialGridIndex();
            _factory = new UnitFactory(Entities, Inventories, new CargoTransportSystem(new LogisticsNetwork(), Inventories), ground);
            WeaponCatalog weapons = DirectorateContent.CreateWeaponCatalog();
            var armor = DirectorateContent.CreateArmorCatalog();
            Simulation.RegisterSystem(new DroneSystem(_factory, Units, Knowledge, Inventories, Runtime));
            Simulation.RegisterSystem(new ReconnaissanceSystem());
            Simulation.RegisterSystem(new AirMovementSystem(ground, Inventories));
            Simulation.RegisterSystem(new SpatialIndexSystem(new SpatialIndexSynchronizer(index)));
            Simulation.RegisterSystem(new BattlefieldIntelligenceSystem(Knowledge, index, visualOcclusion: new VisualOcclusionPolicy(ground, new TacticalAreaSet([]))));
            if (fight)
            {
                Simulation.RegisterSystem(new WeaponSetupSystem());
                Simulation.RegisterSystem(new TargetAcquisitionSystem(weapons, index, new IntelligenceTargetAvailabilityPolicy(Entities, Knowledge)));
                Simulation.RegisterSystem(new CombatExecutionSystem(weapons, Inventories, Runtime, index, terrain: ground));
                Simulation.RegisterSystem(new CombatDamageResolutionSystem(Runtime, weapons, armor, spatialIndex: index));
            }

            Simulation.RegisterSystem(new CombatEntityLifecycleSystem(Runtime, index));
        }

        internal InventoryStore Inventories { get; } = new();
        internal CombatRuntime Runtime { get; } = new();
        internal FactionIntelligenceStore Knowledge { get; } = new();
        internal SimulationCoordinator Simulation { get; } = new(ticksPerSecond: Second);
        internal EntityRegistry Entities => Simulation.Entities;
        internal SimulationTick Now => Simulation.CurrentTick;

        internal EntityId Add(UnitId id, Vector3 position, PlayerId side) => _factory.Create(Units[id], position, side);

        internal Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;

        internal void Shift(EntityId unit, Vector3 way) => Entities.SetComponent(unit, Entities.GetComponent<WorldTransform>(unit) with { Position = Position(unit) + way });

        internal void Order(ISimulationCommand command) => Simulation.SubmitCommand(command, Now.Next());

        internal MoveEntitiesCommand Command(EntityId[] units, Vector3 place, DroneOrderKind order, EntityId? target = null, PlayerId? issuer = null) =>
            new(issuer ?? Blue, units, place, Now, shape: new MoveShape { Drone = order, DroneTarget = target });

        internal EntityId Launch(EntityId team, Vector3 place, DroneOrderKind order = DroneOrderKind.Watch, EntityId? target = null)
        {
            Order(Command([team], place, order, target));
            Run(2);
            return Entities.GetComponent<DroneLauncher>(team).Active;
        }

        internal InventoryId Provider(Vector3 position, PlayerId owner, double steel, double electronics)
        {
            InventoryId stock = Inventories.CreateInventory(new InventorySpecification(500, [ResourceIds.Steel, ResourceIds.Electronics]));
            Inventories.Add(stock, ResourceIds.Steel, steel);
            Inventories.Add(stock, ResourceIds.Electronics, electronics);
            EntityId place = Entities.CreateEntity();
            Entities.AddComponent(place, new WorldTransform(position, Quaternion.Identity, Vector3.One));
            Entities.AddComponent(place, new ReinforcementProvider(stock, owner, 35));
            return stock;
        }

        internal void Run(int ticks)
        {
            for (int tick = 0; tick < ticks; tick++) Simulation.AdvanceOneTick();
        }

        private sealed class Ground(bool hill) : ITerrainQuery
        {
            public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new(2000, 400, 2000));

            public bool TrySampleHeight(float worldX, float worldZ, out float height)
            {
                height = hill ? MathF.Max(0, 30 - MathF.Abs(worldX - 1100) * .6f) : 0;
                return true;
            }

            public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
        }
    }
}
