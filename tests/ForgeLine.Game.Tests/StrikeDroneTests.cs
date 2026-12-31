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

public sealed class StrikeDroneTests
{
    private const int Second = 20;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly FactionId BlueSide = new(1);
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();
    private static readonly Vector3 Home = new(600, 0, 1000);

    [Fact]
    public void TheTeamComesFromTheBarracksAfterItsOwnResearch()
    {
        UnitDefinition team = Units[UnitIds.DroneTeam], drone = Units[UnitIds.AttackDrone];
        Assert.Equal(UnitProductionCapability.Infantry, team.RequiredProductionCapability);
        Assert.Equal(TechnologyCapabilityIds.UnmannedSystems, team.RequiredTechnologyCapability);
        TechnologyDefinition research = DirectorateTechnologyDefinitions.CreateCatalog()[TechnologyIds.UnmannedSystems];
        Assert.Equal(BuildingIds.Radar, research.RequiredFacility);
        // The price holds four drones and what they carry.
        Assert.All(drone.Costs, cost => Assert.True(team.Costs.Single(own => own.ResourceId == cost.ResourceId).Quantity > cost.Quantity * team.AttackDrones));
        Assert.Equal(team.AttackDrones, team.AmmunitionCapacity / DirectorateContent.CreateWeaponCatalog().GetRequired(team.WeaponId).AmmunitionPerShot);
    }

