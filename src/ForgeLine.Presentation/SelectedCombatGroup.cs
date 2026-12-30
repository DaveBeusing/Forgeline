using ForgeLine.Core;
using ForgeLine.Combat;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>The places in the bar that counts the selected units, from left to right.</summary>
public enum SelectionType : byte
{
    Infantry = 0,
    Engineer = 1,
    Scout = 2,
    Tank = 3,
    Artillery = 4,
    Cargo = 5,
    Supply = 6,
    Other = 7
}

/// <summary>Selection aggregates from copied, owned, live members; missing components never contribute zero.</summary>
public sealed class SelectedCombatGroup
{
    private readonly int[] _composition = new int[8];
    public SimulationTick Tick { get; private init; }
    public int TotalCount { get; private init; }
    public int LiveCount { get; private set; }
    public int CombatCount { get; private set; }
    public int HealthCount { get; private set; }
    public int ReadinessCount { get; private set; }
    public int SupplyCount { get; private set; }
    public int PolicyCount { get; private set; }
    public bool MixedPolicy { get; private set; }
    public FirePolicy FirePolicy { get; private set; }
    public int OrderCount { get; private set; }
    public int MovingCount { get; private set; }
    public int PatrollingCount { get; private set; }
    public bool MixedOrder { get; private set; }
    public CombatOrderKind Order { get; private set; }
    public string PolicyLabel => PolicyCount == 0 ? "ENGAGEMENT N/A" : MixedPolicy ? "ENGAGEMENT MIXED" : FirePolicy switch
    { FirePolicy.HoldFire => "ENGAGEMENT HOLD FIRE", FirePolicy.ReturnFire => "ENGAGEMENT RETURN FIRE",
      FirePolicy.AirOnly => "ENGAGEMENT AIR ONLY", FirePolicy.HoldForAir => "ENGAGEMENT HOLD FOR AIR", _ => "ENGAGEMENT FIRE AT WILL" };
    public string ObjectiveLabel => OrderCount == 0
        ? PatrollingCount > 0 ? PatrollingCount == LiveCount ? "OBJECTIVE PATROL" : "OBJECTIVE MIXED"
            : MovingCount > 0 ? MovingCount == LiveCount ? "OBJECTIVE MOVE" : "OBJECTIVE MIXED" : "OBJECTIVE NONE"
        : MixedOrder || OrderCount < CombatCount ? "OBJECTIVE MIXED" : Order switch
    { CombatOrderKind.Attack => "OBJECTIVE ATTACK", CombatOrderKind.AttackMove => "OBJECTIVE ATTACK MOVE",
      CombatOrderKind.HoldPosition => "OBJECTIVE HOLD", CombatOrderKind.Stop => "OBJECTIVE STOP",
      CombatOrderKind.SuppressArea => "OBJECTIVE SUPPRESS AREA", _ => "OBJECTIVE RETREAT" };
    public double Health { get; private set; }
    public double Readiness { get; private set; }
    public double Fuel { get; private set; }
    public double Ammunition { get; private set; }
    public int DamagedCount { get; private set; }
    public int UnsuppliedCount { get; private set; }
    public EntityId DamagedMember { get; private set; }
    public EntityId UnsuppliedMember { get; private set; }

    public int Composition(int index) => index is >= 0 and < 8 ? _composition[index] : 0;
    public static int TypeIndex(UnitId unit) => (int)(UnitPresentationCatalog.TryGet(unit, out UnitPresentationDefinition? definition) ? definition.SelectionType : SelectionType.Other);
    public static string TypeLabel(int index) => index switch
    {
        0 => "INF",
        1 => "ENG",
        2 => "SCOUT",
        3 => "TANK",
        4 => "ART",
        5 => "CARGO",
        6 => "SUPPLY",
        _ => "OTHER"
    };

    public static CombatGroupOperationalSnapshot? Resolve(PresentationSnapshot? snapshot) =>
        snapshot is { SessionId.IsSpecified: true, CombatGroups: { } members, PlayerExperience: { IsMatchComplete: false } experience } &&
        members.SessionId == snapshot.SessionId && members.Tick == snapshot.Tick && experience.Tick == snapshot.Tick
            ? members : null;

    public static SelectedCombatGroup Create(CombatGroupOperationalSnapshot operational, SelectionSet selection)
    {
        ArgumentNullException.ThrowIfNull(operational);
        ArgumentNullException.ThrowIfNull(selection);
        var result = new SelectedCombatGroup { Tick = operational.Tick, TotalCount = selection.Count };
        foreach (EntityId entity in selection.Entities)
        {
            if (!operational.TryGet(entity, out var member)) continue;
            result.LiveCount++;
            result._composition[TypeIndex(member.Unit)]++;
            if (member.CombatEligible) result.CombatCount++;
            if (member.HasFirePolicy)
            {
                if (result.PolicyCount++ == 0) result.FirePolicy = member.FirePolicy;
                else if (result.FirePolicy != member.FirePolicy) result.MixedPolicy = true;
            }
            if (member.HasMovementIntent) result.MovingCount++;
            if (member.Patrolling) result.PatrollingCount++;
            if (member.CombatEligible && member.HasOrder &&
                (!member.HasOrderStatus || member.OrderStatus is not (CombatOrderStatus.Complete or CombatOrderStatus.Cancelled)))
            {
                if (result.OrderCount++ == 0) result.Order = member.Order;
                else if (result.Order != member.Order) result.MixedOrder = true;
            }
            if (member.HasHealth)
            {
                result.HealthCount++;
                result.Health += member.HealthFraction;
                if (member.HealthFraction <= 0.25)
                {
                    result.DamagedCount++;
                    if (!result.DamagedMember.IsValid) result.DamagedMember = entity;
                }
            }
            if (member.HasReadiness) { result.ReadinessCount++; result.Readiness += member.Readiness; }
            if (member.HasSupply)
            {
                result.SupplyCount++;
                result.Fuel += member.FuelFraction;
                result.Ammunition += member.AmmunitionFraction;
                if (member.SupplyStatus is BattlefieldSupplyStatus.Critical or BattlefieldSupplyStatus.Unsupplied)
                {
                    result.UnsuppliedCount++;
                    if (!result.UnsuppliedMember.IsValid) result.UnsuppliedMember = entity;
                }
            }
        }
        if (result.HealthCount > 0) result.Health /= result.HealthCount;
        if (result.ReadinessCount > 0) result.Readiness /= result.ReadinessCount;
        if (result.SupplyCount > 0) { result.Fuel /= result.SupplyCount; result.Ammunition /= result.SupplyCount; }
        return result;
    }
}
