using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public readonly record struct TacticalCombatMetrics(
    int OrderedUnits,
    int EngagingUnits,
    int PursuingUnits,
    int HoldingUnits,
    int RetreatingUnits,
    int WaitingForIntelligenceUnits,
    int GroupAssignmentsThisTick,
    ulong TotalGroupAssignments);

public readonly record struct TacticalCombatDebugEntry(
    EntityId Entity,
    CombatOrderKind Order,
    CombatOrderStatus Status,
    EntityId Target,
    Vector3 TargetPosition,
    bool HasTargetPosition,
    Vector3 Position,
    Vector3 Destination,
    Vector3 Anchor,
    float PursuitLeashMeters,
    bool MovementAllowed,
    bool ResupplyRequested,
    double OverallReadiness);

public sealed class TacticalOrderPreparationSystem : ISimulationSystem
{
    private readonly List<EntityId> _ordered = new();
    private readonly HashSet<EntityId> _referencedGroups = new();
    private readonly List<EntityId> _retiredGroups = new();

    public SimulationPhase Phase =>
        SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _referencedGroups.Clear();
        _retiredGroups.Clear();
        foreach (EntityId member in context.Entities.Query<CombatGroupMember>(QueryIterationOrder.StableByEntityIndex))
            _referencedGroups.Add(context.Entities.GetComponent<CombatGroupMember>(member).Group);
        foreach (EntityId group in context.Entities.Query<CombatGroupIntent>(QueryIterationOrder.StableByEntityIndex))
            if (!_referencedGroups.Contains(group)) _retiredGroups.Add(group);
        foreach (EntityId group in _retiredGroups) context.Entities.DestroyEntity(group);

        _ordered.Clear();

        foreach (EntityId entity in
                 context.Entities.Query<
                     CombatOrderState,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            _ordered.Add(entity);
        }

        for (int index = 0;
             index < _ordered.Count;
             index++)
        {
            EntityId entity = _ordered[index];

            if (!context.Entities.IsAlive(entity) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out CombatOrderState order))
            {
                continue;
            }

            if (context.Entities.HasComponent<ResupplyOrder>(entity))
            {
                ClearWeaponTarget(
                    context,
                    entity);
                SetAutoTarget(
                    context,
                    entity,
                    enabled: false);
                SetMovementConstraint(
                    context,
                    entity,
                    canMove: true);
                SetState(
                    context,
                    entity,
                    CombatOrderStatus.Resupplying,
                    EntityId.Invalid,
                    default,
                    hasTargetPosition: false,
                    movementPaused: false);
                continue;
            }

            switch (order.Kind)
            {
                case CombatOrderKind.Attack:
                    SetAutoTarget(
                        context,
                        entity,
                        enabled: false);
                    bool attackCanMove =
                        GunshipSystem.LeadsItself(context.Entities, entity) ||
                        context.Entities.TryGetComponent(
                            entity,
                            out TacticalCombatState attackState) &&
                        attackState.Status is
                            CombatOrderStatus.Pursuing or
                            CombatOrderStatus.Resupplying;
                    SetMovementConstraint(
                        context,
                        entity,
                        attackCanMove);
                    SetStateIfMissing(
                        context,
                        entity,
                        CombatOrderStatus.WaitingForIntelligence);
                    break;

                case CombatOrderKind.AttackMove:
                    SetAutoTarget(
                        context,
                        entity,
                        enabled: true);
                    bool attackMoveCanMove =
                        GunshipSystem.LeadsItself(context.Entities, entity) ||
                        CoverAdvanceSystem.KeepsMoving(context.Entities, entity) ||
                        !context.Entities.TryGetComponent(
                            entity,
                            out TacticalCombatState attackMoveState) ||
                        attackMoveState.Status is not
                            CombatOrderStatus.Engaging and not
                            CombatOrderStatus.Holding;
                    SetMovementConstraint(
                        context,
                        entity,
                        attackMoveCanMove);
                    SetStateIfMissing(
                        context,
                        entity,
                        CombatOrderStatus.Advancing);
                    break;

                case CombatOrderKind.Stop:
                    SetAutoTarget(
                        context,
                        entity,
                        enabled: false);
                    SetMovementConstraint(
                        context,
                        entity,
                        canMove: false);
                    ClearWeaponTarget(
                        context,
                        entity);
                    SetState(
                        context,
                        entity,
                        CombatOrderStatus.Complete,
                        EntityId.Invalid,
                        default,
                        hasTargetPosition: false,
                        movementPaused: true);
                    break;

                case CombatOrderKind.HoldPosition:
                    SetAutoTarget(
                        context,
                        entity,
                        enabled: true);
                    SetMovementConstraint(
                        context,
                        entity,
                        canMove: false);
                    SetStateIfMissing(
                        context,
                        entity,
                        CombatOrderStatus.Holding);
                    break;

                case CombatOrderKind.Retreat:
                    SetAutoTarget(
                        context,
                        entity,
                        enabled: false);
                    SetMovementConstraint(
                        context,
                        entity,
                        canMove: true);
                    ClearWeaponTarget(
                        context,
                        entity);
                    SetState(
                        context,
                        entity,
                        CombatOrderStatus.Retreating,
                        EntityId.Invalid,
                        default,
                        hasTargetPosition: false,
                        movementPaused: false);
                    break;

                case CombatOrderKind.SuppressArea:
                    SetAutoTarget(
                        context,
                        entity,
                        enabled: false);
                    ClearWeaponTarget(
                        context,
                        entity);
                    SetStateIfMissing(
                        context,
                        entity,
                        CombatOrderStatus.Holding);
                    break;

                default:
                    throw new InvalidOperationException(
                        $"Unsupported combat order '{order.Kind}'.");
            }
        }
    }

    private static void SetAutoTarget(
        SimulationContext context,
        EntityId entity,
        bool enabled)
    {
        var state =
            new AutoTargetState(enabled);

        if (context.Entities.HasComponent<AutoTargetState>(entity))
        {
            context.Entities.SetComponent(
                entity,
                state);
        }
        else
        {
            context.Entities.AddComponent(
                entity,
                state);
        }
    }

    private static void SetMovementConstraint(
        SimulationContext context,
        EntityId entity,
        bool canMove)
    {
        var constraint =
            new TacticalMovementConstraint(canMove);

        if (context.Entities.HasComponent<
                TacticalMovementConstraint>(entity))
        {
            context.Entities.SetComponent(
                entity,
                constraint);
        }
        else
        {
            context.Entities.AddComponent(
                entity,
                constraint);
        }
    }

    private static void ClearWeaponTarget(
        SimulationContext context,
        EntityId entity)
    {
        if (!context.Entities.TryGetComponent(
                entity,
                out WeaponState weapon) ||
            !weapon.Target.IsValid)
        {
            return;
        }

        context.Entities.SetComponent(
            entity,
            weapon with
            {
                Target = EntityId.Invalid
            });
    }

    private static void SetStateIfMissing(
        SimulationContext context,
        EntityId entity,
        CombatOrderStatus status)
    {
        if (context.Entities.HasComponent<TacticalCombatState>(entity))
        {
            return;
        }

        SetState(
            context,
            entity,
            status,
            EntityId.Invalid,
            default,
            hasTargetPosition: false,
            movementPaused:
                status is
                    CombatOrderStatus.Holding or
                    CombatOrderStatus.Complete);
    }

    private static void SetState(
        SimulationContext context,
        EntityId entity,
        CombatOrderStatus status,
        EntityId target,
        Vector3 targetPosition,
        bool hasTargetPosition,
        bool movementPaused)
    {
        var state =
            new TacticalCombatState(
                status,
                target,
                targetPosition,
                hasTargetPosition,
                movementPaused,
                ResupplyRequested:
                    context.Entities.TryGetComponent(
                        entity,
                        out TacticalCombatState existing) &&
                    existing.ResupplyRequested,
                context.Tick);

        if (context.Entities.HasComponent<TacticalCombatState>(entity))
        {
            context.Entities.SetComponent(
                entity,
                state);
        }
        else
        {
            context.Entities.AddComponent(
                entity,
                state);
        }
    }
}

