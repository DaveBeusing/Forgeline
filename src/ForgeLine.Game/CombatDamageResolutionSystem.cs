using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public readonly record struct CombatDamageResolutionMetrics(
    ulong ArmoredHits,
    ulong FrontHits,
    ulong SideHits,
    ulong RearHits,
    ulong TopHits,
    double TotalMitigatedDamage);

public sealed class CombatDamageResolutionSystem : ISimulationSystem
{
    private const float AreaHeightMeters = 32;

    private readonly CombatRuntime _runtime;
    private readonly WeaponCatalog? _weapons;
    private readonly HitDamageRules _rules;
    private readonly ArtilleryWeaponCatalog? _artilleryWeapons;
    private readonly SpatialGridIndex? _spatialIndex;
    private readonly SpatialQueryBuffer _nearFireQuery = new(64);
    private int _impactsSearched;

    private ulong _armoredHits;
    private ulong _frontHits;
    private ulong _sideHits;
    private ulong _rearHits;
    private ulong _topHits;
    private double _totalMitigatedDamage;

    public CombatDamageResolutionSystem(
        CombatRuntime runtime,
        WeaponCatalog? weapons = null,
        ArmorCatalog? armor = null,
        ArtilleryWeaponCatalog? artilleryWeapons = null,
        CoverMap? cover = null,
        SpatialGridIndex? spatialIndex = null)
    {
        _runtime = runtime ??
            throw new ArgumentNullException(nameof(runtime));
        _weapons = weapons;
        _artilleryWeapons = artilleryWeapons;
        _rules = new(weapons, armor, artilleryWeapons, cover ?? new CoverMap(TacticalAreaSet.Empty));
        _spatialIndex = spatialIndex;
    }

    public SimulationPhase Phase =>
        SimulationPhase.DamageResolution;

    public CombatDamageResolutionMetrics Metrics =>
        new(
            _armoredHits,
            _frontHits,
            _sideHits,
            _rearHits,
            _topHits,
            _totalMitigatedDamage);

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _runtime.BeginTick(context.Tick);
        _impactsSearched = 0;
        foreach (PendingGroundImpact impact in _runtime.PendingGroundImpacts)
        {
            SuppressNearby(context, impact.Source, EntityId.Invalid, impact.Weapon, impact.Position, impact.IncomingDirection);
        }

        ReadOnlySpan<PendingCombatDamage> pending =
            _runtime.PendingDamage;

        for (int index = 0;
             index < pending.Length;
             index++)
        {
            PendingCombatDamage request =
                pending[index];

            if (request.DeveloperCorrelation == Guid.Empty)
            {
                SuppressNearby(context, request.Source, request.Target, request.Weapon, request.Position, request.IncomingDirection);
            }

            if (!context.Entities.IsAlive(
                    request.Target) ||
                !context.Entities.TryGetComponent(
                    request.Target,
                    out HealthState health) ||
                health.IsDepleted)
            {
                continue;
            }

            bool reaches = _rules.TryResolve(context.Entities, request.Target, request.Weapon, request.Damage, request.IncomingDirection,
                    request.Source.IsValid && request.DeveloperCorrelation == Guid.Empty, out DamagePayload resolvedDamage, out ArmorDamageResult? armorResult);
            if (armorResult is { } armored) CountArmoredHit(armored);
            if (!reaches) continue;

            HealthState updated =
                health.ApplyDamage(
                    resolvedDamage,
                    out double appliedDamage);

            ApplySuppression(
                context,
                request,
                health,
                appliedDamage);

            if (appliedDamage <= 0.0)
            {
                if (armorResult.HasValue) _runtime.RecordDamage(request, 0, armorResult);
                continue;
            }

            context.Entities.SetComponent(
                request.Target,
                updated);
            if (request.DeveloperCorrelation == Guid.Empty)
                UnitExperienceRules.RecordDamage(context.Entities, request.Source, request.Target, appliedDamage, updated.IsDepleted, context.Tick);
            RecordRetaliation(
                context,
                request);
            _runtime.RecordDamage(
                request,
                appliedDamage, armorResult);

            if (updated.IsDepleted)
            {
                _runtime.QueueHealthDestruction(
                    request);
            }
        }

