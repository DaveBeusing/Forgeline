using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public readonly record struct TacticalTestOpponentMetrics(
    int EvaluatedUnits,
    int AttackDecisionsThisTick,
    int AdvanceDecisionsThisTick,
    int ResupplyDecisionsThisTick,
    int RetreatDecisionsThisTick,
    ulong TotalAttackDecisions,
    ulong TotalAdvanceDecisions,
    ulong TotalResupplyDecisions,
    ulong TotalRetreatDecisions);

public sealed class TacticalTestOpponentSystem : ISimulationSystem
{
    private readonly FactionIntelligenceStore _intelligence;
    private readonly WeaponCatalog _weapons;
    private readonly List<EntityId> _units = new();
    private readonly Dictionary<FactionId, IntelligenceContact[]> _contacts = [];
    private readonly Dictionary<FactionId, List<Prospect>> _prospects = [];

    private ulong _totalAttackDecisions;
    private ulong _totalAdvanceDecisions;
    private ulong _totalResupplyDecisions;
    private ulong _totalRetreatDecisions;

    public TacticalTestOpponentSystem(
        FactionIntelligenceStore intelligence,
        WeaponCatalog weapons)
    {
        _intelligence = intelligence ??
            throw new ArgumentNullException(nameof(intelligence));
        _weapons = weapons ??
            throw new ArgumentNullException(nameof(weapons));
    }

    public SimulationPhase Phase =>
        SimulationPhase.AiDecisions;

