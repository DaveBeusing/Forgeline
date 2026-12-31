using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AirDefenceTeamTests
{
    private const int Second = FixedTickClock.DefaultTicksPerSecond;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly UnitDefinition Team = DirectorateContent.CreateUnitCatalog()[UnitIds.AirDefenceTeam];
    private static readonly WeaponDefinition Missile = DirectorateContent.CreateWeaponCatalog().GetRequired(DirectorateContent.WeaponIds.ShoulderMissile);

    [Fact]
    public void ItCarriesFourMissilesForTheAirOnly()
    {
        Assert.Equal(4, Team.AmmunitionCapacity / Missile.AmmunitionPerShot);
        Assert.Equal(TargetClassMask.Air, Missile.Effectiveness.ValidTargets);
        Assert.Equal(UnitGroup.Infantry, UnitGroups.Of(Team));
        Assert.True(FirePolicyRules.ReachesAir(DirectorateContent.CreateWeaponCatalog(), Team.WeaponId));
    }

    [Fact]
    public void ItLocksOnForTwoSecondsBeforeEveryMissile()
    {
        using var field = new FortificationTests.Field();
        EntityId team = Squad(field), target = Hover(field, field.Position(team) + new Vector3(0, 45, 150));
        List<int> shots = [];
        float best = 0;
        for (int tick = 0; tick < 50 * Second; tick++)
        {
            double before = Ammunition(field, team);
            field.Run(1);
            SeekerLock held = field.Entities.GetComponent<SeekerLock>(team);
            if (held.Progress(Missile.Seeker!, field.Match.Simulation.CurrentTick) is { } progress && shots.Count == 0) best = MathF.Max(best, progress);
            if (Ammunition(field, team) < before) shots.Add(tick);
        }
        Assert.Equal(4, shots.Count);
        Assert.InRange(shots[0], 2 * Second, 4 * Second);
        Assert.Equal(1, best, .05f);
        // Eight seconds for a new tube and two for the seeker. The rank from the hits makes the crew a little faster.
        for (int shot = 1; shot < 4; shot++) Assert.InRange(shots[shot] - shots[shot - 1], 9 * Second, 10 * Second + 5);
        Assert.Equal(10_000 - 4 * 110, field.Entities.GetComponent<HealthState>(target).Current, 1.0);
        Assert.Equal(0, field.Entities.GetComponentCount<SeekingMissile>());
    }

    [Fact]
    public void ItNeverLocksOnToWhatItsSideHasNotDetected()
    {
        using var field = new FortificationTests.Field();
        EntityId team = Squad(field);
        // In range, but further away than the team can see.
        EntityId target = Hover(field, field.Position(team) + new Vector3(0, 45, 300));
        for (int tick = 0; tick < 8 * Second; tick++)
        {
            field.Run(1);
            Assert.False(field.Entities.GetComponent<SeekerLock>(team).Target.IsValid);
        }
        Watch(field, target);
        field.Run(6 * Second);
        Assert.True(Ammunition(field, team) < Team.AmmunitionCapacity);
    }

    [Theory]
    [InlineData(FirePolicy.FireAtWill, 380, true)]
    [InlineData(FirePolicy.HoldForAir, 380, false)]
    [InlineData(FirePolicy.HoldForAir, 270, true)]
    [InlineData(FirePolicy.HoldFire, 270, false)]
    public void HoldForAirWaitsUntilTheTargetIsInTheInnerTwoThirds(FirePolicy policy, float distance, bool fires)
    {
        using var field = new FortificationTests.Field();
        EntityId team = Squad(field);
        field.Entities.SetComponent(team, new FirePolicyState(policy));
        Watch(field, Hover(field, field.Position(team) + new Vector3(0, 45, distance)));
        field.Run(6 * Second);
        Assert.Equal(fires, Ammunition(field, team) < Team.AmmunitionCapacity);
        Assert.Equal(fires, field.Entities.GetComponent<SeekerLock>(team).Target.IsValid);
    }

    [Fact]
    public void ItDoesNotReachWhatFliesHigh()
    {
        using var field = new FortificationTests.Field();
        EntityId team = Squad(field), target = Hover(field, field.Position(team) + new Vector3(0, 190, 40));
        // Nothing moves it any more, so it stays at this height.
        field.Entities.RemoveComponent<AirMovement>(target);
        Watch(field, target);
        field.Run(5 * Second);
        Assert.Equal(Team.AmmunitionCapacity, Ammunition(field, team));
        Assert.Equal(FireObstacle.TooHigh, field.Match.Services.FireObstacles!.Find(field.Entities, field.Match.Simulation.CurrentTick, team, target).Obstacle);
    }

    [Fact]
    public void ItLeavesTargetsOnTheGroundAlone()
    {
        using var field = new FortificationTests.Field();
        EntityId team = Squad(field), truck = field.Unit(UnitIds.CargoTruck, field.VisibleFrom(team, 80), Red);
        field.Submit(new AttackCommand(Blue, [team], truck, field.Match.Simulation.CurrentTick));
        field.Run(6 * Second);
        Assert.Equal(Team.AmmunitionCapacity, Ammunition(field, team));
    }

    [Fact]
    public void ItHasToStandToLockOn()
    {
        using var field = new FortificationTests.Field();
        EntityId team = Squad(field);
        Watch(field, Hover(field, field.Position(team) + new Vector3(0, 45, 150)));
        field.Submit(new MoveEntitiesCommand(Blue, [team], field.Center + new Vector3(0, 0, 60), field.Match.Simulation.CurrentTick));
        field.Run(Second);
        for (int tick = 0; tick < 4 * Second; tick++)
        {
            field.Run(1);
            Assert.Null(field.Entities.GetComponent<SeekerLock>(team).Progress(Missile.Seeker!, field.Match.Simulation.CurrentTick));
        }
        Assert.Equal(Team.AmmunitionCapacity, Ammunition(field, team));
        field.Run(12 * Second);
        Assert.True(Ammunition(field, team) < Team.AmmunitionCapacity);
    }

    [Fact]
    public void ItFiresOutOfAnOpenVehicle()
    {
        using var field = new FortificationTests.Field();
        EntityId team = Squad(field), vehicle = field.Unit(UnitIds.PatrolVehicle, field.Center + new Vector3(6, 0, 0), Blue);
        field.Submit(new MoveEntitiesCommand(Blue, [team, vehicle], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Transport = TransportOrder.Board }));
        field.Run(8 * Second);
        Assert.True(field.Entities.HasComponent<Passenger>(team));
        Watch(field, Hover(field, field.Position(vehicle) + new Vector3(0, 45, 150)));
        field.Run(8 * Second);
        Assert.True(Ammunition(field, team) < Team.AmmunitionCapacity);
    }

    [Fact]
    public void ItFiresOutOfAHouse()
    {
        using var town = new SolidObstacleTests.Town("house_row", 0, reach: 10);
        EntityId team = town.Unit(UnitIds.AirDefenceTeam, Blue, new(0, 0, 25));
        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [team], town.Ground(default), town.Match.Simulation.CurrentTick,
            shape: new() { Enter = GarrisonPlace.OfHouse(0) }), town.Match.Simulation.CurrentTick.Next());
        town.Run(15 * Second);
        Assert.True(town.Entities.HasComponent<Garrison>(team));
        EntityId target = Hover(town.Entities, town.Position(team) + new Vector3(0, 45, 120));
        town.Run(10 * Second);
        Assert.True(town.Health(target) < 10_000);
    }

    [Fact]
    public void ItFiresOutOfATrench()
    {
        using var field = new FortificationTests.Field();
        field.Build(BuildingIds.Trench, field.Center);
        EntityId team = Squad(field), target = Hover(field, field.Position(team) + new Vector3(0, 45, 150));
        Assert.True(field.Match.Services.Cover.ProtectionAt(field.Position(team)).DamageMultiplier < 1);
        field.Run(6 * Second);
        Assert.True(field.Entities.GetComponent<HealthState>(target).Current < 10_000);
    }

    [Fact]
    public void AMissileInFlightSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7565);
        MatchComposition basis = settings.Composition;
        MatchComposition composition = basis with { Key = "seeking-missile-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14);
            factory.Create(content.Units[UnitIds.AirDefenceTeam], place, Blue);
            factory.Create(content.Units[UnitIds.ReconDrone], place + new Vector3(0, 0, 90), Red);
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        for (int tick = 0; tick < 400 && original.Simulation.Entities.GetComponentCount<SeekingMissile>() == 0; tick++) original.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        Assert.Equal(1, original.Simulation.Entities.GetComponentCount<SeekingMissile>());
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            runtime.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
            Assert.Equal(0, runtime.Simulation.Entities.GetComponentCount<SeekingMissile>());
        }
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
    }

    [Fact]
    public void TwoTeamsDriveOffAHelicopter()
    {
        using var field = new FortificationTests.Field();
        EntityId team = Squad(field), other = field.Unit(UnitIds.AirDefenceTeam, field.Center + new Vector3(20, 0, 0), Blue);
        EntityId target = Hover(field, field.Position(team) + new Vector3(0, 45, 150));
        // More than any helicopter has. Below a third it smokes, is slow and has to turn back.
        field.Entities.SetComponent(target, new HealthState(600, 600));
        field.Run(30 * Second);
        Assert.True(!field.Entities.IsAlive(target) || field.Entities.GetComponent<HealthState>(target).Fraction < .33);
        Assert.True(field.Entities.IsAlive(team) && field.Entities.IsAlive(other));
    }

    private static EntityId Squad(FortificationTests.Field field) => field.Unit(UnitIds.AirDefenceTeam, field.Center, Blue);

    private static double Ammunition(FortificationTests.Field field, EntityId unit) =>
        field.Match.Inventories.GetQuantity(field.Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition);

    /// <summary>Somebody of the own side sees the target.</summary>
    private static void Watch(FortificationTests.Field field, EntityId target)
    {
        EntityId eyes = field.Entities.CreateEntity();
        field.Entities.AddComponent(eyes, new WorldTransform(field.Position(target) + new Vector3(0, 5, 20), Quaternion.Identity, Vector3.One));
        field.Entities.AddComponent(eyes, new VisualSensorState(new((uint)Blue.Value), 100));
        field.Run(2);
    }

    /// <summary>A helicopter that stays in place and takes many hits.</summary>
    private static EntityId Hover(FortificationTests.Field field, Vector3 place) => Hover(field.Entities, place);

    private static EntityId Hover(EntityRegistry entities, Vector3 place)
    {
        EntityId unit = entities.CreateEntity();
        entities.AddComponent(unit, new WorldTransform(place, Quaternion.Identity, Vector3.One));
        entities.AddComponent(unit, new Combatant(new((uint)Red.Value)));
        entities.AddComponent(unit, new HealthState(10_000, 10_000));
        entities.AddComponent(unit, new Targetable(TargetClass.Helicopter));
        entities.AddComponent(unit, AirMovementTests.Hovering);
        entities.AddComponent(unit, AirMovementState.At(place));
        entities.AddComponent(unit, new IntelligenceSignature(new((uint)Red.Value), 1));
        entities.AddComponent(unit, new SpatialPresence(Vector3.One, new SpatialEntryMetadata((uint)Red.Value, 0, SpatialMobility.Airborne)));
        return unit;
    }
}