public sealed class TacticalCombatSystem : ISimulationSystem
{
    private readonly WeaponCatalog _weapons;
    private readonly FactionIntelligenceStore _intelligence;
    private readonly ITargetAvailabilityPolicy _targetAvailability;
    private readonly ILineOfFirePolicy _lineOfFire;
    private readonly List<EntityId> _ordered = new();
    private readonly Dictionary<EntityId, List<EntityId>> _membersByGroup =
        new();
    private readonly List<EntityId> _staleGroups = new();
    private readonly List<EntityId> _groups = new();
    // The targets of each side in this tick, and those of the group that chooses right now.
    private readonly Dictionary<FactionId, List<GroupCandidate>> _candidatesOf = [];
    private List<GroupCandidate> _candidates = [];
    private readonly Dictionary<EntityId, int> _assignmentCounts = new();
    private readonly List<TacticalCombatDebugEntry> _debug = new();

    private int _groupAssignmentsThisTick;
    private ulong _totalGroupAssignments;

    public TacticalCombatSystem(
        WeaponCatalog weapons,
        FactionIntelligenceStore intelligence,
        ITargetAvailabilityPolicy? targetAvailability = null,
        ILineOfFirePolicy? lineOfFire = null)
    {
        _weapons = weapons ??
            throw new ArgumentNullException(nameof(weapons));
        _intelligence = intelligence ??
            throw new ArgumentNullException(nameof(intelligence));
        _targetAvailability =
            targetAvailability ??
            AlwaysTargetAvailablePolicy.Instance;
        _lineOfFire =
            lineOfFire ??
            UnobstructedLineOfFirePolicy.Instance;
    }

    public SimulationPhase Phase =>
        SimulationPhase.Sensors;

    public bool DebugCaptureEnabled { get; set; }

    /// <summary>Set on maps where houses hide targets: units then drive to where they saw their target last.</summary>
    public SolidObstacleSet? Obstacles { get; init; }

    public TacticalCombatMetrics Metrics { get; private set; }
    internal int CachedGroupCount => _membersByGroup.Count;

    public IReadOnlyList<TacticalCombatDebugEntry> DebugEntries =>
        _debug;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _groupAssignmentsThisTick = 0;
        _debug.Clear();
        _candidatesOf.Clear();
        GatherOrderedUnits(context);

        int engaging = 0;
        int pursuing = 0;
        int holding = 0;
        int retreating = 0;
        int waiting = 0;

