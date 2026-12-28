using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class ArmorResultEventTests
{
    [Theory]
    [InlineData(double.Epsilon, 0)]
    [InlineData(20, 20)]
    [InlineData(100, 100)]
    public void ResolvedDamageEventRetainsArmorEvenWhenTheShotIsFullyStopped(double penetration, double expectedDamage)
    {
        var simulation = new SimulationCoordinator();
        var runtime = new CombatRuntime();
        var weapons = new WeaponCatalog();
        var armor = new ArmorCatalog();
        var weapon = new WeaponDefinition(new(1), 100, 20, 1, new DamagePayload(100), WeaponDeliveryModel.Hitscan,
            effectiveness: new WeaponEffectiveness(TargetClassMask.ArmoredVehicle, penetration));
        weapons.Add(weapon);
        armor.Add(new(new(1), 100, 200, 50, 25));
        simulation.RegisterSystem(new CombatDamageResolutionSystem(runtime, weapons, armor));
        EntityId target = simulation.Entities.CreateEntity();
        EntityId source = simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(target, HealthState.Full(1000));
        simulation.Entities.AddComponent(target, new ArmorState(new(1)));
        simulation.Entities.AddComponent(target, new WorldTransform(Vector3.Zero, Quaternion.Identity, Vector3.One));
        simulation.Entities.AddComponent(target, new FirePolicyState(FirePolicy.ReturnFire));
        runtime.QueueDamage(source, target, default, weapon.Id, Vector3.Zero, -Vector3.UnitZ, new DamagePayload(100));
        simulation.AdvanceOneTick();

        CombatEvent item = Assert.Single(runtime.Events, e => e.Type == CombatEventType.DamageApplied);
        ArmorDamageResult result = Assert.IsType<ArmorDamageResult>(item.ArmorResult);
        Assert.Equal(ArmorZone.Front, result.Zone);
        Assert.Equal(100, result.RawDamage);
        Assert.Equal(100, result.ArmorValue);
        Assert.Equal(penetration, result.Penetration);
        Assert.Equal(expectedDamage, result.AppliedDamage);
        Assert.Equal(expectedDamage, item.Amount);
        Assert.Equal(1000 - expectedDamage, simulation.Entities.GetComponent<HealthState>(target).Current);
        Assert.Equal(expectedDamage > 0 ? 1UL : 0UL, runtime.Metrics.TotalHits);
        Assert.Equal(expectedDamage, runtime.Metrics.TotalDamageApplied);
        Assert.Equal(expectedDamage > 0 ? source : EntityId.Invalid, simulation.Entities.GetComponent<FirePolicyState>(target).RetaliationTarget);

        simulation.AdvanceOneTick();
        Assert.Empty(runtime.Events);
        Assert.Equal(expectedDamage, item.ArmorResult!.Value.AppliedDamage);
    }
}
