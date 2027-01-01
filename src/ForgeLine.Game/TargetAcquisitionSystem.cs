using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public readonly record struct TargetAcquisitionMetrics(
    int ScansThisTick,
    int CandidatesThisTick,
    int AcquisitionsThisTick,
    int ReacquisitionsThisTick,
    int RejectionsThisTick,
    ulong TotalScans,
    ulong TotalCandidates,
    ulong TotalAcquisitions,
    ulong TotalReacquisitions,
    ulong TotalRejections,
    ulong FriendlyRejections,
    ulong TargetClassRejections,
    ulong RangeRejections,
    ulong AvailabilityRejections,
    ulong LineOfFireRejections,
    ulong FirePolicyRejections);

public readonly record struct TargetRejectionDebugEntry(
    EntityId Source,
    EntityId Candidate,
    Vector3 CandidatePosition,
    TargetRejectionReason Reason);

public sealed class TargetAcquisitionSystem : ISimulationSystem
{
    private const int MaximumDebugRejections = 256;
    private const int AirTargetPriority = 1_000;
    // More than any priority that a unit has by itself.
    private const int PreferredTargetPriority = 1_000;
    private const int PreferenceIntervalTicks = 10;

    private readonly WeaponCatalog _weapons;
    private readonly SpatialGridIndex? _spatialIndex;
    private readonly ITargetAvailabilityPolicy _targetAvailability;
    private readonly ILineOfFirePolicy _lineOfFire;
    private readonly SpatialQueryBuffer _queryBuffer = new(256);
    private readonly List<TargetRejectionDebugEntry> _debugRejections =
        new(MaximumDebugRejections);

    private const int SourcesPerBatch = 48;
    // Each of these looks for the targets of some weapons while others do the same. They only differ in what they count.
    private readonly List<TargetAcquisitionSystem> _helpers = [];
    private readonly List<EntityId> _sources = [];
    private readonly FactionLookup _factions;
    private readonly SharedAirTargets? _shared;
    private int _scansThisTick;
    private int _candidatesThisTick;
    private int _acquisitionsThisTick;
    private int _reacquisitionsThisTick;
    private int _rejectionsThisTick;

    private ulong _totalScans;
    private ulong _totalCandidates;
    private ulong _totalAcquisitions;
    private ulong _totalReacquisitions;
    private ulong _totalRejections;
    private ulong _friendlyRejections;
    private ulong _targetClassRejections;
    private ulong _rangeRejections;
    private ulong _availabilityRejections;
    private ulong _lineOfFireRejections;
    private ulong _firePolicyRejections;

    public TargetAcquisitionSystem(
        WeaponCatalog weapons,
        SpatialGridIndex? spatialIndex = null,
        ITargetAvailabilityPolicy? targetAvailability = null,
        ILineOfFirePolicy? lineOfFire = null)
    {
        _factions = new();
        _weapons = weapons ??
            throw new ArgumentNullException(nameof(weapons));
        _spatialIndex = spatialIndex;
        _targetAvailability =
            targetAvailability ??
            AlwaysTargetAvailablePolicy.Instance;
        _lineOfFire =
            lineOfFire ??
            UnobstructedLineOfFirePolicy.Instance;
    }

    private TargetAcquisitionSystem(TargetAcquisitionSystem owner)
    {
        (_weapons, _spatialIndex, _targetAvailability, _lineOfFire, _factions, _shared, Terrain) =
            (owner._weapons, owner._spatialIndex, owner._targetAvailability, owner._lineOfFire, owner._factions, owner._shared, owner.Terrain);
    }

    public SimulationPhase Phase => SimulationPhase.Sensors;

    public bool DebugCaptureEnabled { get; set; }

    /// <summary>Seeking missiles only find what flies low over it.</summary>
    public ITerrainQuery? Terrain { get; init; }

    /// <summary>Launchers that share targets leave one to the others when they have no missile left.</summary>
    public InventoryStore? Inventories { init => _shared = value is null ? null : new(value, _weapons); }

    public IReadOnlyList<TargetRejectionDebugEntry> DebugRejections =>
        _debugRejections;

