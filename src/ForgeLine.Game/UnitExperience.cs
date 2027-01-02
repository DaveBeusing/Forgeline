using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>What a unit has become through its fights. A new unit has no rank.</summary>
public enum UnitRank : byte { None, Seasoned, Veteran, Elite }

/// <summary>What every rank adds, as shares of the normal value.</summary>
/// <param name="Reload">How much shorter the pause for reloading gets.</param>
/// <param name="Recovery">How much faster suppression fades.</param>
/// <param name="Sight">How much farther the unit sees.</param>
public readonly record struct RankBonus(double Reload, double Recovery, double Sight)
{
    public static RankBonus Default => new(.05, .10, .05);

    public bool IsValid => double.IsFinite(Reload + Recovery + Sight) && Reload is >= 0 and <= .3 && Recovery is >= 0 and <= 1 && Sight is >= 0 and <= 1;
}

/// <summary>The experience of a unit and what it was earned with.</summary>
/// <param name="PerRank">Comes from the definition of the unit.</param>
/// <param name="Points">100 points are as much damage as the unit has health itself.</param>
/// <param name="DamageDealt">Health that the unit took from the enemy.</param>
/// <param name="DamageSurvived">Health that the unit lost to the enemy without being destroyed.</param>
/// <param name="Destroyed">Enemy units and buildings that the unit finished off.</param>
/// <param name="SupportTasks">Points for help to others under fire.</param>
/// <param name="LastHitTick">When the enemy last hurt the unit.</param>
public readonly record struct UnitExperience(RankBonus PerRank, double Points, double DamageDealt, double DamageSurvived, int Destroyed, double SupportTasks, SimulationTick LastHitTick)
{
    public UnitRank Rank => UnitExperienceRules.RankAt(Points);
}

/// <summary>The finished results of one unit, also after its loss.</summary>
public readonly record struct UnitServiceRecord(UnitId Unit, FactionId Side, UnitRank Rank, double Points, double DamageDealt, double DamageSurvived, int Destroyed, bool Lost, EntityId Entity);

/// <summary>The one place that says how units gain experience and what it gives them.</summary>
public static class UnitExperienceRules
{
    public const double SeasonedPoints = 100, VeteranPoints = 250, ElitePoints = 450, MaximumPoints = 600;
    /// <summary>Damage that the unit survives counts half, and damage to anything that cannot fight back a quarter.</summary>
    public const double SurvivedShare = .5, StructureShare = .25;
    /// <summary>For filling up one supply of a unit completely, for one treated squad and for one cleared obstacle.</summary>
    public const double SupplyPoints = 40, TreatmentPoints = 8, ClearingPoints = 15;
    public const uint UnderFireTicks = 10 * FixedTickClock.DefaultTicksPerSecond;
    public const int RecordsPerSide = 3;

    public static UnitRank RankAt(double points) =>
        points >= ElitePoints ? UnitRank.Elite : points >= VeteranPoints ? UnitRank.Veteran : points >= SeasonedPoints ? UnitRank.Seasoned : UnitRank.None;

    public static double PointsFor(UnitRank rank) => rank switch { UnitRank.Elite => ElitePoints, UnitRank.Veteran => VeteranPoints, UnitRank.Seasoned => SeasonedPoints, _ => 0 };

    public static UnitRank RankOf(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out UnitExperience experience) ? experience.Rank : UnitRank.None;

    /// <summary>All bonuses of the unit added up: factors for the reload time, for the recovery from suppression and for sight.</summary>
    public static (double ReloadTime, double Recovery, double Sight) FactorsOf(EntityRegistry entities, EntityId unit)
    {
        if (!entities.TryGetComponent(unit, out UnitExperience experience) || experience.Rank == UnitRank.None) return (1, 1, 1);
        int rank = (int)experience.Rank;
        return (1 - experience.PerRank.Reload * rank, 1 + experience.PerRank.Recovery * rank, 1 + experience.PerRank.Sight * rank);
    }

    public static int ReloadTicks(int ticks, double factor) => ticks <= 1 ? ticks : Math.Max(1, (int)Math.Round(ticks * factor));

    /// <summary>What the unit sees with its rank.</summary>
    public static VisualSensorState SensorOf(EntityRegistry entities, EntityId unit, in VisualSensorState sensor)
    {
        double sight = FactorsOf(entities, unit).Sight;
        return sight == 1 ? sensor : new(sensor.Faction, (float)(sensor.RangeMeters * sight), sensor.UpdateIntervalTicks);
    }