    public TacticalTestOpponentMetrics Metrics { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _units.Clear();
        _contacts.Clear();
        _prospects.Clear();

        foreach (EntityId entity in
                 context.Entities.Query<
                     TacticalTestOpponent,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            _units.Add(entity);
        }

        int attacks = 0;
        int advances = 0;
        int resupplies = 0;
        int retreats = 0;

        for (int index = 0;
             index < _units.Count;
             index++)
        {
            EntityId entity = _units[index];

            if (!context.Entities.IsAlive(entity) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out TacticalTestOpponent behavior) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out WorldTransform transform) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out ControllableEntity controllable) ||
                !controllable.IsControllable ||
                !TryGetFaction(
                    context,
                    entity,
                    out FactionId faction))
            {
                continue;
            }

            if (SkirmishOpponentSystem.HasOwnTask(context.Entities, entity) || SkirmishOpponentSystem.HoldsPost(context.Entities, entity)) continue;

            if (context.Entities.HasComponent<ResupplyOrder>(entity))
            {
                resupplies++;
                _totalResupplyDecisions++;
                continue;
            }

            if (context.Entities.TryGetComponent(
                    entity,
                    out UnitCombatReadiness readiness))
            {
                double minimumSupply =
                    Math.Min(
                        readiness.Fuel,
                        readiness.Ammunition);

                if (minimumSupply <= behavior.ResupplyThreshold)
                {
                    resupplies++;
                    _totalResupplyDecisions++;
                    continue;
                }

                if (readiness.OverallReadiness <=
                    behavior.RetreatThreshold)
                {
                    Vector3 retreatDestination =
                        CalculateRetreatDestination(
                            faction,
                            transform.Position,
                            distanceMeters: 120.0f);

                    IssueRetreatIntent(
                        context,
                        entity,
                        controllable.Owner,
                        retreatDestination);

                    retreats++;
                    _totalRetreatDecisions++;
                    continue;
                }
            }

            // A unit that opens a way through the field defences finishes that first.
            if (context.Entities.TryGetComponent(entity, out CombatOrderState breach) &&
                breach.Kind == CombatOrderKind.Attack && context.Entities.IsAlive(breach.ExplicitTarget) &&
                context.Entities.HasComponent<Fortification>(breach.ExplicitTarget)) continue;

            if (TryFindBestContact(
                    context,
                    entity,
                    faction,
                    transform.Position,
                    out IntelligenceContact contact,
                    out EntityId identifiedTarget))
            {
                float contactDistanceSquared =
                    HorizontalDistanceSquared(
                        transform.Position,
                        contact.LastKnownPosition);
                float leashSquared =
                    behavior.EngagementLeashMeters *
                    behavior.EngagementLeashMeters;

                if (identifiedTarget.IsValid &&
                    contactDistanceSquared <= leashSquared)
                {
                    IssueAttackIntent(
                        context,
                        entity,
                        controllable.Owner,
                        identifiedTarget,
                        transform.Position,
                        behavior.EngagementLeashMeters);

                    attacks++;
                    _totalAttackDecisions++;
                    continue;
                }

                if (context.Entities.TryGetComponent(
                        entity,
                        out CombatOrderState strategicContactOrder) &&
                    strategicContactOrder.Kind is
                        CombatOrderKind.AttackMove or
                        CombatOrderKind.Retreat)
                {
                    continue;
                }

                IssueAttackMoveIntent(
                    context,
                    entity,
                    controllable.Owner,
                    contact.LastKnownPosition,
                    transform.Position,
                    behavior.EngagementLeashMeters);

                advances++;
                _totalAdvanceDecisions++;
                continue;
            }

            if (context.Entities.TryGetComponent(
                    entity,
                    out CombatOrderState strategicOrder) &&
                strategicOrder.Kind is
                    CombatOrderKind.AttackMove or
                    CombatOrderKind.Retreat)
            {
                continue;
            }

            IssueHoldIntent(
                context,
                entity,
                controllable.Owner,
                transform.Position);
        }

        Metrics =
            new TacticalTestOpponentMetrics(
                _units.Count,
                attacks,
                advances,
                resupplies,
                retreats,
                _totalAttackDecisions,
                _totalAdvanceDecisions,
                _totalResupplyDecisions,
                _totalRetreatDecisions);
    }

    /// <summary>All units of a side share the contacts of this tick. Nothing in this system changes them.</summary>
    private IntelligenceContact[] Contacts(FactionId faction)
    {
        if (!_contacts.TryGetValue(faction, out IntelligenceContact[]? contacts))
            _contacts.Add(faction, contacts = _intelligence.CaptureContacts(faction, SkirmishOpponentSystem.IsIgnoredIdentity));
        return contacts;
    }

    private readonly struct Prospect(
        in IntelligenceContact contact, EntityId candidate, TargetClass targetClass, bool isLogistics, bool isCore)
    {
        public readonly IntelligenceContact Contact = contact;
        public readonly EntityId Candidate = candidate;
        public readonly TargetClass Class = targetClass;
        public readonly bool IsLogistics = isLogistics;
        public readonly bool IsCore = isCore;
        public int Rank => (Candidate.IsValid ? 2 : 0) + (IsCore ? 1 : 0);
    }

    /// <summary>
    /// The contacts of this tick that a unit may go for, looked up once for all units of a side. An identified
    /// sensor contact can be visible infrastructure rather than a combat target. The combat system's target
    /// contract applies before it overrides a valid strategic advance with an attack. Detected-only contacts
    /// still use their observed coordinate.
    /// </summary>
    private List<Prospect> Prospects(EntityRegistry entities, FactionId faction)
    {
        if (_prospects.TryGetValue(faction, out List<Prospect>? prospects)) return prospects;
        _prospects.Add(faction, prospects = []);
        foreach (IntelligenceContact contact in Contacts(faction))
        {
            if (!contact.IsCurrent) continue;
            if (contact.State == IntelligenceState.Detected)
            {
                prospects.Add(new(contact, EntityId.Invalid, default, isLogistics: false, isCore: false));
                continue;
            }

            if (contact.State != IntelligenceState.Identified ||
                !_intelligence.TryResolveCurrentlyIdentifiedEntity(faction, contact.ContactKey, out EntityId candidate) ||
                !entities.IsAlive(candidate) ||
                !entities.TryGetComponent(candidate, out Combatant combatant) ||
                combatant.Faction == faction ||
                !entities.TryGetComponent(candidate, out HealthState health) ||
                health.IsDepleted ||
                !entities.TryGetComponent(candidate, out Targetable targetable) ||
                !entities.HasComponent<WorldTransform>(candidate)) continue;
            prospects.Add(new(contact, candidate, targetable.Class,
                SkirmishRaidPlanner.IsLogisticsTarget(entities, candidate),
                entities.TryGetComponent(candidate, out CompletedBuilding completed) &&
                completed.BuildingId == BuildingIds.CommandCore));
        }

        prospects.Sort(static (left, right) => (right.Rank, left.Contact.ContactKey).CompareTo((left.Rank, right.Contact.ContactKey)));
        return prospects;
    }

    private bool TryFindBestContact(
        SimulationContext context,
        EntityId source,
        FactionId faction,
        Vector3 origin,
        out IntelligenceContact selected,
        out EntityId identifiedTarget)
    {
        selected = default;
        identifiedTarget = EntityId.Invalid;

        WeaponDefinition? weapon =
            context.Entities.TryGetComponent(source, out WeaponState weaponState)
                ? _weapons.GetRequired(weaponState.WeaponId)
                : null;
        float defenseRadius =
            context.Entities.TryGetComponent(source, out TacticalTestOpponent strategy)
                ? strategy.LogisticsDefenseRadiusMeters
                : 0;

        bool found = false;
        int bestStateRank = int.MinValue;
        int bestObjectiveRank = int.MinValue;
        float bestDistanceSquared =
            float.PositiveInfinity;

        foreach (ref readonly Prospect prospect in CollectionsMarshal.AsSpan(Prospects(context.Entities, faction)))
        {
            ref readonly IntelligenceContact contact = ref prospect.Contact;
            EntityId candidate = prospect.Candidate;
            int stateRank = candidate.IsValid ? 1 : 0;
            int objectiveRank = prospect.IsCore ? 1 : 0;
            // The best groups come first, so nothing that follows can be better.
            if (found && (stateRank < bestStateRank || stateRank == bestStateRank && objectiveRank < bestObjectiveRank)) break;
            float distanceSquared =
                HorizontalDistanceSquared(
                    origin,
                    contact.LastKnownPosition);
            bool better =
                !found ||
                stateRank > bestStateRank ||
                (stateRank == bestStateRank &&
                 (objectiveRank > bestObjectiveRank ||
                  (objectiveRank == bestObjectiveRank &&
                   (distanceSquared < bestDistanceSquared ||
                    (distanceSquared == bestDistanceSquared &&
                     contact.ContactKey < selected.ContactKey)))));
            if (!better)
            {
                continue;
            }

            if (candidate.IsValid &&
                (weapon is null || !GarrisonRules.CanFight(context.Entities, weapon.Effectiveness, candidate, prospect.Class)))
            {
                continue;
            }

            if ((!candidate.IsValid || prospect.IsLogistics) &&
                defenseRadius > 0 &&
                HorizontalDistanceSquared(strategy.LogisticsDefenseCenter, contact.LastKnownPosition) >
                    defenseRadius * defenseRadius)
                continue;

            selected = contact;
            bestStateRank = stateRank;
            bestObjectiveRank = objectiveRank;
            bestDistanceSquared = distanceSquared;
            found = true;
        }

        if (!found)
        {
            return false;
        }

        if (selected.State == IntelligenceState.Identified &&
            _intelligence.TryResolveCurrentlyIdentifiedEntity(
                faction,
                selected.ContactKey,
                out EntityId resolved) &&
            context.Entities.IsAlive(resolved))
        {
            identifiedTarget = resolved;
        }

        return true;
    }

    private Vector3 CalculateRetreatDestination(
        FactionId faction,
        Vector3 origin,
        float distanceMeters)
    {
        IntelligenceContact[] contacts = Contacts(faction);

        Vector3 threatCentroid = Vector3.Zero;
        int threatCount = 0;

        for (int index = 0;
             index < contacts.Length;
             index++)
        {
            IntelligenceContact contact =
                contacts[index];

            if (!contact.IsCurrent)
            {
                continue;
            }

            threatCentroid +=
                contact.LastKnownPosition;
            threatCount++;
        }

        Vector3 away =
            threatCount > 0
                ? origin -
                  threatCentroid / threatCount
                : -Vector3.UnitZ;

        away.Y = 0.0f;

        if (away.LengthSquared() <= 0.000001f)
        {
            away = -Vector3.UnitZ;
        }
        else
        {
            away = Vector3.Normalize(away);
        }

        return origin +
            away * distanceMeters;
    }

    private static void IssueAttackIntent(
        SimulationContext context,
        EntityId entity,
        PlayerId owner,
        EntityId target,
        Vector3 anchor,
        float leash)
    {
        _ = anchor;

        if (context.Entities.TryGetComponent(
                entity,
                out CombatOrderState existing) &&
            existing.Kind == CombatOrderKind.Attack &&
            existing.ExplicitTarget == target)
        {
            return;
        }

        var command =
            new AttackCommand(
                owner,
                [entity],
                target,
                context.Tick,
                leash);
        command.Execute(context);
    }

    private static void IssueAttackMoveIntent(
        SimulationContext context,
        EntityId entity,
        PlayerId owner,
        Vector3 destination,
        Vector3 anchor,
        float leash)
    {
        _ = anchor;

        if (context.Entities.TryGetComponent(
                entity,
                out CombatOrderState existing) &&
            existing.Kind == CombatOrderKind.AttackMove &&
            HorizontalDistanceSquared(
                existing.Destination,
                destination) <= 4.0f)
        {
            return;
        }

        var command =
            new AttackMoveCommand(
                owner,
                [entity],
                destination,
                context.Tick,
                FormationTemplate.Compact,
                leash);
        command.Execute(context);
    }

    private static void IssueRetreatIntent(
        SimulationContext context,
        EntityId entity,
        PlayerId owner,
        Vector3 destination)
    {
        if (context.Entities.TryGetComponent(
                entity,
                out CombatOrderState existing) &&
            existing.Kind == CombatOrderKind.Retreat)
        {
            return;
        }

        var command =
            new RetreatCommand(
                owner,
                [entity],
                destination,
                context.Tick,
                FormationTemplate.Column);
        command.Execute(context);
    }

    private static void IssueHoldIntent(
        SimulationContext context,
        EntityId entity,
        PlayerId owner,
        Vector3 position)
    {
        _ = position;

        if (context.Entities.TryGetComponent(
                entity,
                out CombatOrderState existing) &&
            existing.Kind == CombatOrderKind.HoldPosition)
        {
            return;
        }

        var command =
            new HoldPositionCommand(
                owner,
                [entity],
                context.Tick);
        command.Execute(context);
    }


    private static bool TryGetFaction(
        SimulationContext context,
        EntityId entity,
        out FactionId faction)
    {
        if (context.Entities.TryGetComponent(
                entity,
                out Combatant combatant))
        {
            faction = combatant.Faction;
            return faction.IsSpecified;
        }

        if (context.Entities.TryGetComponent(
                entity,
                out IntelligenceSignature signature))
        {
            faction = signature.Faction;
            return faction.IsSpecified;
        }

        faction = FactionId.None;
        return false;
    }

    private static float HorizontalDistanceSquared(
        Vector3 left,
        Vector3 right)
    {
        float x =
            left.X - right.X;
        float z =
            left.Z - right.Z;
        return x * x + z * z;
    }
}