        for (int index = 0;
             index < _ordered.Count;
             index++)
        {
            EntityId entity =
                _ordered[index];

            if (!context.Entities.IsAlive(entity) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out CombatOrderState order) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out WorldTransform transform))
            {
                continue;
            }

            if (ApplyResupplyPriority(context, entity)) continue;

            switch (order.Kind)
            {
                case CombatOrderKind.Attack:
                    ProcessAttack(
                        context,
                        entity,
                        order,
                        transform);
                    break;

                case CombatOrderKind.AttackMove:
                    ProcessAttackMove(
                        context,
                        entity,
                        order,
                        transform);
                    break;

                case CombatOrderKind.HoldPosition:
                    ProcessHold(
                        context,
                        entity);
                    break;

                case CombatOrderKind.Retreat:
                    ProcessRetreat(
                        context,
                        entity,
                        order,
                        transform);
                    break;

                case CombatOrderKind.Stop:
                    SetMovementAllowed(
                        context,
                        entity,
                        allowed: false);
                    ClearWeaponTarget(
                        context,
                        entity);
                    SetTacticalState(
                        context,
                        entity,
                        CombatOrderStatus.Complete,
                        EntityId.Invalid,
                        default,
                        hasTargetPosition: false,
                        movementPaused: true);
                    break;

                case CombatOrderKind.SuppressArea:
                    ProcessSuppressArea(
                        context,
                        entity,
                        order,
                        transform);
                    break;

                default:
                    throw new InvalidOperationException(
                        $"Unsupported combat order '{order.Kind}'.");
            }
        }

        CoordinateGroupTargets(context);

        for (int index = 0;
             index < _ordered.Count;
             index++)
        {
            EntityId entity = _ordered[index];

            if (!context.Entities.TryGetComponent(
                    entity,
                    out TacticalCombatState state))
            {
                continue;
            }

            switch (state.Status)
            {
                case CombatOrderStatus.Engaging:
                    engaging++;
                    break;
                case CombatOrderStatus.Pursuing:
                    pursuing++;
                    break;
                case CombatOrderStatus.Holding:
                    holding++;
                    break;
                case CombatOrderStatus.Retreating:
                    retreating++;
                    break;
                case CombatOrderStatus.WaitingForIntelligence:
                    waiting++;
                    break;
            }

            if (DebugCaptureEnabled &&
                context.Entities.TryGetComponent(
                    entity,
                    out CombatOrderState order) &&
                context.Entities.TryGetComponent(
                    entity,
                    out WorldTransform transform))
            {
                bool movementAllowed =
                    !context.Entities.TryGetComponent(
                        entity,
                        out TacticalMovementConstraint constraint) ||
                    constraint.CanMove;
                double readiness =
                    context.Entities.TryGetComponent(
                        entity,
                        out UnitCombatReadiness unitReadiness)
                        ? unitReadiness.OverallReadiness
                        : 0.0;

                _debug.Add(
                    new TacticalCombatDebugEntry(
                        entity,
                        order.Kind,
                        state.Status,
                        state.AssignedTarget,
                        state.LastLegitimateTargetPosition,
                        state.HasLastLegitimateTargetPosition,
                        transform.Position,
                        order.Destination,
                        order.AnchorPosition,
                        order.PursuitLeashMeters,
                        movementAllowed,
                        state.ResupplyRequested,
                        readiness));
            }
        }

        Metrics =
            new TacticalCombatMetrics(
                _ordered.Count,
                engaging,
                pursuing,
                holding,
                retreating,
                waiting,
                _groupAssignmentsThisTick,
                _totalGroupAssignments);
    }

    private void GatherOrderedUnits(
        SimulationContext context)
    {
        _ordered.Clear();

        foreach (EntityId entity in
                 context.Entities.Query<
                     CombatOrderState,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            _ordered.Add(entity);
        }
    }

    private void ProcessAttack(
        SimulationContext context,
        EntityId entity,
        in CombatOrderState order,
        in WorldTransform transform)
    {
        EntityId target =
            order.ExplicitTarget;

        // A gunship leads its attacks itself.
        if (context.Entities.HasComponent<Gunship>(entity) && context.Entities.IsAlive(target)) return;

        if (!TryGetLegitimateTarget(
                context,
                entity,
                target,
                out WorldTransform targetTransform,
                out _))
        {
            if (TryFollowHiddenTarget(context, entity, order, transform)) return;
            ClearWeaponTarget(
                context,
                entity);
            ClearChaseMovement(
                context,
                entity);
            SetMovementAllowed(
                context,
                entity,
                allowed: false);
            SetTacticalState(
                context,
                entity,
                CombatOrderStatus.WaitingForIntelligence,
                EntityId.Invalid,
                default,
                hasTargetPosition: false,
                movementPaused: true);
            return;
        }

        float leashDistanceSquared =
            HorizontalDistanceSquared(
                order.AnchorPosition,
                targetTransform.Position);
        float leashSquared =
            order.PursuitLeashMeters *
            order.PursuitLeashMeters;

        // The leash limits how far a unit drives. Whoever reaches farther with its weapon still fires from where it stands.
        bool beyondLeash = leashDistanceSquared > leashSquared;
        if (beyondLeash && !Reaches(context, entity, target, transform.Position, targetTransform.Position))
        {
            ClearWeaponTarget(
                context,
                entity);
            ClearChaseMovement(
                context,
                entity);
            SetMovementAllowed(
                context,
                entity,
                allowed: false);
            SetTacticalState(
                context,
                entity,
                CombatOrderStatus.Holding,
                EntityId.Invalid,
                targetTransform.Position,
                hasTargetPosition: true,
                movementPaused: true);
            return;
        }

        if (!context.Entities.TryGetComponent(
                entity,
                out WeaponState weaponState))
        {
            SetMovementAllowed(
                context,
                entity,
                allowed: false);
            SetTacticalState(
                context,
                entity,
                CombatOrderStatus.Holding,
                EntityId.Invalid,
                targetTransform.Position,
                hasTargetPosition: true,
                movementPaused: true);
            return;
        }

        WeaponDefinition weapon =
            _weapons.GetRequired(
                weaponState.WeaponId);
        float distanceSquared =
            Vector3.DistanceSquared(
                transform.Position,
                targetTransform.Position);
        float range = weapon.RangeAgainst(FirePolicyRules.ClassOf(context.Entities, target));
        float rangeSquared = range * range;

        FirePolicyState policy =
            context.Entities.TryGetComponent(
                entity,
                out FirePolicyState configuredPolicy)
                ? configuredPolicy
                : FirePolicyState.FireAtWill;

        if (!policy.Permits(target, FirePolicyRules.ClassOf(context.Entities, target)))
        {
            ClearWeaponTarget(
                context,
                entity);
            ClearChaseMovement(
                context,
                entity);
            SetMovementAllowed(
                context,
                entity,
                allowed: false);
            SetTacticalState(
                context,
                entity,
                CombatOrderStatus.Holding,
                EntityId.Invalid,
                targetTransform.Position,
                hasTargetPosition: true,
                movementPaused: true);
            return;
        }

        bool targetAvailable =
            _targetAvailability.IsTargetAvailable(
                entity,
                target);
        bool hasLineOfFire =
            targetAvailable &&
            (!weapon.NeedsLineOfFire || _lineOfFire.HasLineOfFire(
                entity,
                target,
                transform.Position,
                targetTransform.Position));

        if (distanceSquared <= rangeSquared &&
            hasLineOfFire)
        {
            ClearChaseMovement(
                context,
                entity);
            AssignWeaponTarget(
                context,
                entity,
                target);
            SetMovementAllowed(
                context,
                entity,
                allowed: false);
            SetTacticalState(
                context,
                entity,
                CombatOrderStatus.Engaging,
                target,
                targetTransform.Position,
                hasTargetPosition: true,
                movementPaused: true);
            return;
        }

        ClearWeaponTarget(
            context,
            entity);

        if (targetAvailable &&
            !beyondLeash &&
            CanNavigate(context, entity))
        {
            SetMovementAllowed(
                context,
                entity,
                allowed: true);
            IssueChaseMovement(
                context,
                entity,
                order,
                targetTransform.Position);
            SetTacticalState(
                context,
                entity,
                CombatOrderStatus.Pursuing,
                EntityId.Invalid,
                targetTransform.Position,
                hasTargetPosition: true,
                movementPaused: false);
            return;
        }

        SetMovementAllowed(
            context,
            entity,
            allowed: false);
        SetTacticalState(
            context,
            entity,
            CombatOrderStatus.Holding,
            EntityId.Invalid,
            targetTransform.Position,
            hasTargetPosition: true,
            movementPaused: true);
    }

    private bool Reaches(SimulationContext context, EntityId entity, EntityId target, Vector3 from, Vector3 to)
    {
        if (!context.Entities.TryGetComponent(entity, out WeaponState weapon)) return false;
        float range = _weapons.GetRequired(weapon.WeaponId).RangeAgainst(FirePolicyRules.ClassOf(context.Entities, target));
        return Vector3.DistanceSquared(from, to) <= range * range;
    }

    // A house in between hides the target. The unit drives to its last known place until it sees it again.
    private bool TryFollowHiddenTarget(SimulationContext context, EntityId entity, in CombatOrderState order, in WorldTransform transform)
    {
        const float arrivedMeters = 8;
        if (Obstacles is not { IsEmpty: false } || !context.Entities.IsAlive(order.ExplicitTarget) || !CanNavigate(context, entity) ||
            !TryGetFaction(context.Entities, entity, out FactionId faction) ||
            !_intelligence.TryGetLastIdentifiedPosition(faction, order.ExplicitTarget, out Vector3 position) ||
            HorizontalDistanceSquared(transform.Position, position) <= arrivedMeters * arrivedMeters ||
            HorizontalDistanceSquared(order.AnchorPosition, position) > order.PursuitLeashMeters * order.PursuitLeashMeters) return false;
        ClearWeaponTarget(context, entity);
        SetMovementAllowed(context, entity, allowed: true);
        IssueChaseMovement(context, entity, order, position);
        SetTacticalState(context, entity, CombatOrderStatus.Pursuing, EntityId.Invalid, position, hasTargetPosition: true, movementPaused: false);
        return true;
    }

    private void ProcessSuppressArea(
        SimulationContext context,
        EntityId entity,
        in CombatOrderState order,
        in WorldTransform transform)
    {
        Vector3 center = order.Destination;
        ClearWeaponTarget(context, entity);
        bool mayFire = !context.Entities.TryGetComponent(entity, out FirePolicyState policy) ||
            policy.Policy == FirePolicy.FireAtWill;
        float range = context.Entities.TryGetComponent(entity, out WeaponState weapon)
            ? _weapons.GetRequired(weapon.WeaponId).RangeAgainst(null) : 0;
        bool ready = mayFire && Vector3.DistanceSquared(transform.Position, center) <= range * range &&
            SuppressiveFire.HasLineOfFire(_lineOfFire, entity, transform.Position, center);
        bool drives = mayFire && !ready && CanNavigate(context, entity);

        if (ready)
        {
            var fire = new AreaFire(center);
            if (!context.Entities.HasComponent<AreaFire>(entity)) context.Entities.AddComponent(entity, fire);
            else context.Entities.SetComponent(entity, fire);
        }
        else
        {
            TacticalCommandUtilities.RemoveIfPresent<AreaFire>(context, entity);
        }

        if (drives) IssueChaseMovement(context, entity, order, center);
        else ClearChaseMovement(context, entity);
        SetMovementAllowed(context, entity, allowed: drives);
        SetTacticalState(context, entity,
            ready ? CombatOrderStatus.Engaging : drives ? CombatOrderStatus.Pursuing : CombatOrderStatus.Holding,
            EntityId.Invalid, center, hasTargetPosition: true, movementPaused: !drives);
    }

    private void ProcessAttackMove(
        SimulationContext context,
        EntityId entity,
        in CombatOrderState order,
        in WorldTransform transform)
    {
        // A gunship stops in the reach of its missiles. Above its target it could not hit anything.
        if (GunshipSystem.Fights(context.Entities, entity, out EntityId prey, out Vector3 preyPosition))
        {
            SetMovementAllowed(context, entity, allowed: false);
            SetTacticalState(context, entity, CombatOrderStatus.Engaging, prey, preyPosition, hasTargetPosition: true, movementPaused: true);
            return;
        }

        if (HasLegitimateCurrentWeaponTarget(
                context,
                entity,
                out EntityId target,
                out Vector3 targetPosition))
        {
            float leashSquared =
                order.PursuitLeashMeters *
                order.PursuitLeashMeters;
            float distanceFromAdvance =
                HorizontalDistanceSquared(
                    transform.Position,
                    targetPosition);

            // A crew that has to set up its weapon stops as soon as it can reach an enemy. A gun that fires in motion
            // never costs time on the way.
            if (distanceFromAdvance <= leashSquared ||
                order.PursuitLeashMeters <= 0.0f ||
                context.Entities.HasComponent<WeaponSetupState>(entity) ||
                context.Entities.HasComponent<DrivingGun>(entity))
            {
                // A squad on its way to the next cover does not stop in the open.
                bool runs = CoverAdvanceSystem.KeepsMoving(context.Entities, entity);
                SetMovementAllowed(
                    context,
                    entity,
                    allowed: runs);
                SetTacticalState(
                    context,
                    entity,
                    CombatOrderStatus.Engaging,
                    target,
                    targetPosition,
                    hasTargetPosition: true,
                    movementPaused: !runs);
                return;
            }

            ClearWeaponTarget(
                context,
                entity);
        }

        SetMovementAllowed(
            context,
            entity,
            allowed: true);
        EnsureMovementTowardDestination(
            context,
            entity,
            order);

        bool arrived =
            HorizontalDistanceSquared(
                transform.Position,
                order.Destination) <=
            4.0f;

        SetTacticalState(
            context,
            entity,
            arrived
                ? CombatOrderStatus.Complete
                : CombatOrderStatus.Advancing,
            EntityId.Invalid,
            default,
            hasTargetPosition: false,
            movementPaused: false);
    }

    private void ProcessHold(
        SimulationContext context,
        EntityId entity)
    {
        SetMovementAllowed(
            context,
            entity,
            allowed: false);

        if (HasLegitimateCurrentWeaponTarget(
                context,
                entity,
                out EntityId target,
                out Vector3 targetPosition))
        {
            SetTacticalState(
                context,
                entity,
                CombatOrderStatus.Engaging,
                target,
                targetPosition,
                hasTargetPosition: true,
                movementPaused: true);
            return;
        }

        SetTacticalState(
            context,
            entity,
            CombatOrderStatus.Holding,
            EntityId.Invalid,
            default,
            hasTargetPosition: false,
            movementPaused: true);
    }

    private static void ProcessRetreat(
        SimulationContext context,
        EntityId entity,
        in CombatOrderState order,
        in WorldTransform transform)
    {
        ClearWeaponTarget(
            context,
            entity);
        SetMovementAllowed(
            context,
            entity,
            allowed: true);
        EnsureMovementTowardDestination(
            context,
            entity,
            order);

        bool arrived =
            HorizontalDistanceSquared(
                transform.Position,
                order.Destination) <=
            4.0f;

        SetTacticalState(
            context,
            entity,
            arrived
                ? CombatOrderStatus.Complete
                : CombatOrderStatus.Retreating,
            EntityId.Invalid,
            default,
            hasTargetPosition: false,
            movementPaused: false);
    }

    private static bool ApplyResupplyPriority(SimulationContext context, EntityId entity)
    {
        if (!context.Entities.HasComponent<ResupplyOrder>(entity)) return false;
        ClearWeaponTarget(context, entity);
        SetMovementAllowed(context, entity, allowed: true);
        SetTacticalState(context, entity, CombatOrderStatus.Resupplying,
            EntityId.Invalid, default, hasTargetPosition: false, movementPaused: false);
        return true;
    }

    private void CoordinateGroupTargets(
        SimulationContext context)
    {
        GatherCombatGroups(context);

        for (int groupIndex = 0;
             groupIndex < _groups.Count;
             groupIndex++)
        {
            EntityId group =
                _groups[groupIndex];

            if (!context.Entities.IsAlive(group) ||
                !context.Entities.TryGetComponent(
                    group,
                    out CombatGroupIntent intent) ||
                intent.Kind is not
                    CombatOrderKind.AttackMove and not
                    CombatOrderKind.HoldPosition ||
                !_membersByGroup.TryGetValue(
                    group,
                    out List<EntityId>? members) ||
                members.Count < 2)
            {
                continue;
            }

            members.Sort();
            BuildGroupCandidates(
                context,
                members);

            if (_candidates.Count == 0)
            {
                continue;
            }

            _assignmentCounts.Clear();

            for (int memberIndex = 0;
                 memberIndex < members.Count;
                 memberIndex++)
            {
                EntityId member =
                    members[memberIndex];

                if (!context.Entities.IsAlive(member) ||
                    ApplyResupplyPriority(context, member) ||
                    !context.Entities.TryGetComponent(
                        member,
                        out WeaponState weaponState) ||
                    !context.Entities.TryGetComponent(
                        member,
                        out WorldTransform memberTransform) ||
                    !TryGetFaction(
                        context.Entities,
                        member,
                        out FactionId faction))
                {
                    continue;
                }

                WeaponDefinition weapon =
                    _weapons.GetRequired(
                        weaponState.WeaponId);
                FirePolicyState policy =
                    context.Entities.TryGetComponent(
                        member,
                        out FirePolicyState configured)
                            ? configured
                            : FirePolicyState.FireAtWill;

                EntityId selected =
                    SelectGroupTarget(
                        context,
                        faction,
                        member,
                        memberTransform.Position,
                        weapon,
                        policy);

                if (!selected.IsValid)
                {
                    continue;
                }

                AssignWeaponTarget(
                    context,
                    member,
                    selected);
                SetMovementAllowed(
                    context,
                    member,
                    allowed: false);

                GroupCandidate selectedCandidate =
                    _candidates.Find(
                        candidate =>
                            candidate.Entity == selected);

                SetTacticalState(
                    context,
                    member,
                    CombatOrderStatus.Engaging,
                    selected,
                    selectedCandidate.Position,
                    hasTargetPosition: true,
                    movementPaused: true);

                _assignmentCounts[selected] =
                    _assignmentCounts.TryGetValue(
                        selected,
                        out int count)
                        ? count + 1
                        : 1;
                _groupAssignmentsThisTick++;
                _totalGroupAssignments++;
            }
        }
    }

    private void GatherCombatGroups(
        SimulationContext context)
    {
        _groups.Clear();

        foreach (List<EntityId> members in
                 _membersByGroup.Values)
        {
            members.Clear();
        }

        foreach (EntityId group in
                 context.Entities.Query<CombatGroupIntent>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            _groups.Add(group);
        }

        foreach (EntityId member in
                 context.Entities.Query<CombatGroupMember>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            CombatGroupMember membership =
                context.Entities.GetComponent<CombatGroupMember>(
                    member);

            if (!context.Entities.IsAlive(membership.Group))
            {
                continue;
            }

            if (!_membersByGroup.TryGetValue(
                    membership.Group,
                    out List<EntityId>? members))
            {
                members = new List<EntityId>();
                _membersByGroup.Add(
                    membership.Group,
                    members);
            }

            members.Add(member);
        }
        _staleGroups.Clear();
        foreach (var pair in _membersByGroup)
            if (pair.Value.Count == 0) _staleGroups.Add(pair.Key);
        foreach (EntityId group in _staleGroups) _membersByGroup.Remove(group);
    }

    private void BuildGroupCandidates(
        SimulationContext context,
        List<EntityId> members)
    {
        if (members.Count == 0 ||
            !TryGetFaction(
                context.Entities,
                members[0],
                out FactionId faction))
        {
            _candidates = [];
            return;
        }

        // Nobody is hit or found while the groups choose, so all groups of a side choose from the same targets.
        if (_candidatesOf.TryGetValue(faction, out List<GroupCandidate>? known))
        {
            _candidates = known;
            return;
        }

        _candidatesOf.Add(faction, _candidates = []);

        foreach (EntityId candidate in
                 context.Entities.Query<Combatant>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            if (!context.Entities.IsAlive(candidate) ||
                !context.Entities.TryGetComponent(
                    candidate,
                    out Combatant combatant) ||
                combatant.Faction == faction ||
                context.Entities.HasComponent<BridgeCombat>(candidate) || context.Entities.HasComponent<SupplyCrate>(candidate) ||
                context.Entities.TryGetComponent(candidate, out Fortification fortification) && fortification.IsTargetedOnlyByOrder ||
                !_intelligence.IsEntityCurrentlyIdentified(
                    faction,
                    candidate))
            {
                continue;
            }

            if (!context.Entities.TryGetComponent(
                    candidate,
                    out WorldTransform transform) ||
                !context.Entities.TryGetComponent(
                    candidate,
                    out HealthState health) ||
                health.IsDepleted ||
                !context.Entities.TryGetComponent(
                    candidate,
                    out Targetable targetable))
            {
                continue;
            }

            int priority =
                context.Entities.TryGetComponent(
                    candidate,
                    out TargetPriority configuredPriority)
                    ? configuredPriority.Value
                    : 0;

            _candidates.Add(
                new GroupCandidate(
                    candidate,
                    transform.Position,
                    targetable.Class,
                    priority));
        }

        _candidates.Sort(
            static (left, right) =>
            {
                int priority =
                    right.Priority.CompareTo(
                        left.Priority);

                return priority != 0
                    ? priority
                    : left.Entity.CompareTo(
                        right.Entity);
            });
    }

    private EntityId SelectGroupTarget(
        SimulationContext context,
        FactionId faction,
        EntityId member,
        Vector3 memberPosition,
        WeaponDefinition weapon,
        in FirePolicyState firePolicy)
    {
        EntityId best =
            EntityId.Invalid;
        int bestAssignments =
            int.MaxValue;
        int bestPriority =
            int.MinValue;
        float bestDistanceSquared =
            float.PositiveInfinity;
        int bestRank = 0;
        TargetChoice choice = weapon.PreferredTargets is null ? default : TargetPreference.ChoiceOf(context.Entities, member);
        bool nearest = TargetPreference.TakesNearest(weapon, choice);

        for (int index = 0;
             index < _candidates.Count;
             index++)
        {
            GroupCandidate candidate =
                _candidates[index];

            // The line of fire samples the ground many times. So the cheap comparisons come first and only a
            // candidate that would be chosen is followed over the terrain.
            float distanceSquared =
                Vector3.DistanceSquared(
                    memberPosition,
                    candidate.Position);
            float range =
                weapon.RangeAgainst(candidate.TargetClass) *
                firePolicy.OpeningRangeFraction;

            if (distanceSquared > range * range ||
                !WeaponSetupSystem.Covers(context.Entities, member, memberPosition, candidate.Position))
            {
                continue;
            }

            int assignments =
                _assignmentCounts.TryGetValue(
                    candidate.Entity,
                    out int count)
                    ? count
                    : 0;
            int rank = weapon.Prefers(candidate.TargetClass) ? 1 : TargetPreference.RankOf(context.Entities, weapon, choice, candidate.Entity);
            bool better = rank != bestRank
                ? rank > bestRank
                : assignments < bestAssignments ||
                (assignments == bestAssignments &&
                 (!nearest && candidate.Priority > bestPriority ||
                  ((nearest || candidate.Priority == bestPriority) &&
                   (distanceSquared < bestDistanceSquared ||
                    (distanceSquared == bestDistanceSquared &&
                     (!best.IsValid ||
                      candidate.Entity < best))))));

            if (!better ||
                !_intelligence.IsEntityCurrentlyIdentified(
                    faction,
                    candidate.Entity) ||
                !_targetAvailability.IsTargetAvailable(
                    member,
                    candidate.Entity) ||
                !GarrisonRules.CanFight(context.Entities, weapon.Effectiveness, candidate.Entity,
                    candidate.TargetClass) ||
                !GarrisonRules.CanAim(context.Entities, member, candidate.Entity) ||
                !firePolicy.Permits(
                    candidate.Entity,
                    candidate.TargetClass) ||
                weapon.NeedsLineOfFire && !_lineOfFire.HasLineOfFire(
                    member,
                    candidate.Entity,
                    memberPosition,
                    candidate.Position))
            {
                continue;
            }

            best =
                candidate.Entity;
            bestRank = rank;
            bestAssignments =
                assignments;
            bestPriority =
                candidate.Priority;
            bestDistanceSquared =
                distanceSquared;
        }

        _ = context;
        _ = member;
        return best;
    }

    private bool HasLegitimateCurrentWeaponTarget(
        SimulationContext context,
        EntityId entity,
        out EntityId target,
        out Vector3 targetPosition)
    {
        target =
            EntityId.Invalid;
        targetPosition =
            default;

        if (!context.Entities.TryGetComponent(
                entity,
                out WeaponState weapon) ||
            !weapon.Target.IsValid ||
            !TryGetLegitimateTarget(
                context,
                entity,
                weapon.Target,
                out WorldTransform transform,
                out _))
        {
            return false;
        }

        target =
            weapon.Target;
        targetPosition =
            transform.Position;
        return true;
    }

    private bool TryGetLegitimateTarget(
        SimulationContext context,
        EntityId source,
        EntityId target,
        out WorldTransform targetTransform,
        out Targetable targetable)
    {
        targetTransform =
            default;
        targetable =
            default;

        if (!target.IsValid ||
            !context.Entities.IsAlive(target) ||
            !TryGetFaction(
                context.Entities,
                source,
                out FactionId sourceFaction) ||
            !context.Entities.TryGetComponent(
                target,
                out Combatant targetCombatant) ||
            targetCombatant.Faction == sourceFaction ||
            !_intelligence.IsEntityCurrentlyIdentified(
                sourceFaction,
                target))
        {
            return false;
        }

        if (!context.Entities.TryGetComponent(
                target,
                out HealthState health) ||
            health.IsDepleted ||
            !context.Entities.TryGetComponent(
                target,
                out Targetable resolvedTargetable))
        {
            return false;
        }

        if (context.Entities.TryGetComponent(
                source,
                out WeaponState weaponState))
        {
            WeaponDefinition weapon =
                _weapons.GetRequired(
                    weaponState.WeaponId);

            if (!GarrisonRules.CanFight(context.Entities, weapon.Effectiveness, target, resolvedTargetable.Class) || !GarrisonRules.CanAim(context.Entities, source, target))
            {
                return false;
            }
        }

        if (!context.Entities.TryGetComponent(
                target,
                out targetTransform))
        {
            return false;
        }

        targetable =
            resolvedTargetable;
        return true;
    }

    private static bool TryGetFaction(
        EntityRegistry entities,
        EntityId entity,
        out FactionId faction)
    {
        if (entities.TryGetComponent(
                entity,
                out Combatant combatant))
        {
            faction =
                combatant.Faction;
            return faction.IsSpecified;
        }

        if (entities.TryGetComponent(
                entity,
                out IntelligenceSignature signature))
        {
            faction =
                signature.Faction;
            return faction.IsSpecified;
        }

        faction =
            FactionId.None;
        return false;
    }

    private static void AssignWeaponTarget(
        SimulationContext context,
        EntityId entity,
        EntityId target)
    {
        if (!context.Entities.TryGetComponent(
                entity,
                out WeaponState weapon))
        {
            return;
        }

        if (weapon.Target == target)
        {
            return;
        }

        context.Entities.SetComponent(
            entity,
            weapon with
            {
                Target = target
            });
    }

    private static void ClearWeaponTarget(
        SimulationContext context,
        EntityId entity)
    {
        if (!context.Entities.TryGetComponent(
                entity,
                out WeaponState weapon) ||
            !weapon.Target.IsValid)
        {
            return;
        }

        context.Entities.SetComponent(
            entity,
            weapon with
            {
                Target = EntityId.Invalid
            });
    }

    private static bool CanNavigate(
        SimulationContext context,
        EntityId entity) =>
        context.Entities.HasComponent<GroundMovement>(entity) &&
        context.Entities.HasComponent<GroundMovementState>(entity) &&
        context.Entities.HasComponent<NavigationAgent>(entity) ||
        context.Entities.HasComponent<AirMovementState>(entity);

    private static void EnsureMovementTowardDestination(
        SimulationContext context,
        EntityId entity,
        in CombatOrderState order)
    {
        if (!order.HasDestination ||
            context.Entities.HasComponent<MovementOrder>(entity) ||
            context.Entities.HasComponent<NavigationPendingPath>(entity) ||
            context.Entities.HasComponent<NavigationRouteState>(entity) ||
            context.Entities.HasComponent<MovementGroupMember>(entity))
        {
            return;
        }

        var movement =
            new MovementOrder(
                order.Issuer,
                order.Destination,
                order.SubmittedAtTick,
                context.Tick);

        context.Entities.AddComponent(
            entity,
            movement);
    }

    private static void IssueChaseMovement(
        SimulationContext context,
        EntityId entity,
        in CombatOrderState order,
        Vector3 targetPosition)
    {
        // Keep the pending search and its waypoints until the target moves.
        // Replacing the order every tick prevents navigation from advancing.
        if (TacticalCommandUtilities.TryGetMovementIntent(context, entity, out MovementOrder current) &&
            HorizontalDistanceSquared(current.WorldTarget, targetPosition) <= 16.0f)
        {
            return;
        }

        var movement =
            new MovementOrder(
                order.Issuer,
                targetPosition,
                order.SubmittedAtTick,
                context.Tick);

        if (context.Entities.HasComponent<MovementOrder>(entity))
        {
            context.Entities.SetComponent(
                entity,
                movement);
        }
        else
        {
            context.Entities.AddComponent(
                entity,
                movement);
        }
    }

    private static void ClearChaseMovement(
        SimulationContext context,
        EntityId entity)
    {
        TacticalCommandUtilities.RemoveIfPresent<MovementOrder>(
            context,
            entity);
        TacticalCommandUtilities.RemoveIfPresent<NavigationPendingPath>(
            context,
            entity);
        TacticalCommandUtilities.RemoveIfPresent<NavigationRouteState>(
            context,
            entity);
        TacticalCommandUtilities.RemoveIfPresent<NavigationFailureState>(
            context,
            entity);
    }

    private static void SetMovementAllowed(
        SimulationContext context,
        EntityId entity,
        bool allowed)
    {
        var constraint =
            new TacticalMovementConstraint(allowed);

        if (context.Entities.HasComponent<
                TacticalMovementConstraint>(entity))
        {
            context.Entities.SetComponent(
                entity,
                constraint);
        }
        else
        {
            context.Entities.AddComponent(
                entity,
                constraint);
        }
    }

    internal static void SetTacticalState(
        SimulationContext context,
        EntityId entity,
        CombatOrderStatus status,
        EntityId target,
        Vector3 targetPosition,
        bool hasTargetPosition,
        bool movementPaused)
    {
        bool resupplyRequested =
            context.Entities.TryGetComponent(
                entity,
                out TacticalCombatState existing) &&
            existing.ResupplyRequested;

        var state =
            new TacticalCombatState(
                status,
                target,
                targetPosition,
                hasTargetPosition,
                movementPaused,
                resupplyRequested,
                context.Tick);

        if (context.Entities.HasComponent<TacticalCombatState>(entity))
        {
            context.Entities.SetComponent(
                entity,
                state);
        }
        else
        {
            context.Entities.AddComponent(
                entity,
                state);
        }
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

    private readonly record struct GroupCandidate(
        EntityId Entity,
        Vector3 Position,
        TargetClass TargetClass,
        int Priority);
}
