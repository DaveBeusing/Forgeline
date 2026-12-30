using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// How much of a hit gets through armour, buildings and cover. The simulation decides hits with it, and the interface asks
/// the same rules what a shot would do.
/// </summary>
public sealed class HitDamageRules(WeaponCatalog? weapons, ArmorCatalog? armor, ArtilleryWeaponCatalog? artilleryWeapons, CoverMap cover)
{
    /// <summary>
    /// Cover reduces direct damage to infantry from its own side, and shell fragments only in trenches and craters.
    /// Structures, vehicles and untyped developer damage are excluded.
    /// </summary>
    /// <returns>False if the hit does not reach the target at all.</returns>
    public bool TryResolve(EntityRegistry entities, EntityId target, WeaponId weapon, in DamagePayload damage, Vector3 incomingDirection, bool fromUnit,
        out DamagePayload resolved, out ArmorDamageResult? armorResult)
    {
        ArgumentNullException.ThrowIfNull(entities);
        armorResult = null;
        resolved = damage;
        // Falling walls hurt whoever is under them, whatever the armor.
        if (weapon != WeaponId.None && entities.TryGetComponent(target, out ArmorState armorState))
        {
            if (armor is null)
                throw new InvalidOperationException("Armored combatants require an armor catalog during damage resolution.");
            if (!entities.TryGetComponent(target, out WorldTransform transform))
                throw new InvalidOperationException($"Armored entity {target} has no authoritative world transform.");
            WeaponEffectiveness effectiveness = ResolveEffectiveness(weapon);
            ArmorDamageResult result = ArmorDamageResolver.Resolve(damage, effectiveness, armor.GetRequired(armorState.ProfileId),
                ArmorFacing.Classify(transform.Rotation, incomingDirection));
            armorResult = result;
            resolved = result.AppliedDamage > 0 ? new DamagePayload(result.AppliedDamage) : default;
        }

        ArtilleryWeaponDefinition? artillery = null;
        bool shell = artilleryWeapons?.TryGet(weapon, out artillery) == true;
        if (!fromUnit || weapons is null || !shell && !weapons.TryGet(weapon, out _) ||
            !entities.TryGetComponent(target, out Targetable targetable) || targetable.Class != TargetClass.Infantry ||
            !entities.TryGetComponent(target, out WorldTransform pose)) return true;
        // A shell that bursts on a building reaches the squads inside through the building, see GarrisonSystem.
        if (shell && entities.HasComponent<Garrison>(target)) return false;
        double multiplier = shell ? artillery!.ReachesBehindCover ? 1 : cover.FragmentMultiplierAt(pose.Position) : Protection(entities, target, pose.Position, incomingDirection);
        if (shell && multiplier < 1) multiplier *= artillery!.EntrenchedDamageMultiplier;
        if (multiplier < 1 && resolved.Amount > 0) resolved = new DamagePayload(resolved.Amount * multiplier);
        return true;
    }

    internal double Protection(EntityRegistry entities, EntityId unit, Vector3 position, Vector3 direction) =>
        entities.HasComponent<Garrison>(unit) ? GarrisonRules.DamageShare(entities, unit, direction) : cover.ProtectionAt(position, direction).DamageMultiplier;

    private WeaponEffectiveness ResolveEffectiveness(WeaponId weapon)
    {
        if (weapon == DirectorateContent.WeaponIds.FallingWreck) return FallingWreckSystem.Effectiveness;
        if (weapons is not null && weapons.TryGet(weapon, out WeaponDefinition? direct) && direct is not null) return direct.Effectiveness;
        if (artilleryWeapons is not null && artilleryWeapons.TryGet(weapon, out ArtilleryWeaponDefinition? artillery) && artillery is not null)
            return artillery.Effectiveness;
        throw new KeyNotFoundException($"Unknown weapon definition '{weapon}' during armored damage resolution.");
    }
}
