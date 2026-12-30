using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What the next hit of a unit would do to an enemy where both stand now.</summary>
/// <param name="RawDamage">Damage of the weapon without armour and cover.</param>
/// <param name="Damage">What gets through.</param>
/// <param name="Zone">The side of a vehicle that the shot would meet.</param>
/// <param name="Protection">The share of the damage that cover or a building leaves over. 1 without cover.</param>
public readonly record struct ShotForecast(float DistanceMeters, double RawDamage, double Damage, ArmorZone? Zone, double ArmorValue, double Protection);

/// <summary>Asks the rules of the simulation about one shot. Only enemies that the own side identifies right now get an answer.</summary>
public sealed class ShotForecaster(WeaponCatalog weapons, HitDamageRules rules, FactionIntelligenceStore intelligence)
{
    public ShotForecast? Find(EntityRegistry entities, EntityId unit, EntityId target)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (!entities.IsAlive(unit) || !entities.TryGetComponent(unit, out Combatant own) || !intelligence.IsEntityCurrentlyIdentified(own.Faction, target) ||
            !entities.IsAlive(target) || !entities.TryGetComponent(target, out Combatant enemy) || enemy.Faction == own.Faction ||
            !entities.TryGetComponent(unit, out WeaponState state) || !weapons.TryGet(state.WeaponId, out WeaponDefinition? weapon) || weapon is null ||
            !entities.TryGetComponent(unit, out WorldTransform from) || !entities.TryGetComponent(target, out WorldTransform to)) return null;
        if (entities.TryGetComponent(target, out Targetable targetable) && !GarrisonRules.CanFight(entities, weapon.Effectiveness, target, targetable.Class)) return null;
        Vector3 delta = to.Position - from.Position;
        float distance = delta.Length();
        Vector3 direction = distance > .001f ? delta / distance : Vector3.Transform(Vector3.UnitZ, from.Rotation);
        rules.TryResolve(entities, target, weapon.Id, weapon.Damage, direction, true, out DamagePayload damage, out ArmorDamageResult? armor);
        double unprotected = armor?.AppliedDamage ?? weapon.Damage.Amount;
        return new(distance, weapon.Damage.Amount, damage.Amount, armor?.Zone, armor?.ArmorValue ?? 0, unprotected > 0 ? damage.Amount / unprotected : 1);
    }
}