    /// <summary>Damage between two sides teaches both of them. Bridges and hits on the own side teach nothing.</summary>
    internal static void RecordDamage(EntityRegistry entities, EntityId source, EntityId target, double damage, bool destroyed, SimulationTick tick)
    {
        if (damage <= 0 || !entities.TryGetComponent(source, out Combatant attacker) || !entities.TryGetComponent(target, out Combatant victim) ||
            attacker.Faction == victim.Faction || entities.HasComponent<BridgeCombat>(target)) return;
        BuildingAlarm.Record(entities, source, target, tick);
        if (entities.TryGetComponent(source, out UnitExperience dealt) && entities.TryGetComponent(source, out HealthState own))
        {
            double share = entities.HasComponent<UnitIdentity>(target) ? 1 : StructureShare;
            entities.SetComponent(source, Add(dealt, 100 * share * damage / own.Maximum) with { DamageDealt = dealt.DamageDealt + damage, Destroyed = dealt.Destroyed + (destroyed ? 1 : 0) });
        }
        if (!destroyed && entities.TryGetComponent(target, out UnitExperience survived) && entities.TryGetComponent(target, out HealthState health))
            entities.SetComponent(target, Add(survived, 100 * SurvivedShare * damage / health.Maximum) with { DamageSurvived = survived.DamageSurvived + damage, LastHitTick = tick });
    }

    /// <summary>Help teaches only when the helper or the unit that gets the help was under fire in the last seconds.</summary>
    internal static void RecordSupport(EntityRegistry entities, EntityId helper, EntityId helped, double points, SimulationTick tick)
    {
        if (points <= 0 || !entities.TryGetComponent(helper, out UnitExperience experience) || !WasUnderFire(entities, helper, tick) && !WasUnderFire(entities, helped, tick)) return;
        entities.SetComponent(helper, Add(experience, points) with { SupportTasks = experience.SupportTasks + points });
    }

    public static bool WasUnderFire(EntityRegistry entities, EntityId unit, SimulationTick tick) =>
        entities.TryGetComponent(unit, out UnitExperience experience) && Recent(experience.LastHitTick, tick) ||
        entities.TryGetComponent(unit, out SuppressionState suppression) && Recent(suppression.LastImpactTick, tick);

    /// <summary>New soldiers bring no experience, so the squad loses the share that they make up.</summary>
    internal static void Dilute(EntityRegistry entities, EntityId squad, double before, double after)
    {
        if (after > before && entities.TryGetComponent(squad, out UnitExperience experience) && experience.Points > 0)
            entities.SetComponent(squad, experience with { Points = experience.Points * before / after });
    }

    public static bool TryRecord(EntityRegistry entities, EntityId unit, bool lost, out UnitServiceRecord record)
    {
        record = default;
        if (!entities.TryGetComponent(unit, out UnitExperience experience) || experience.DamageDealt + experience.DamageSurvived + experience.SupportTasks <= 0 ||
            !entities.TryGetComponent(unit, out UnitIdentity identity) || !entities.TryGetComponent(unit, out Combatant side)) return false;
        record = new(identity.UnitId, side.Faction, experience.Rank, experience.Points, experience.DamageDealt, experience.DamageSurvived, experience.Destroyed, lost, unit);
        return true;
    }

    /// <summary>The best units of a side, living and lost.</summary>
    public static IReadOnlyList<UnitServiceRecord> BestOf(EntityRegistry entities, IEnumerable<UnitServiceRecord> lost, FactionId side)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(lost);
        var records = lost.Where(record => record.Side == side).ToList();
        foreach (EntityId unit in entities.Query<UnitExperience>(QueryIterationOrder.StableByEntityIndex))
            if (TryRecord(entities, unit, lost: false, out UnitServiceRecord record) && record.Side == side) records.Add(record);
        return Sort(records).Take(RecordsPerSide).ToArray();
    }

    internal static IEnumerable<UnitServiceRecord> Sort(IEnumerable<UnitServiceRecord> records) =>
        records.OrderByDescending(static record => record.Points).ThenByDescending(static record => record.DamageDealt).ThenBy(static record => record.Entity.Index).ThenBy(static record => record.Entity.Generation);

    private static bool Recent(SimulationTick hit, SimulationTick tick) => hit != default && tick.Value <= hit.Value + UnderFireTicks;

    private static UnitExperience Add(in UnitExperience experience, double points) =>
        experience with { Points = Math.Min(MaximumPoints, experience.Points + points) };
}
