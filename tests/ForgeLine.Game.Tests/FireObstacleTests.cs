using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class FireObstacleTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void EveryRejectionReasonHasItsWords()
    {
        foreach (TargetRejectionReason reason in Enum.GetValues<TargetRejectionReason>())
            Assert.Equal(reason == TargetRejectionReason.None, FireObstacleFinder.Of(reason) == FireObstacle.None);
        Assert.Throws<ArgumentOutOfRangeException>(() => FireObstacleFinder.Of((TargetRejectionReason)200));
    }

    [Fact]
    public void EveryReasonIsFoundInTheOrderInWhichThePlayerCanHelp()
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 3000);
        EntityId tank = town.Unit(UnitIds.MainBattleTank, Blue, new(-45, 0, 0));
        EntityId behind = town.Unit(UnitIds.MainBattleTank, Red, new(45, 0, 0));
        foreach (EntityId unit in (EntityId[])[tank, behind]) town.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        FireObstacle Reason(EntityId target) => town.Match.Services.FireObstacles.Find(town.Entities, town.Match.Simulation.CurrentTick, tank, target).Obstacle;

        // Nothing is told about an enemy that nobody sees.
        town.Run(3);
        Assert.Equal(FireObstacle.NotIdentified, Reason(behind));
        EntityId scout = town.Unit(UnitIds.ScoutVehicle, Blue, new(45, 0, -40));
        town.Entities.SetComponent(scout, new FirePolicyState(FirePolicy.HoldFire));
        town.Run(3);
        Assert.Equal(FireObstacle.HoldsFire, Reason(behind));
        town.Entities.SetComponent(tank, FirePolicyState.FireAtWill);
        Assert.Equal(FireObstacle.NoLineOfFire, Reason(behind));
        Assert.Equal(FireObstacle.Friendly, Reason(scout));

        // Farther away than the gun reaches, but seen by the scout.
        WorldTransform there = town.Entities.GetComponent<WorldTransform>(tank);
        WeaponDefinition gun = town.Match.Services.Weapons.GetRequired(town.Entities.GetComponent<WeaponState>(tank).WeaponId);
        Vector3 away = Vector3.Normalize(there.Position - town.Position(behind));
        town.Entities.SetComponent(tank, there with { Position = town.Position(behind) + away * (gun.RangeMeters + 37) });
        FireReport far = town.Match.Services.FireObstacles.Find(town.Entities, town.Match.Simulation.CurrentTick, tank, behind);
        Assert.Equal(FireObstacle.OutOfRange, far.Obstacle);
        Assert.Equal(37, far.MetersTooFar, 1);

        SimulationTick now = town.Match.Simulation.CurrentTick;
        town.Entities.AddComponent(tank, new SuppressionState(1, SuppressionLevel.Pinned, now, now));
        Assert.Equal(FireObstacle.Pinned, Reason(behind));
        Assert.Equal(FireObstacle.Pinned, town.Match.Services.FireObstacles.FindWithoutTarget(town.Entities, tank).Obstacle);
        InventoryId ammunition = town.Entities.GetComponent<AmmunitionState>(tank).InventoryId;
        Assert.True(town.Match.Inventories.Remove(ammunition, ResourceIds.Ammunition, town.Match.Inventories.GetAvailableQuantity(ammunition, ResourceIds.Ammunition)).Succeeded);
        Assert.Equal(FireObstacle.NoAmmunition, Reason(behind));
        Assert.Equal(FireObstacle.NoAmmunition, town.Match.Services.FireObstacles.FindWithoutTarget(town.Entities, tank).Obstacle);

        Targetable kind = town.Entities.GetComponent<Targetable>(behind);
        TargetClass immune = Enum.GetValues<TargetClass>().First(item => !gun.Effectiveness.CanEngage(item));
        town.Entities.SetComponent(behind, new Targetable(immune));
        Assert.Equal(FireObstacle.CannotHurt, Reason(behind));
        town.Entities.SetComponent(behind, kind);
        HealthState health = town.Entities.GetComponent<HealthState>(behind);
        town.Entities.SetComponent(behind, new HealthState(0, health.Maximum));
        Assert.Equal(FireObstacle.TargetGone, Reason(behind));
        town.Entities.RemoveComponent<HealthState>(behind);
        Assert.Equal(FireObstacle.NotATarget, Reason(behind));
    }

    [Fact]
    public void AReadyTankHasNoObstacleAndReloadsAfterItsShot()
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 3000);
        EntityId tank = town.Unit(UnitIds.MainBattleTank, Blue, new(-45, 0, 60));
        EntityId enemy = town.Unit(UnitIds.MainBattleTank, Red, new(45, 0, 60));
        FireObstacle Reason() => town.Match.Services.FireObstacles.Find(town.Entities, town.Match.Simulation.CurrentTick, tank, enemy).Obstacle;
        foreach (EntityId unit in (EntityId[])[tank, enemy]) town.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        town.Run(3);
        town.Entities.SetComponent(tank, FirePolicyState.FireAtWill);
        Assert.Equal(FireObstacle.None, Reason());
        SimulationTick now = town.Match.Simulation.CurrentTick;
        town.Entities.SetComponent(tank, town.Entities.GetComponent<WeaponState>(tank) with { ReloadUntilTick = new(now.Value + 20) });
        Assert.Equal(FireObstacle.Reloading, Reason());
    }
}