    [Theory]
    [InlineData(0, 2)] // drives towards the team, so the drone comes down on the roof
    [InlineData(1, 2)]
    [InlineData(2, 3)] // shows its back, so the drone meets the engine
    public void ABattleTankTakesTwoOrThree(int side, int drones)
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.DroneTeam, Home, Blue), tank = land.Add(UnitIds.MainBattleTank, Home + new Vector3(500, 0, 0), Red);
        land.Turn(tank, side switch { 0 => -MathF.PI / 2, 1 => 0, _ => MathF.PI / 2 });
        land.HoldFire(tank);
        land.Entities.RemoveComponent<SmokeLauncher>(tank);
        land.Reveal(Home + new Vector3(420, 0, 0));
        int hits = 0;
        double health = land.Health(tank);
        for (int tick = 0; tick < 70 * Second && land.Entities.IsAlive(tank); tick++)
        {
            land.Run(1);
            double left = land.Entities.IsAlive(tank) ? land.Health(tank) : 0;
            if (left < health) hits++;
            health = left;
        }

        Assert.False(land.Entities.IsAlive(tank));
        Assert.Equal(drones, hits);
        Assert.InRange(land.Entities.GetComponent<StrikeLauncher>(team).Stock, 4 - drones - 2, 4 - drones);
    }

    [Fact]
    public void AtMostTwoAreInTheAirAndTenSecondsLieBetweenThem()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.DroneTeam, Home, Blue);
        for (int index = 0; index < 4; index++) land.HoldFire(land.Add(UnitIds.MainBattleTank, Home + new Vector3(850, 0, index * 12), Red));
        land.Reveal(Home + new Vector3(760, 0, 0));
        ulong first = 0, second = 0;
        for (int tick = 0; tick < 30 * Second; tick++)
        {
            land.Run(1);
            int flying = land.Entities.GetComponentCount<StrikeDrone>();
            Assert.InRange(flying, 0, 2);
            if (flying == 1 && first == 0) first = land.Now.Value;
            if (flying == 2 && second == 0) second = land.Now.Value;
        }

        Assert.InRange(second - first, 10ul * Second, 10ul * Second + 2);
        Assert.Equal(StrikeHold.AllInAir, land.Entities.GetComponent<StrikeLauncher>(team).Hold);
    }

    [Fact]
    public void NoDroneFollowsATargetThatItsSideLostForThreeSeconds()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.DroneTeam, Home, Blue), tank = land.Add(UnitIds.CargoTruck, Home + new Vector3(600, 0, 0), Red);
        EntityId eyes = land.Reveal(Home + new Vector3(520, 0, 0));
        land.Run(8 * Second);
        EntityId drone = land.Drones().Single();
        land.Entities.DestroyEntity(eyes);
        land.Run(1);
        ulong lost = land.Entities.GetComponent<StrikeDrone>(drone).SeenAt.Value;
        while (land.Entities.GetComponent<StrikeDrone>(drone).Phase == StrikePhase.Approach) land.Run(1);
        Assert.Equal(StrikePhase.Returning, land.Entities.GetComponent<StrikeDrone>(drone).Phase);
        Assert.InRange(land.Now.Value - lost, 1ul, (ulong)StrikeDroneSystem.LostTargetTicks + 2);
        double full = land.Health(tank);
        land.Run(40 * Second);
        // It lands next to its team and can be used again.
        Assert.False(land.Entities.IsAlive(drone));
        Assert.Equal(4.0, land.Entities.GetComponent<StrikeLauncher>(team).Stock);
        Assert.Equal(full, land.Health(tank));
    }

    [Fact]
    public void WithoutItsTeamADroneFalls()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.DroneTeam, Home, Blue), truck = land.Add(UnitIds.CargoTruck, Home + new Vector3(600, 0, 0), Red);
        land.Reveal(Home + new Vector3(520, 0, 0));
        land.Run(8 * Second);
        EntityId drone = land.Drones().Single();
        land.Entities.DestroyEntity(team);
        land.Run(12 * Second);
        Assert.False(land.Entities.IsAlive(drone));
        Assert.Equal(land.Entities.GetComponent<HealthState>(truck).Maximum, land.Health(truck));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SmokeAndTreesMakeAttacksFail(bool smoke, bool woods)
    {
        int hits = 0, attacks = 24;
        for (int index = 0; index < attacks; index++)
        {
            var land = new Land(woods);
            // Other entity numbers give other results between the trees.
            for (int extra = 0; extra < index; extra++) land.Entities.CreateEntity();
            land.Add(UnitIds.DroneTeam, Home, Blue);
            EntityId target = land.Add(UnitIds.InfantryFightingVehicle, Home + new Vector3(300, 0, 0), Red);
            land.HoldFire(target);
            if (!smoke && land.Entities.HasComponent<SmokeLauncher>(target)) land.Entities.RemoveComponent<SmokeLauncher>(target);
            land.Reveal(Home + new Vector3(280, 0, 0));
            double full = land.Health(target);
            while (land.Drones().Length == 0) land.Run(1);
            // Only the first drone. It meets the smoke that the crew launches.
            EntityId drone = land.Drones()[0];
            while (land.Entities.IsAlive(drone)) land.Run(1);
            if (!land.Entities.IsAlive(target) || land.Entities.GetComponent<HealthState>(target).Current < full) hits++;
            if (smoke) break;
        }

        if (smoke) Assert.Equal(0, hits);
        else Assert.InRange(hits, attacks / 4, attacks * 3 / 4);
    }

    [Fact]
    public void AFlakTankProtectsAColumnThatWouldLoseWithoutIt()
    {
        (double withFlak, double lostToFlak) = Raids(flak: true);
        (double without, double lost) = Raids(flak: false);
        TestContext.Current.TestOutputHelper!.WriteLine($"flak: destroyed {withFlak:F0}, drones {lostToFlak:F0}; without: destroyed {without:F0}, drones {lost:F0}");
        Assert.True(withFlak < lostToFlak);
        Assert.True(without > lost);
    }

    /// <summary>Ten drones against five vehicles on the road. Returns the average value that both sides lose.</summary>
    /// <param name="jamming">Whether a jammer that drives with the column works, or null without one.</param>
    internal static (double Destroyed, double Drones) Raids(bool flak, bool? jamming = null)
    {
        const int Raids = 8;
        double destroyed = 0, spent = 0;
        for (int raid = 0; raid < Raids; raid++)
        {
            var land = new Land();
            land.Run(raid);
            EntityId[] teams = new EntityId[5];
            for (int index = 0; index < teams.Length; index++)
            {
                teams[index] = land.Add(UnitIds.DroneTeam, Home + new Vector3(raid * 7, 0, index * 12 - 24), Blue);
                land.Entities.SetComponent(teams[index], land.Entities.GetComponent<StrikeLauncher>(teams[index]) with { Stock = 2 });
            }

            UnitId[] kinds = [UnitIds.MainBattleTank, UnitIds.InfantryFightingVehicle, flak ? UnitIds.FlakTank : UnitIds.InfantryFightingVehicle, UnitIds.MobileArtillery, UnitIds.CargoTruck,
                .. jamming is null ? Array.Empty<UnitId>() : [UnitIds.JammingVehicle]];
            EntityId[] column = [.. kinds.Select((kind, index) => land.Add(kind, Home + new Vector3(600, 0, index * 20 - 40), Red))];
            foreach (EntityId unit in column)
            {
                AmmunitionState ammunition = land.Entities.GetComponent<AmmunitionState>(unit);
                land.Inventories.Add(ammunition.InventoryId, ResourceIds.Ammunition, land.Inventories.GetAddableQuantity(ammunition.InventoryId, ResourceIds.Ammunition, 1000));
                // They have used their smoke before. With it the drones would mostly miss.
                if (land.Entities.HasComponent<SmokeLauncher>(unit)) land.Entities.RemoveComponent<SmokeLauncher>(unit);
            }

            if (jamming == true) land.Jam(column[^1]);
            land.Reveal(Home + new Vector3(500, 0, 0));
            land.Run(65 * Second);
            destroyed += column.Select((unit, index) => Value(kinds[index]) *
                (land.Entities.IsAlive(unit) ? 1 - land.Health(unit) / land.Entities.GetComponent<HealthState>(unit).Maximum : 1)).Sum();
            // Some come back, because their target was gone.
            spent += (10 - teams.Sum(team => land.Entities.GetComponent<StrikeLauncher>(team).Stock)) * (Value(UnitIds.AttackDrone) + 12);
        }

        return (destroyed / Raids, spent / Raids);

        static double Value(UnitId id) => Units[id].Costs.Sum(static cost => cost.Quantity);
    }

    [Fact]
    public void NewDronesNeedElectronicsAndAmmunition()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.DroneTeam, Home, Blue);
        land.Entities.SetComponent(team, land.Entities.GetComponent<StrikeLauncher>(team) with { Stock = 0 });
        land.Run(2);
        Assert.Equal(StrikeHold.NoDrones, land.Entities.GetComponent<StrikeLauncher>(team).Hold);
        InventoryId stock = land.Provider(Home + new Vector3(10, 0, 0), Blue, 100, 30);
        land.Run(90 * Second);
        Assert.InRange(land.Entities.GetComponent<StrikeLauncher>(team).Stock, 2.4, 2.51);
        Assert.InRange(land.Inventories.GetQuantity(stock, ResourceIds.Electronics), 0, .1);
        Assert.Equal(100 - 10, land.Inventories.GetQuantity(stock, ResourceIds.Steel), .2);

        AmmunitionState ammunition = land.Entities.GetComponent<AmmunitionState>(team);
        land.Inventories.Remove(ammunition.InventoryId, ResourceIds.Ammunition, land.Inventories.GetQuantity(ammunition.InventoryId, ResourceIds.Ammunition));
        land.Add(UnitIds.CargoTruck, Home + new Vector3(400, 0, 0), Red);
        land.Reveal(Home + new Vector3(350, 0, 0));
        land.Run(5 * Second);
        Assert.Empty(land.Drones());
    }

    [Fact]
    public void ASideHasALimitThatTheTeamsShow()
    {
        var land = new Land();
        EntityId[] teams = [.. Enumerable.Range(0, 20).Select(index => land.Add(UnitIds.DroneTeam, Home + new Vector3(0, 0, index * 15 - 150), Blue))];
        for (int index = 0; index < 8; index++) land.HoldFire(land.Add(UnitIds.MainBattleTank, Home + new Vector3(850, 0, index * 20 - 80), Red));
        for (int index = -1; index < 2; index++) land.Reveal(Home + new Vector3(780, 0, index * 80));
        land.Run(15 * Second);
        Assert.InRange(land.Drones().Length, StrikeLauncher.MaximumPerSide, StrikeLauncher.MaximumPerSide);
        Assert.Contains(teams, team => land.Entities.GetComponent<StrikeLauncher>(team).Hold == StrikeHold.SideLimit);
    }

    [Fact]
    public void AHundredDronesStayCheap()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.DroneTeam, Home, Blue);
        EntityId[] tanks = [.. Enumerable.Range(0, 20).Select(index => land.Add(UnitIds.MainBattleTank, Home + new Vector3(850, 0, index * 20 - 200), Red))];
        for (int index = -3; index < 4; index++) land.Reveal(Home + new Vector3(780, 0, index * 60));
        for (int index = 0; index < 100; index++)
        {
            EntityId drone = land.Add(UnitIds.AttackDrone, Home + new Vector3(-(index / 20) * 12, 0, index % 20 * 12 - 120), Blue);
            land.Entities.AddComponent(drone, new StrikeDrone(team, tanks[index % 20], DirectorateContent.WeaponIds.AttackDrone, land.Position(tanks[index % 20]), land.Now,
                new(land.Now.Value + 60 * Second), StrikePhase.Approach, false));
        }

        land.Run(2 * Second);
        // The fastest second counts, because other tests share the machine.
        double perTick = double.MaxValue;
        for (int second = 0; second < 10; second++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            land.Run(Second);
            perTick = Math.Min(perTick, watch.Elapsed.TotalMilliseconds / Second);
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{perTick:F3} ms per tick");
        Assert.InRange(land.Drones().Length, 90, 102);
        Assert.True(perTick < 40, $"{perTick:F2} ms per tick");
    }

    [Fact]
    public void AnAttackSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7708);
        MatchComposition basis = settings.Composition;
        EntityId team = default, target = default;
        MatchComposition composition = basis with { Key = "strike-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14);
            team = factory.Create(content.Units[UnitIds.DroneTeam], place, Blue);
            target = factory.Create(content.Units[UnitIds.MainBattleTank], place + new Vector3(0, 0, 140), Red);
            entities.SetComponent(target, new FirePolicyState(FirePolicy.HoldFire));
            entities.RemoveComponent<SmokeLauncher>(target);
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(5, TestContext.Current.CancellationToken);
        original.Simulation.SubmitCommand(PlayerTacticalActionCommand.Attack(Blue, [team], target, original.Simulation.CurrentTick, original.Intelligence,
            original.Services.Weapons, original.Services.ArtilleryWeapons), original.Simulation.CurrentTick.Next());
        original.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        Assert.Equal(1, original.Simulation.Entities.GetComponentCount<StrikeDrone>());
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        var ends = new HashSet<string>();
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored])
        {
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            runtime.Simulation.RunTicks(240, TestContext.Current.CancellationToken);
            Assert.True(runtime.Simulation.Entities.GetComponent<HealthState>(target).Fraction < 1);
            ends.Add(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
        }

        Assert.Single(ends);
    }

    /// <summary>Open ground, with trees around the targets on request.</summary>
    internal sealed class Land
    {
        private readonly UnitFactory _factory;

        internal Land(bool woods = false)
        {
            var ground = new Flat();
            var index = new SpatialGridIndex();
            var smoke = new SmokeScreenSet();
            var areas = new TacticalAreaSet(woods ? [new("woods", "Woods", new(Home + new Vector3(260, -10, -60), Home + new Vector3(340, 40, 60)), 1, true)] : []);
            _factory = new UnitFactory(Entities, Inventories, new CargoTransportSystem(new LogisticsNetwork(), Inventories), ground);
            WeaponCatalog weapons = DirectorateContent.CreateWeaponCatalog();
            Simulation.RegisterSystem(new JammingSystem(Inventories));
            Simulation.RegisterSystem(new DroneSystem(_factory, Units, Knowledge, Inventories, Runtime));
            Simulation.RegisterSystem(new SmokeSystem(smoke));
            Simulation.RegisterSystem(new AirMovementSystem(ground, Inventories));
            Simulation.RegisterSystem(new SpatialIndexSystem(new SpatialIndexSynchronizer(index)));
            Simulation.RegisterSystem(new BattlefieldIntelligenceSystem(Knowledge, index, visualOcclusion: new VisualOcclusionPolicy(ground, areas, smoke)));
            Simulation.RegisterSystem(new TargetAcquisitionSystem(weapons, index, new IntelligenceTargetAvailabilityPolicy(Entities, Knowledge)));
            Simulation.RegisterSystem(new CombatExecutionSystem(weapons, Inventories, Runtime, index, terrain: ground));
            Simulation.RegisterSystem(new StrikeDroneSystem(_factory, Units, weapons, Knowledge, Inventories, Runtime, ground) { Smoke = smoke, Areas = areas });
            Simulation.RegisterSystem(new CombatDamageResolutionSystem(Runtime, weapons, DirectorateContent.CreateArmorCatalog(), spatialIndex: index));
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
        internal double Health(EntityId unit) => Entities.GetComponent<HealthState>(unit).Current;
        internal void HoldFire(EntityId unit) => Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        internal void Jam(EntityId unit, bool on = true) => Entities.SetComponent(unit, Entities.GetComponent<Jammer>(unit) with { Wanted = on });
        internal void Turn(EntityId unit, float heading) =>
            Entities.SetComponent(unit, Entities.GetComponent<WorldTransform>(unit) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });

        internal EntityId[] Drones()
        {
            var drones = new List<EntityId>();
            foreach (EntityId drone in Entities.Query<StrikeDrone>(QueryIterationOrder.StableByEntityIndex)) drones.Add(drone);
            return [.. drones];
        }

        /// <summary>Somebody who sees the targets for the team.</summary>
        internal EntityId Reveal(Vector3 place)
        {
            EntityId eyes = Entities.CreateEntity();
            Entities.AddComponent(eyes, new WorldTransform(place, Quaternion.Identity, Vector3.One));
            Entities.AddComponent(eyes, new VisualSensorState(BlueSide, 220));
            return eyes;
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
            for (int tick = 0; tick < ticks; tick++)
                Simulation.AdvanceOneTick();
        }

        private sealed class Flat : ITerrainQuery
        {
            public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new(2000, 400, 2000));
            public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = 0; return true; }
            public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
        }
    }
}
