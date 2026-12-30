using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class JammingTests
{
    private const int Second = 20;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly FactionId BlueSide = new(1);
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();
    private static readonly Vector3 Home = new(600, 0, 1000);

    [Fact]
    public void ItWorksTwoSecondsAfterItStandsAndBurnsMoreFuel()
    {
        var land = new StrikeDroneTests.Land();
        EntityId unit = land.Add(UnitIds.JammingVehicle, Home, Blue);
        land.Run(3 * Second);
        Assert.Equal(JammerStatus.Off, Status(land, unit));
        InventoryId tank = land.Entities.GetComponent<UnitFuelState>(unit).InventoryId;
        double fuel = land.Inventories.GetQuantity(tank, ResourceIds.Fuel);
        land.Jam(unit);
        land.Run(2 * Second);
        Assert.Equal(JammerStatus.Starting, Status(land, unit));
        Assert.Equal(fuel, land.Inventories.GetQuantity(tank, ResourceIds.Fuel));
        land.Run(1 + 10 * Second);
        Assert.Equal(JammerStatus.Active, Status(land, unit));
        Assert.Equal(1.5, fuel - land.Inventories.GetQuantity(tank, ResourceIds.Fuel), .02);

        // It stops at once when the vehicle drives and starts again by itself.
        GroundMovementState still = land.Entities.GetComponent<GroundMovementState>(unit);
        land.Entities.SetComponent(unit, still with { Velocity = new(8, 0, 0), Status = GroundMovementStatus.Moving });
        land.Run(1);
        Assert.Equal(JammerStatus.Moving, Status(land, unit));
        land.Entities.SetComponent(unit, still);
        land.Run(2 * Second + 1);
        Assert.Equal(JammerStatus.Active, Status(land, unit));

        land.Inventories.Remove(tank, ResourceIds.Fuel, land.Inventories.GetQuantity(tank, ResourceIds.Fuel));
        land.Run(1);
        Assert.Equal(JammerStatus.NoFuel, Status(land, unit));
    }

    [Theory]
    [InlineData(210, true, 1)]
    [InlineData(230, false, 1)]
    [InlineData(230, false, 2)] // Two in the same place do not reach farther than one.
    public void ADroneInsideTheRadiusDriftsAndLandsWhoeverOwnsIt(float distance, bool lost, int jammers)
    {
        foreach (PlayerId owner in (PlayerId[])[Blue, Red])
        {
            var land = new StrikeDroneTests.Land();
            EntityId team = land.Add(UnitIds.ReconTeam, Home, Blue);
            Vector3 place = Home + new Vector3(300, 0, 0);
            land.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [team], place, land.Now, shape: new MoveShape { Drone = DroneOrderKind.Watch }), land.Now.Next());
            land.Run(25 * Second);
            EntityId drone = land.Entities.GetComponent<DroneLauncher>(team).Active;
            Assert.Equal(DronePhase.Working, land.Entities.GetComponent<DroneLink>(drone).Phase);
            for (int index = 0; index < jammers; index++) land.Jam(land.Add(UnitIds.JammingVehicle, land.Position(drone) with { Y = 0 } + new Vector3(distance, 0, 0), owner));
            land.Run(3 * Second);
            Assert.Equal(lost ? DronePhase.Lost : DronePhase.Working, land.Entities.GetComponent<DroneLink>(drone).Phase);
            Assert.Equal(lost, land.Entities.HasComponent<Jammed>(drone));
            if (!lost) continue;
            land.Run(30 * Second);
            Assert.False(land.Entities.IsAlive(drone));
            Assert.True(land.Entities.GetComponent<DroneLauncher>(team).Stock < 1);
        }
    }

    [Fact]
    public void ATeamInsideTheRadiusStartsNothing()
    {
        var land = new StrikeDroneTests.Land();
        EntityId team = land.Add(UnitIds.DroneTeam, Home, Blue), scouts = land.Add(UnitIds.ReconTeam, Home + new Vector3(0, 0, 20), Blue);
        EntityId jammer = land.Add(UnitIds.JammingVehicle, Home + new Vector3(0, 0, 100), Blue);
        land.Jam(jammer);
        land.Run(3 * Second);
        land.Add(UnitIds.CargoTruck, Home + new Vector3(400, 0, 0), Red);
        land.Reveal(Home + new Vector3(350, 0, 0));
        land.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [scouts], Home + new Vector3(200, 0, 0), land.Now, shape: new MoveShape { Drone = DroneOrderKind.Watch }), land.Now.Next());
        land.Run(10 * Second);
        Assert.Empty(land.Drones());
        Assert.Equal(StrikeHold.Jammed, land.Entities.GetComponent<StrikeLauncher>(team).Hold);
        Assert.False(land.Entities.GetComponent<DroneLauncher>(scouts).Active.IsValid);
        land.Jam(jammer, on: false);
        land.Run(5 * Second);
        Assert.NotEmpty(land.Drones());
    }

    [Fact]
    public void AColumnWithAJammerLosesAtMostAThird()
    {
        (double with, _) = StrikeDroneTests.Raids(flak: false, jamming: true);
        (double without, _) = StrikeDroneTests.Raids(flak: false, jamming: false);
        TestContext.Current.TestOutputHelper!.WriteLine($"with: {with:F0}, without: {without:F0}");
        Assert.True(without > 150);
        Assert.True(with <= without / 3);
    }

    [Fact]
    public void TheOtherSideKnowsRoughlyWhereItStandsAndNoMore()
    {
        var land = new StrikeDroneTests.Land();
        EntityId unit = land.Add(UnitIds.JammingVehicle, Home + new Vector3(590, 0, 13), Red);
        land.Add(UnitIds.RifleSquad, Home, Blue);
        land.Run(2 * Second);
        Assert.Empty(land.Knowledge.CaptureContacts(BlueSide));
        land.Jam(unit);
        land.Run(4 * Second);
        IntelligenceContact contact = Assert.Single(land.Knowledge.CaptureContacts(BlueSide));
        Assert.True(contact is { IsHeard: true, IsSignal: true, IsAir: false });
        Assert.Equal(IntelligenceState.Detected, contact.State);
        float error = Vector2.Distance(new(contact.LastKnownPosition.X, contact.LastKnownPosition.Z), new(land.Position(unit).X, land.Position(unit).Z));
        Assert.InRange(error, 1, Jammer.LocatedCellMeters * .71f);
        Assert.False(land.Knowledge.IsEntityCurrentlyIdentified(BlueSide, unit));

        // From farther away nobody notices it.
        var far = new StrikeDroneTests.Land();
        far.Jam(far.Add(UnitIds.JammingVehicle, Home + new Vector3(610, 0, 0), Red));
        far.Add(UnitIds.RifleSquad, Home, Blue);
        far.Run(4 * Second);
        Assert.Empty(far.Knowledge.CaptureContacts(BlueSide));
    }

    [Fact]
    public void ArtilleryHitsTheLocatedAreaWithoutSeeingTheVehicle()
    {
        using var field = new WeaponSetupTests.Field();
        EntityId unit = field.Unit(UnitIds.JammingVehicle, Red, new(150, 0, -35)), gun = field.Unit(UnitIds.MobileArtillery, Blue, new(-160, 0, -35));
        field.Entities.SetComponent(unit, field.Entities.GetComponent<Jammer>(unit) with { Wanted = true });
        field.Run(4 * Second);
        IntelligenceContact contact = field.Match.Intelligence.CaptureContacts(BlueSide).Single(static known => known.IsHeard);
        Assert.Equal(IntelligenceState.Detected, contact.State);
        field.Order(new FireMissionCommand(Blue, [gun], contact.ContactKey, 4, field.Now));
        field.Run(25 * Second);
        Assert.True(!field.Entities.IsAlive(unit) || field.Health(unit) < field.FullHealth(unit));
    }

    [Fact]
    public void AboutHalfOfTheGuidedMissilesMiss()
    {
        const int Missiles = 24;
        int lost = 0;
        using var field = new WeaponSetupTests.Field();
        EntityId tank = field.Unit(UnitIds.MainBattleTank, Red, new(110, 0, 25)), jammer = field.Unit(UnitIds.JammingVehicle, Red, new(110, 0, 60));
        field.Entities.SetComponent(jammer, field.Entities.GetComponent<Jammer>(jammer) with { Wanted = true });
        foreach (EntityId unit in (EntityId[])[tank, field.Unit(UnitIds.ScoutVehicle, Blue, new(20, 0, 45))]) field.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        field.Entities.AddComponent(tank, new KeepsSmoke());
        EntityId team = field.Unit(UnitIds.AntiTankTeam, Blue, new(-60, 0, 25));
        field.Aim(team, Vector3.UnitX);
        field.Run(4 * Second);
        SimulationTick last = default;
        for (int shot = 0; shot < Missiles;)
        {
            field.Run(1);
            HealthState health = field.Entities.GetComponent<HealthState>(tank);
            field.Entities.SetComponent(tank, HealthState.Full(health.Maximum));
            AmmunitionState ammunition = field.Entities.GetComponent<AmmunitionState>(team);
            field.Match.Inventories.Add(ammunition.InventoryId, ResourceIds.Ammunition, field.Match.Inventories.GetAddableQuantity(ammunition.InventoryId, ResourceIds.Ammunition, 100));
            MissileReport report = field.Entities.GetComponent<MissileReport>(team);
            if (report.EndedAt == last) { Assert.True(field.Now.Value < 12_000); continue; }
            last = report.EndedAt;
            shot++;
            if (report.Loss == MissileLoss.Jammed) lost++;
            else Assert.Equal(MissileLoss.None, report.Loss);
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{lost} of {Missiles} missed");
        Assert.InRange(lost, Missiles / 5, Missiles * 3 / 4);
    }

    [Fact]
    public void TheSwitchSurvivesSaveAndReplayAndBelongsToItsOwner()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7709);
        MatchComposition basis = settings.Composition;
        EntityId unit = default;
        MatchComposition composition = basis with { Key = "jamming-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player == Blue)
                unit = factory.Create(content.Units[UnitIds.JammingVehicle], entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14), Blue);
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        original.Simulation.SubmitCommand(new SwitchJammerCommand(Blue, [unit], true, original.Simulation.CurrentTick), original.Simulation.CurrentTick.Next());
        var foreign = new SwitchJammerCommand(Red, [unit], false, original.Simulation.CurrentTick);
        original.Simulation.SubmitCommand(foreign, original.Simulation.CurrentTick.Next());
        original.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        Assert.Equal((0, 1), (foreign.AcceptedTargetCount, foreign.RejectedTargetCount));
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        var ends = new HashSet<string>();
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored])
        {
            Assert.Equal(JammerStatus.Starting, runtime.Simulation.Entities.GetComponent<Jammer>(unit).Status);
            runtime.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
            Assert.True(runtime.Simulation.Entities.GetComponent<Jammer>(unit).IsActive);
            ends.Add(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
        }

        Assert.Single(ends);
    }

    [Fact]
    public void ItComesFromTheVehicleFactoryAfterTheResearch()
    {
        UnitDefinition unit = Units[UnitIds.JammingVehicle];
        Assert.Equal((UnitProductionCapability.Vehicle, TechnologyCapabilityIds.UnmannedSystems), (unit.RequiredProductionCapability, unit.RequiredTechnologyCapability));
        Assert.False(unit.WeaponId.IsSpecified);
    }

    private static JammerStatus Status(StrikeDroneTests.Land land, EntityId unit) => land.Entities.GetComponent<Jammer>(unit).Status;
}
