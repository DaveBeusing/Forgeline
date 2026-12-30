using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;

namespace ForgeLine.Game;

internal static class FirePolicyRules
{
    public static TargetClass? ClassOf(EntityRegistry entities, EntityId target) =>
        entities.TryGetComponent(target, out Targetable targetable) ? targetable.Class : null;

    /// <summary>The fire policy that counts for a unit. Squads inside a vehicle follow the vehicle, because nobody can give them orders.</summary>
    public static FirePolicyState PolicyOf(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(TransportRules.Outside(entities, unit), out FirePolicyState policy) ? policy : FirePolicyState.FireAtWill;

    /// <summary>
    /// The policies for air defence are there for weapons that reach everything in the air. Rifles that sometimes hit a
    /// drone would only fall silent with them.
    /// </summary>
    public static bool ReachesAir(WeaponCatalog weapons, WeaponId weapon) =>
        (weapons.GetRequired(weapon).Effectiveness.ValidTargets & TargetClassMask.Air) == TargetClassMask.Air;

    public static FirePolicy PolicyOf(PlayerTacticalActionOperation operation) => operation switch
    {
        PlayerTacticalActionOperation.HoldFire => FirePolicy.HoldFire,
        PlayerTacticalActionOperation.ReturnFire => FirePolicy.ReturnFire,
        PlayerTacticalActionOperation.AirOnly => FirePolicy.AirOnly,
        PlayerTacticalActionOperation.HoldForAir => FirePolicy.HoldForAir,
        _ => FirePolicy.FireAtWill
    };
}
