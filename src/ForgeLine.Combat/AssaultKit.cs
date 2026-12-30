using ForgeLine.Simulation;

namespace ForgeLine.Combat;

/// <summary>What a squad carries to storm positions. Only units that have it throw grenades and place charges.</summary>
/// <param name="Grenade">The shell of the hand grenade in the catalog of indirect weapons.</param>
/// <param name="Skill">Strength in a fight inside a building, compared with a rifle squad of the same health.</param>
/// <param name="StormDamage">Health that its grenades cost the defenders in total when it enters a building.</param>
/// <param name="ChargeTicks">Time next to an obstacle until the charge goes off.</param>
/// <param name="ChargeDamage">Damage to a wall, a weapon position or a bunker. Wire and mines disappear in any case.</param>
/// <param name="ChargeAmmunition">Ammunition that a charge uses up.</param>
public sealed record AssaultKit(
    WeaponId Grenade, double Skill, double StormDamage, uint ChargeTicks, double ChargeDamage, double ChargeAmmunition)
{
    public bool IsValid => Grenade.IsSpecified && double.IsFinite(Skill) && Skill > 0 && double.IsFinite(StormDamage) && StormDamage >= 0 &&
        ChargeTicks > 0 && double.IsFinite(ChargeDamage) && ChargeDamage > 0 && double.IsFinite(ChargeAmmunition) && ChargeAmmunition >= 0;
}

/// <summary>The <see cref="AssaultKit"/> of a squad in a match, and when it can throw the next grenade.</summary>
public readonly record struct AssaultKitState(
    WeaponId Grenade, double Skill, double StormDamage, uint ChargeTicks, double ChargeDamage, double ChargeAmmunition, SimulationTick NextThrowTick)
{
    public AssaultKitState(AssaultKit kit) : this(kit?.Grenade ?? throw new ArgumentNullException(nameof(kit)), kit.Skill, kit.StormDamage,
        kit.ChargeTicks, kit.ChargeDamage, kit.ChargeAmmunition, default) { }
}
