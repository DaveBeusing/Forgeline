using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;

namespace ForgeLine.Game;

internal static class FirePolicyRules
{
    public static TargetClass? ClassOf(EntityRegistry entities, EntityId target) =>
        entities.TryGetComponent(target, out Targetable targetable) ? targetable.Class : null;

    /// <summary>Weapons that never hit air targets would fall silent for good with an air-defence policy.</summary>
    public static bool ReachesAir(WeaponCatalog weapons, WeaponId weapon) =>
        (weapons.GetRequired(weapon).Effectiveness.ValidTargets & TargetClassMask.Air) != 0;

    public static FirePolicy PolicyOf(PlayerTacticalActionOperation operation) => operation switch
    {
        PlayerTacticalActionOperation.HoldFire => FirePolicy.HoldFire,
        PlayerTacticalActionOperation.ReturnFire => FirePolicy.ReturnFire,
        PlayerTacticalActionOperation.AirOnly => FirePolicy.AirOnly,
        PlayerTacticalActionOperation.HoldForAir => FirePolicy.HoldForAir,
        _ => FirePolicy.FireAtWill
    };
}
