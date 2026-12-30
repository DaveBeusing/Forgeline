using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AirDefencePolicyTests
{
    private static readonly PlayerId Player = new(1);

    [Theory]
    [InlineData(FirePolicy.FireAtWill, true, true, true)]
    [InlineData(FirePolicy.AirOnly, false, true, true)]
    [InlineData(FirePolicy.HoldForAir, false, true, false)]
    [InlineData(FirePolicy.HoldFire, false, false, false)]
    public void PolicyDecidesWhatIsShotAt(FirePolicy policy, bool ground, bool near, bool far)
    {
        Assert.Equal(ground, Opens(policy, TargetClass.LightVehicle, 100));
        Assert.Equal(near, Opens(policy, TargetClass.Drone, 190));
        Assert.Equal(far, Opens(policy, TargetClass.Helicopter, 210));
    }

    [Fact]
    public void AnOpenedFightGoesOnWhileTheTargetIsInRange()
    {
        var range = new Range(FirePolicy.HoldForAir);
        EntityId target = range.Stand(new(150, 50, 0), new(2), TargetClass.Aircraft);
        range.Simulation.AdvanceOneTick();
        Assert.Equal(target, range.Target);
        range.Place(target, new(280, 50, 0));
        range.Simulation.AdvanceOneTick();
        Assert.Equal(target, range.Target);
        range.Place(target, new(320, 50, 0));
        range.Simulation.AdvanceOneTick();
        Assert.False(range.Target.IsValid);
    }

    [Fact]
    public void WeaponsThatReachOnlyTheGroundKeepTheirPolicy()
    {
        using MatchRuntime match = EngagementPolicyTests.Create();
        EntityId unit = match.GetBase(Player).StartingUnits.First(match.Simulation.Entities.HasComponent<FirePolicyState>);
        PlayerTacticalActionCommand command = PlayerTacticalActionCommand.SetFirePolicy(Player, [unit], FirePolicy.AirOnly,
            match.Simulation.CurrentTick, match.Intelligence, match.Services.Weapons, match.Services.ArtilleryWeapons);
        Assert.Equal(PlayerTacticalActionOperation.AirOnly, command.Operation);
        match.Simulation.SubmitCommand(command, match.Simulation.CurrentTick.Next());
        match.Simulation.AdvanceOneTick();
        Assert.Equal(1, command.RejectedTargetCount);
        Assert.Equal(PlayerTacticalActionFailureReason.NoEligibleUnits, command.FailureReason);
        Assert.Equal(FirePolicy.FireAtWill, match.Simulation.Entities.GetComponent<FirePolicyState>(unit).Policy);

        using MatchRuntime replayed = MatchPersistenceService.PlayReplay(MatchPersistenceSerializer.DeserializeReplay(
            MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(match))));
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(match).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
    }

    private static bool Opens(FirePolicy policy, TargetClass target, float distance)
    {
        var range = new Range(policy);
        range.Stand(new(distance, 0, 0), new(2), target);
        range.Simulation.AdvanceOneTick();
        return range.Target.IsValid;
    }

    private sealed class Range
    {
        private readonly EntityId _gun;

        public Range(FirePolicy policy)
        {
            var weapons = new WeaponCatalog();
            weapons.Add(new WeaponDefinition(new(91), 300, 2, 1, new DamagePayload(10), WeaponDeliveryModel.Hitscan));
            Simulation.RegisterSystem(new TargetAcquisitionSystem(weapons));
            _gun = Stand(default, new(1), TargetClass.LightVehicle);
            Simulation.Entities.AddComponent(_gun, new WeaponState(new(91), EntityId.Invalid));
            Simulation.Entities.AddComponent(_gun, new FirePolicyState(policy));
        }

        public SimulationCoordinator Simulation { get; } = new(ticksPerSecond: 20);
        public EntityId Target => Simulation.Entities.GetComponent<WeaponState>(_gun).Target;

        public EntityId Stand(Vector3 position, FactionId faction, TargetClass target)
        {
            EntityId unit = Simulation.Entities.CreateEntity();
            Simulation.Entities.AddComponent(unit, new WorldTransform(position, Quaternion.Identity, Vector3.One));
            Simulation.Entities.AddComponent(unit, new Combatant(faction));
            Simulation.Entities.AddComponent(unit, new HealthState(100, 100));
            Simulation.Entities.AddComponent(unit, new Targetable(target));
            return unit;
        }

        public void Place(EntityId unit, Vector3 position) =>
            Simulation.Entities.SetComponent(unit, new WorldTransform(position, Quaternion.Identity, Vector3.One));
    }
}