        _runtime.ClearPendingDamage();
    }

    private void CountArmoredHit(in ArmorDamageResult result)
    {
        _armoredHits++;
        _totalMitigatedDamage += result.MitigatedDamage;
        switch (result.Zone)
        {
            case ArmorZone.Front:
                _frontHits++;
                break;
            case ArmorZone.Side:
                _sideHits++;
                break;
            case ArmorZone.Rear:
                _rearHits++;
                break;
            case ArmorZone.Top:
                _topHits++;
                break;
            default:
                throw new InvalidOperationException(
                    $"Unsupported armor zone '{result.Zone}'.");
        }
    }

    /// <summary>
    /// The unit that was hit gets the stronger of two effects, never both: the one from its lost health, and the one
    /// of a shot at its feet. The second also covers hits that did no damage.
    /// </summary>
    private void ApplySuppression(
        SimulationContext context,
        in PendingCombatDamage request,
        in HealthState healthBeforeDamage,
        double appliedDamage)
    {
        if (!TryGetSuppressible(context, request.Target, out SuppressionProfile profile, out SuppressionState current))
        {
            return;
        }

        SuppressionState updated =
            SuppressionRules.ApplyImpact(
                current,
                profile,
                healthBeforeDamage,
                appliedDamage,
                context.Tick);

        if (request.DeveloperCorrelation == Guid.Empty &&
            DirectSuppression(request.Weapon) is { } nearFire &&
            context.Entities.TryGetComponent(request.Target, out WorldTransform pose))
        {
            SuppressionState nearby = SuppressionRules.Raise(current, profile,
                nearFire.PerShot * Protection(context, request.Target, pose.Position, request.IncomingDirection), context.Tick);
            if (nearby.Value > updated.Value) updated = nearby;
        }

        if (updated != current) StoreSuppression(context, request.Target, updated with { FireDirection = request.IncomingDirection });
    }

    /// <summary>Suppresses enemy infantry around an impact and along the last meters of the shot.</summary>
    private void SuppressNearby(
        SimulationContext context,
        EntityId source,
        EntityId target,
        WeaponId weapon,
        Vector3 impact,
        Vector3 direction)
    {
        if (_spatialIndex is null ||
            _impactsSearched >= SuppressiveFire.MaximumImpactsPerTick ||
            (DirectSuppression(weapon) ?? BurstSuppression(target, weapon)) is not { } nearFire)
        {
            return;
        }

        // Fire never suppresses the shooter's own side. If the shooter is gone, only the side it hit reacts.
        bool knownShooter = context.Entities.TryGetComponent(source, out Combatant shooter);
        if (!knownShooter && !context.Entities.TryGetComponent(target, out shooter)) return;

        _impactsSearched++;
        bool burst = !target.IsValid && DirectSuppression(weapon) is null;
        Vector3 trail = -direction * SuppressiveFire.TrailMeters;
        var reach = new Vector3(nearFire.RadiusMeters, AreaHeightMeters, nearFire.RadiusMeters);
        _spatialIndex.QueryAabb(
            new AxisAlignedBounds(
                Vector3.Min(impact, impact + trail) - reach,
                Vector3.Max(impact, impact + trail) + reach),
            _nearFireQuery,
            order: SpatialQueryOrder.StableEntityId);
        ReadOnlySpan<EntityId> candidates = _nearFireQuery.Results;
        if (candidates.Length > SuppressiveFire.MaximumCandidatesPerImpact)
            candidates = candidates[..SuppressiveFire.MaximumCandidatesPerImpact];

        foreach (EntityId candidate in candidates)
        {
            if (candidate == target ||
                !TryGetSuppressible(context, candidate, out SuppressionProfile profile, out SuppressionState current) ||
                !context.Entities.TryGetComponent(candidate, out Combatant combatant) ||
                (combatant.Faction == shooter.Faction) == knownShooter ||
                !context.Entities.TryGetComponent(candidate, out WorldTransform pose) ||
                context.Entities.TryGetComponent(candidate, out HealthState health) && health.IsDepleted)
            {
                continue;
            }

            double amount = nearFire.At(SuppressiveFire.DistanceToShot(pose.Position, impact, direction));
            if (amount <= 0) continue;
            // Nobody in a trench stays calm when shells burst beside it. Only a building takes some of that away.
            double felt = burst && !context.Entities.HasComponent<Garrison>(candidate) ? 1 : Protection(context, candidate, pose.Position, direction);
            StoreSuppression(context, candidate, SuppressionRules.Raise(current, profile, amount * felt, context.Tick)
                with { FireDirection = direction });
        }
    }

    private double Protection(SimulationContext context, EntityId unit, Vector3 position, Vector3 direction) =>
        _rules.Protection(context.Entities, unit, position, direction);

    private WeaponSuppression? DirectSuppression(WeaponId weapon) =>
        _weapons is not null && _weapons.TryGet(weapon, out WeaponDefinition? definition) ? definition!.Suppression : null;

    // A shell that hurts several units comes here once for each of them, but its burst counts only once, without a target.
    private WeaponSuppression? BurstSuppression(EntityId target, WeaponId weapon) =>
        !target.IsValid && _artilleryWeapons is not null && _artilleryWeapons.TryGet(weapon, out ArtilleryWeaponDefinition? definition) ? definition!.Suppression : null;

    private static bool TryGetSuppressible(
        SimulationContext context,
        EntityId entity,
        out SuppressionProfile profile,
        out SuppressionState current)
    {
        current = default;
        profile = default;
        if (!context.Entities.TryGetComponent(entity, out Targetable targetable) ||
            targetable.Class != TargetClass.Infantry ||
            !context.Entities.TryGetComponent(entity, out profile))
        {
            return false;
        }

        if (!context.Entities.TryGetComponent(entity, out current)) current = SuppressionState.Clear;
        return true;
    }

    private static void StoreSuppression(SimulationContext context, EntityId entity, in SuppressionState state)
    {
        if (context.Entities.HasComponent<SuppressionState>(entity)) context.Entities.SetComponent(entity, state);
        else context.Entities.AddComponent(entity, state);
    }

    private static void RecordRetaliation(
        SimulationContext context,
        in PendingCombatDamage request)
    {
        if (!request.Source.IsValid ||
            !context.Entities.IsAlive(request.Source) ||
            !context.Entities.TryGetComponent(
                request.Target,
                out FirePolicyState policy) ||
            policy.Policy != FirePolicy.ReturnFire)
        {
            return;
        }

        context.Entities.SetComponent(
            request.Target,
            policy with
            {
                RetaliationTarget = TransportRules.Outside(context.Entities, request.Source)
            });
    }
}