    public TargetAcquisitionMetrics Metrics =>
        new(
            _scansThisTick,
            _candidatesThisTick,
            _acquisitionsThisTick,
            _reacquisitionsThisTick,
            _rejectionsThisTick,
            _totalScans,
            _totalCandidates,
            _totalAcquisitions,
            _totalReacquisitions,
            _totalRejections,
            _friendlyRejections,
            _targetClassRejections,
            _rangeRejections,
            _availabilityRejections,
            _lineOfFireRejections,
            _firePolicyRejections);

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        ResetTickMetrics();
        _shared?.Collect(context);
        _factions.Collect<Combatant>(context.Entities, static combatant => combatant.Faction);

        _sources.Clear();
        foreach (EntityId source in
                 context.Entities.Query<WeaponState, WorldTransform>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            _sources.Add(source);
        }

        if (!context.Jobs.IsAvailable || DebugCaptureEnabled || _spatialIndex is null)
        {
            Acquire(context, CollectionsMarshal.AsSpan(_sources), shared: null);
            return;
        }

        // A weapon reads what others are, not what they aim at, and only changes its own target. Launchers that share
        // their targets are the exception, so they choose one after another.
        int batches = (_sources.Count + SourcesPerBatch - 1) / SourcesPerBatch;
        while (_helpers.Count < batches) _helpers.Add(new(this));
        context.Jobs.Run(batches, batch =>
        {
            TargetAcquisitionSystem helper = _helpers[batch];
            helper.ResetCounts();
            int first = batch * SourcesPerBatch;
            helper.Acquire(context, CollectionsMarshal.AsSpan(_sources).Slice(first, Math.Min(SourcesPerBatch, _sources.Count - first)), shared: false);
        });
        for (int batch = 0; batch < batches; batch++) Add(_helpers[batch]);
        Acquire(context, CollectionsMarshal.AsSpan(_sources), shared: true);
    }

    /// <param name="shared">Whether only weapons that share their targets count, or only the others. Null takes all.</param>
    private void Acquire(SimulationContext context, ReadOnlySpan<EntityId> sources, bool? shared)
    {
        foreach (EntityId source in sources)
        {
            // Whoever fights inside a building has no eyes for anything else, and fighters choose their target themselves.
            if (!context.Entities.TryGetComponent(
                    source,
                    out Combatant sourceCombatant) ||
                context.Entities.HasComponent<CloseCombat>(source) || context.Entities.HasComponent<AirFighter>(source))
            {
                continue;
            }

            WeaponState weaponState =
                context.Entities.GetComponent<WeaponState>(
                    source);
            WorldTransform sourceTransform =
                context.Entities.GetComponent<WorldTransform>(
                    source);
            WeaponDefinition weapon =
                _weapons.GetRequired(
                    weaponState.WeaponId);
            if (shared is { } only && weapon.SharesTargets != only) continue;
            FirePolicyState firePolicy = FirePolicyRules.PolicyOf(context.Entities, source);

            if (firePolicy.Policy == FirePolicy.HoldFire)
            {
                continue;
            }

            bool hadTarget = weaponState.Target.IsValid;
            if (hadTarget &&
                IsValidTarget(
                    context,
                    source,
                    sourceCombatant,
                    sourceTransform,
                    weapon,
                    firePolicy,
                    weaponState.Target,
                    requireTargetable: false,
                    recordRejection: false,
                    out _,
                    out _))
            {
                TurnToTheAir(context, source, sourceCombatant, sourceTransform, weapon, firePolicy, weaponState);
                TurnToABetterTarget(context, source, sourceCombatant, sourceTransform, weapon, firePolicy, weaponState);
                TurnToAFreeTarget(context, source, sourceCombatant, sourceTransform, weapon, firePolicy, weaponState);
                continue;
            }

            if (hadTarget)
            {
                weaponState =
                    weaponState with
                    {
                        Target = EntityId.Invalid
                    };
                context.Entities.SetComponent(
                    source,
                    weaponState);
                if (weapon.SharesTargets) _shared?.Follow(context, source);
            }

            bool autoTargetEnabled =
                !context.Entities.TryGetComponent(
                    source,
                    out AutoTargetState autoTarget) ||
                autoTarget.Enabled;

            if (!autoTargetEnabled)
            {
                continue;
            }

            _scansThisTick++;
            _totalScans++;

            EntityId selected =
                firePolicy.Policy == FirePolicy.ReturnFire
                    ? AcquireRetaliationTarget(
                        context,
                        source,
                        sourceCombatant,
                        sourceTransform,
                        weapon,
                        firePolicy)
                    : AcquireBestTarget(
                        context,
                        source,
                        sourceCombatant,
                        sourceTransform,
                        weapon,
                        firePolicy);

            if (!selected.IsValid)
            {
                continue;
            }

            context.Entities.SetComponent(
                source,
                weaponState with
                {
                    Target = selected
                });
            if (weapon.SharesTargets) _shared?.Follow(context, source);

            _acquisitionsThisTick++;
            _totalAcquisitions++;

            if (hadTarget)
            {
                _reacquisitionsThisTick++;
                _totalReacquisitions++;
            }
        }
    }

    // Other weapons keep a valid target. One that is made for the air does not wait until it is destroyed.
    private void TurnToTheAir(
        SimulationContext context,
        EntityId source,
        in Combatant sourceCombatant,
        in WorldTransform sourceTransform,
        WeaponDefinition weapon,
        in FirePolicyState firePolicy,
        in WeaponState weaponState)
    {
        if (weapon.AirBurst is null || firePolicy.Policy == FirePolicy.ReturnFire ||
            FirePolicyRules.ClassOf(context.Entities, weaponState.Target) is { } current && weapon.Prefers(current) ||
            context.Entities.TryGetComponent(source, out AutoTargetState automatic) && !automatic.Enabled ||
            context.Entities.GetComponentCount<AirMovementState>() == 0)
        {
            return;
        }

        EntityId best = AcquireBestTarget(context, source, sourceCombatant, sourceTransform, weapon, firePolicy);
        if (best.IsValid && FirePolicyRules.ClassOf(context.Entities, best) is { } found && weapon.Prefers(found))
            context.Entities.SetComponent(source, weaponState with { Target = best });
    }

    // Somebody more valuable may come into sight while the weapon still aims at an ordinary target.
    private void TurnToABetterTarget(
        SimulationContext context,
        EntityId source,
        in Combatant sourceCombatant,
        in WorldTransform sourceTransform,
        WeaponDefinition weapon,
        in FirePolicyState firePolicy,
        in WeaponState weaponState)
    {
        if (weapon.PreferredTargets is not { Count: > 0 } groups || firePolicy.Policy == FirePolicy.ReturnFire ||
            (context.Tick.Value + source.Index) % PreferenceIntervalTicks != 0 ||
            context.Entities.TryGetComponent(source, out AutoTargetState automatic) && !automatic.Enabled ||
            TargetPreference.ChoiceOf(context.Entities, source) is var choice && choice == TargetChoice.Nearest)
        {
            return;
        }

        int current = TargetPreference.RankOf(context.Entities, weapon, choice, weaponState.Target);
        if (current == groups.Count) return;
        EntityId best = AcquireBestTarget(context, source, sourceCombatant, sourceTransform, weapon, firePolicy);
        if (best.IsValid && TargetPreference.RankOf(context.Entities, weapon, choice, best) > current)
            context.Entities.SetComponent(source, weaponState with { Target = best });
    }

    // Of several launchers with the same target all but the last one look for another.
    private void TurnToAFreeTarget(
        SimulationContext context,
        EntityId source,
        in Combatant sourceCombatant,
        in WorldTransform sourceTransform,
        WeaponDefinition weapon,
        in FirePolicyState firePolicy,
        in WeaponState weaponState)
    {
        if (!weapon.SharesTargets || _shared is null || firePolicy.Policy == FirePolicy.ReturnFire ||
            context.Entities.TryGetComponent(source, out AutoTargetState automatic) && !automatic.Enabled ||
            _shared.IsFree(sourceCombatant.Faction, source, weaponState.Target) || IsOrdered(context.Entities, source, weaponState.Target))
        {
            return;
        }

        EntityId best = AcquireBestTarget(context, source, sourceCombatant, sourceTransform, weapon, firePolicy);
        if (!best.IsValid || best == weaponState.Target || !_shared.IsFree(sourceCombatant.Faction, source, best)) return;
        context.Entities.SetComponent(source, weaponState with { Target = best });
        _shared.Follow(context, source);
    }

    private static bool IsOrdered(EntityRegistry entities, EntityId source, EntityId target) =>
        entities.TryGetComponent(source, out CombatOrderState order) && order.ExplicitTarget == target;

    private EntityId AcquireRetaliationTarget(
        SimulationContext context,
        EntityId source,
        in Combatant sourceCombatant,
        in WorldTransform sourceTransform,
        WeaponDefinition weapon,
        in FirePolicyState firePolicy)
    {
        EntityId retaliationTarget =
            firePolicy.RetaliationTarget;

        if (!retaliationTarget.IsValid)
        {
            return EntityId.Invalid;
        }

        _candidatesThisTick++;
        _totalCandidates++;

        return IsValidTarget(
            context,
            source,
            sourceCombatant,
            sourceTransform,
            weapon,
            firePolicy,
            retaliationTarget,
            requireTargetable: false,
            recordRejection: true,
            out _,
            out _)
                ? retaliationTarget
                : EntityId.Invalid;
    }

    private EntityId AcquireBestTarget(
        SimulationContext context,
        EntityId source,
        in Combatant sourceCombatant,
        in WorldTransform sourceTransform,
        WeaponDefinition weapon,
        in FirePolicyState firePolicy)
    {
        EntityId best = EntityId.Invalid;
        int bestPriority = int.MinValue;
        float bestDistanceSquared = float.PositiveInfinity;

        if (_spatialIndex is not null)
        {
            _spatialIndex.QueryRadius(
                sourceTransform.Position,
                weapon.RangeMeters,
                _queryBuffer,
                // The choice below does not depend on the order. Only the recorded rejections do.
                order: DebugCaptureEnabled ? SpatialQueryOrder.StableEntityId : SpatialQueryOrder.Unspecified);

            ReadOnlySpan<EntityId> candidates =
                _queryBuffer.Results;

            for (int index = 0;
                 index < candidates.Length;
                 index++)
            {
                ConsiderCandidate(
                    context,
                    source,
                    sourceCombatant,
                    sourceTransform,
                    weapon,
                    firePolicy,
                    candidates[index],
                    ref best,
                    ref bestPriority,
                    ref bestDistanceSquared);
            }
        }
        else
        {
            foreach (EntityId candidate in
                     context.Entities.Query<Combatant, WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
            {
                ConsiderCandidate(
                    context,
                    source,
                    sourceCombatant,
                    sourceTransform,
                    weapon,
                    firePolicy,
                    candidate,
                    ref best,
                    ref bestPriority,
                    ref bestDistanceSquared);
            }
        }

        return best;
    }

    private void ConsiderCandidate(
        SimulationContext context,
        EntityId source,
        in Combatant sourceCombatant,
        in WorldTransform sourceTransform,
        WeaponDefinition weapon,
        in FirePolicyState firePolicy,
        EntityId candidate,
        ref EntityId best,
        ref int bestPriority,
        ref float bestDistanceSquared)
    {
        if (candidate == source)
        {
            return;
        }

        _candidatesThisTick++;
        _totalCandidates++;

        // Most units around a weapon are its own. They need not be copied to see that.
        if (!DebugCaptureEnabled && _factions.IsOf(candidate, sourceCombatant.Faction))
        {
            _rejectionsThisTick++;
            _totalRejections++;
            _friendlyRejections++;
            return;
        }

        if (!IsValidTarget(
                context,
                source,
                sourceCombatant,
                sourceTransform,
                weapon,
                firePolicy,
                candidate,
                requireTargetable: true,
                recordRejection: true,
                out int priority,
                out float distanceSquared))
        {
            return;
        }

        if (priority > bestPriority ||
            (priority == bestPriority &&
             (distanceSquared < bestDistanceSquared ||
              (distanceSquared == bestDistanceSquared &&
               (!best.IsValid ||
                candidate < best)))))
        {
            best = candidate;
            bestPriority = priority;
            bestDistanceSquared = distanceSquared;
        }
    }

    private bool IsValidTarget(
        SimulationContext context,
        EntityId source,
        in Combatant sourceCombatant,
        in WorldTransform sourceTransform,
        WeaponDefinition weapon,
        in FirePolicyState firePolicy,
        EntityId candidate,
        bool requireTargetable,
        bool recordRejection,
        out int priority,
        out float distanceSquared)
    {
        priority = 0;
        distanceSquared = float.PositiveInfinity;
        Vector3 candidatePosition = default;

        if (!candidate.IsValid ||
            !context.Entities.IsAlive(candidate))
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.Dead,
                recordRejection);
            return false;
        }

        if (!context.Entities.TryGetComponent(
                candidate,
                out Combatant targetCombatant) ||
            targetCombatant.Faction == sourceCombatant.Faction)
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.Friendly,
                recordRejection);
            return false;
        }

        // Shared crossing destruction is an explicit order, never automatic target acquisition.
        if (requireTargetable && context.Entities.HasComponent<BridgeCombat>(candidate)) return false;
        // A crate is worth more than its wreck, so units fire at it only on order.
        if (requireTargetable && context.Entities.HasComponent<SupplyCrate>(candidate)) return false;

        // Nor may a wall draw the fire away from the units behind it.
        if (requireTargetable && context.Entities.TryGetComponent(candidate, out Fortification fortification) &&
            fortification.IsTargetedOnlyByOrder) return false;
        if (!GarrisonRules.CanAim(context.Entities, source, candidate)) return false;

        bool hasTargetClass =
            context.Entities.TryGetComponent(
                candidate,
                out Targetable targetable);

        if (requireTargetable &&
            !hasTargetClass)
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.NotTargetable,
                recordRejection);
            return false;
        }

        if (hasTargetClass &&
            !GarrisonRules.CanFight(context.Entities, weapon.Effectiveness, candidate, targetable.Class))
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.UnsupportedTargetClass,
                recordRejection);
            return false;
        }

        if (!context.Entities.TryGetComponent(
                candidate,
                out HealthState health) ||
            health.IsDepleted)
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.MissingHealth,
                recordRejection);
            return false;
        }

        if (!context.Entities.TryGetComponent(
                candidate,
                out WorldTransform targetTransform))
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.MissingTransform,
                recordRejection);
            return false;
        }

        candidatePosition =
            targetTransform.Position;
        Vector3 delta =
            targetTransform.Position -
            sourceTransform.Position;
        distanceSquared =
            delta.LengthSquared();
        float range = RadarOperation.RangeOf(context.Entities, source, weapon, hasTargetClass ? targetable.Class : null);
        float rangeSquared = range * range;

        if (distanceSquared > rangeSquared)
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.OutOfRange,
                recordRejection);
            return false;
        }

        if (distanceSquared < weapon.MinimumRangeMeters * weapon.MinimumRangeMeters)
        {
            Reject(source, candidate, candidatePosition, TargetRejectionReason.TooClose, recordRejection);
            return false;
        }

        if (LauncherRadar.IsOff(context.Entities, source))
        {
            Reject(source, candidate, candidatePosition, TargetRejectionReason.RadarOff, recordRejection);
            return false;
        }

        if (weapon.SharesTargets && _shared?.IsCovered(sourceCombatant.Faction, source, candidate, health.Current) == true && !IsOrdered(context.Entities, source, candidate))
        {
            Reject(source, candidate, candidatePosition, TargetRejectionReason.Covered, recordRejection);
            return false;
        }

        if (!SeekerLock.Reaches(Terrain, weapon, candidatePosition))
        {
            Reject(source, candidate, candidatePosition, TargetRejectionReason.TooHigh, recordRejection);
            return false;
        }

        if (!WeaponSetupSystem.Covers(context.Entities, source, sourceTransform.Position, candidatePosition))
        {
            Reject(source, candidate, candidatePosition, TargetRejectionReason.OutsideArc, recordRejection);
            return false;
        }

        if (!_targetAvailability.IsTargetAvailable(
                source,
                candidate))
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.UnavailableIntelligence,
                recordRejection);
            return false;
        }

        if (weapon.NeedsLineOfFire && !_lineOfFire.HasLineOfFire(
                source,
                candidate,
                sourceTransform.Position,
                targetTransform.Position))
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.BlockedLineOfFire,
                recordRejection);
            return false;
        }

        // Whoever already fires goes on while the target is in range.
        float openingRange = range * firePolicy.OpeningRangeFraction;
        if (!firePolicy.Permits(candidate, hasTargetClass ? targetable.Class : null) ||
            requireTargetable && distanceSquared > openingRange * openingRange)
        {
            Reject(
                source,
                candidate,
                candidatePosition,
                TargetRejectionReason.FirePolicy,
                recordRejection);
            return false;
        }

        if (context.Entities.TryGetComponent(
                candidate,
                out TargetPriority targetPriority))
        {
            priority =
                targetPriority.Value;
        }

        if (hasTargetClass && weapon.Prefers(targetable.Class)) priority += AirTargetPriority;
        if (weapon.SharesTargets && _shared is not null)
        {
            // A drone is worth a missile only when nothing else flies.
            if (hasTargetClass && targetable.Class != TargetClass.Drone) priority += AirTargetPriority;
            if (_shared.IsFree(sourceCombatant.Faction, source, candidate)) priority += SharedAirTargets.FreePriority;
        }
        if (weapon.PreferredTargets is not null)
        {
            TargetChoice choice = TargetPreference.ChoiceOf(context.Entities, source);
            priority = TargetPreference.TakesNearest(weapon, choice)
                ? 0
                : priority + TargetPreference.RankOf(context.Entities, weapon, choice, candidate) * PreferredTargetPriority;
        }

        return true;
    }

    private void Reject(
        EntityId source,
        EntityId candidate,
        Vector3 candidatePosition,
        TargetRejectionReason reason,
        bool recordDebug)
    {
        _rejectionsThisTick++;
        _totalRejections++;

        switch (reason)
        {
            case TargetRejectionReason.Friendly:
                _friendlyRejections++;
                break;
            case TargetRejectionReason.UnsupportedTargetClass:
                _targetClassRejections++;
                break;
            case TargetRejectionReason.OutOfRange:
                _rangeRejections++;
                break;
            case TargetRejectionReason.UnavailableIntelligence:
                _availabilityRejections++;
                break;
            case TargetRejectionReason.BlockedLineOfFire:
                _lineOfFireRejections++;
                break;
            case TargetRejectionReason.FirePolicy:
                _firePolicyRejections++;
                break;
        }

        if (!DebugCaptureEnabled ||
            !recordDebug ||
            _debugRejections.Count >= MaximumDebugRejections)
        {
            return;
        }

        _debugRejections.Add(
            new TargetRejectionDebugEntry(
                source,
                candidate,
                candidatePosition,
                reason));
    }

    private void ResetCounts()
    {
        ResetTickMetrics();
        _totalScans = _totalCandidates = _totalAcquisitions = _totalReacquisitions = _totalRejections = 0;
        _friendlyRejections = _targetClassRejections = _rangeRejections = _availabilityRejections = _lineOfFireRejections = _firePolicyRejections = 0;
    }

    private void Add(TargetAcquisitionSystem helper)
    {
        _scansThisTick += helper._scansThisTick;
        _candidatesThisTick += helper._candidatesThisTick;
        _acquisitionsThisTick += helper._acquisitionsThisTick;
        _reacquisitionsThisTick += helper._reacquisitionsThisTick;
        _rejectionsThisTick += helper._rejectionsThisTick;
        _totalScans += helper._totalScans;
        _totalCandidates += helper._totalCandidates;
        _totalAcquisitions += helper._totalAcquisitions;
        _totalReacquisitions += helper._totalReacquisitions;
        _totalRejections += helper._totalRejections;
        _friendlyRejections += helper._friendlyRejections;
        _targetClassRejections += helper._targetClassRejections;
        _rangeRejections += helper._rangeRejections;
        _availabilityRejections += helper._availabilityRejections;
        _lineOfFireRejections += helper._lineOfFireRejections;
        _firePolicyRejections += helper._firePolicyRejections;
    }

    private void ResetTickMetrics()
    {
        _scansThisTick = 0;
        _candidatesThisTick = 0;
        _acquisitionsThisTick = 0;
        _reacquisitionsThisTick = 0;
        _rejectionsThisTick = 0;
        _debugRejections.Clear();
    }
}
