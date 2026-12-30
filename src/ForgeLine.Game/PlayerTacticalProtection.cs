using ForgeLine.Combat;
using ForgeLine.Ecs;
using ForgeLine.World;

namespace ForgeLine.Game;

public readonly record struct PlayerTacticalProtectionSummary(
    bool IsInfantry, double DamageMultiplier, string CoverName, string ScreenName);

public static class PlayerTacticalProtection
{
    public static PlayerSelectionSummary Attach(EntityRegistry entities, PlayerId player,
        PlayerSelectionSummary selection, CoverMap cover)
    {
        if (selection.Count != 1 ||
            !entities.TryGetComponent(selection.PrimaryEntity, out ControllableEntity control) || control.Owner != player ||
            !entities.HasComponent<UnitIdentity>(selection.PrimaryEntity) ||
            !entities.TryGetComponent(selection.PrimaryEntity, out WorldTransform pose))
            return selection;
        bool infantry = entities.TryGetComponent(selection.PrimaryEntity, out Targetable target) &&
            target.Class == TargetClass.Infantry;
        var protection = cover.ProtectionAt(pose.Position);
        if (infantry && entities.HasComponent<Garrison>(selection.PrimaryEntity))
            return selection with { TacticalProtection = new PlayerTacticalProtectionSummary(true, GarrisonRules.TryGetBunker(entities, selection.PrimaryEntity, out _) ? GarrisonRules.BunkerFrontDamage : GarrisonRules.DamageMultiplier, "BUILDING", "") };
        string screen = cover.Areas.VisualScreenAt(pose.Position);
        return selection with { TacticalProtection = new PlayerTacticalProtectionSummary(infantry,
            infantry ? protection.DamageMultiplier : 1, cover.NameOf(protection.AreaKey), cover.NameOf(screen)) };
    }
}
