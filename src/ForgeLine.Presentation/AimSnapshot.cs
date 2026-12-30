using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum HitMarkKind : byte { Hit, Bounce, Miss, Kill }

/// <summary>How much of a weapon's damage gets through armour and cover.</summary>
public enum AimEffect : byte { Little, Reduced, Full }

/// <summary>An enemy that selected units aim at. A lost one stays where the player's side saw it last.</summary>
public readonly record struct AimMark(EntityId Entity, Vector3 Position, bool Lost);

/// <summary>What a shot of the selection did where the player's side could see it.</summary>
public readonly record struct HitMark(Vector3 Position, HitMarkKind Kind, SimulationTick Tick);

/// <summary>How far a selected weapon reaches. Below the minimum it cannot hit anything.</summary>
public readonly record struct AimRange(Vector3 Position, float MinimumMeters, float MaximumMeters);

/// <summary>What the next hits of the selection would do to the enemy under the pointer.</summary>
/// <param name="DistanceMeters">From the closest unit.</param>
/// <param name="Zone">The side that most units would hit. Nothing for targets without armour.</param>
/// <param name="Share">Damage that gets through, compared with all of it.</param>
/// <param name="Protection">What cover or a building leaves over, 1 without cover.</param>
public sealed record AimForecast(EntityId Target, float DistanceMeters, ArmorZone? Zone, double Share, double Protection)
{
    public const double FullShare = .7, ReducedShare = .3;
    public AimEffect Effect => Share >= FullShare ? AimEffect.Full : Share >= ReducedShare ? AimEffect.Reduced : AimEffect.Little;
}

/// <summary>Everything about aiming in one tick, only from what the player's side knows.</summary>
public sealed record AimSnapshot(IReadOnlyList<AimMark> Marks, IReadOnlyList<HitMark> Hits, IReadOnlyList<AimRange> Ranges, AimForecast? Forecast)
{
    /// <summary>Own units and buildings on the ground as X and Z, while artillery is selected.</summary>
    public IReadOnlyList<Vector2> OwnPlaces { get; init; } = [];
}

internal sealed class AimCapture
{
    internal const int MaximumMarks = 24, MaximumRanges = 6;
    /// <summary>A fixed time, so that the mark tells nothing about what the enemy does out of sight.</summary>
    internal const double LostSeconds = 10;
    internal const double HitSeconds = 1.2;
    /// <summary>A shot that does less than this share of its damage bounced off.</summary>
    internal const double BounceShare = .1;

    private record struct Known(EntityId Unit, Vector3 Position, ulong Seen);

    private readonly Dictionary<EntityId, Known> _targets = [];
    private readonly List<EntityId> _gone = [];
    private readonly List<HitMark> _hits = [];
    private readonly HashSet<EntityId> _selected = [];
    private SimulationSessionId _session;
    private ulong _tick;

    internal AimSnapshot? Capture(SimulationContext context, PresentationExtractionContext extraction, IReadOnlyList<EntityId> selected, EntityId hover,
        List<CombatEvent> events, List<CombatPresentationFacts> facts)
    {
        MatchRuntime scenario = extraction.Scenario;
        EntityRegistry entities = context.Entities;
        ulong tick = context.Tick.Value, before = _tick;
        SimulationSessionId session = scenario.Simulation.SessionId;
        if (session != _session || tick < _tick) { _targets.Clear(); _hits.Clear(); _session = session; before = tick - 1; }
        _tick = tick;
        _selected.Clear();
        foreach (EntityId unit in selected) _selected.Add(unit);
        if (selected.Count == 0) { _targets.Clear(); _hits.Clear(); return null; }

        var faction = new FactionId((uint)extraction.Player.Value);
        double perSecond = 1 / context.TickDuration.TotalSeconds;
        CaptureHits(entities, scenario, events, facts, before);
        _hits.RemoveAll(hit => (tick - hit.Tick.Value) > HitSeconds * perSecond);

        var ranges = new List<AimRange>();
        float distance = float.PositiveInfinity;
        double raw = 0, damage = 0, unprotected = 0;
        Span<int> zones = stackalloc int[4];
        zones.Clear();
        int asked = 0;
        bool artillery = false;
        foreach (EntityId unit in selected)
        {
            if (!entities.IsAlive(unit) || !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != extraction.Player ||
                !entities.TryGetComponent(unit, out WorldTransform pose)) continue;
            if (entities.TryGetComponent(unit, out ArtilleryCapability gun) && scenario.Services.ArtilleryWeapons.TryGet(gun.WeaponId, out ArtilleryWeaponDefinition? indirect))
            {
                artillery = true;
                if (ranges.Count < MaximumRanges) ranges.Add(new(pose.Position, indirect!.MinimumRangeMeters, indirect.MaximumRangeMeters));
            }
            if (!entities.TryGetComponent(unit, out WeaponState weapon)) continue;
            if (ranges.Count < MaximumRanges && scenario.Services.Weapons.TryGet(weapon.WeaponId, out WeaponDefinition? direct))
                ranges.Add(new(pose.Position, direct!.MinimumRangeMeters, direct.RangeMeters));
            EntityId target = entities.TryGetComponent(unit, out CombatOrderState order) && order.Kind == CombatOrderKind.Attack && order.ExplicitTarget.IsValid
                ? order.ExplicitTarget : weapon.Target;
            if (target.IsValid && (_targets.ContainsKey(target) || _targets.Count < MaximumMarks) && scenario.Intelligence.IsEntityCurrentlyIdentified(faction, target) &&
                entities.IsAlive(target) && entities.TryGetComponent(target, out WorldTransform there))
                _targets[target] = new(unit, there.Position, tick);
            if (!hover.IsValid || asked == FireStatusCapture.UnitsPerTick || scenario.Services.Shots.Find(entities, unit, hover) is not { } shot) continue;
            asked++;
            distance = MathF.Min(distance, shot.DistanceMeters);
            raw += shot.RawDamage;
            damage += shot.Damage;
            unprotected += shot.Protection > 0 ? shot.Damage / shot.Protection : 0;
            if (shot.Zone is { } side) zones[(int)side]++;
        }

        var marks = new List<AimMark>(_targets.Count);
        _gone.Clear();
        foreach (var (entity, known) in _targets)
        {
            bool lost = !scenario.Intelligence.IsEntityCurrentlyIdentified(faction, entity);
            // An enemy that is still in sight but no longer aimed at loses its mark at once.
            if (!_selected.Contains(known.Unit) || !lost && known.Seen != tick || tick - known.Seen > LostSeconds * perSecond) { _gone.Add(entity); continue; }
            marks.Add(new(entity, known.Position, lost));
        }
        foreach (EntityId entity in _gone) _targets.Remove(entity);

        AimForecast? forecast = null;
        if (asked > 0)
        {
            int most = zones.IndexOf(Math.Max(Math.Max(zones[0], zones[1]), Math.Max(zones[2], zones[3])));
            forecast = new(hover, distance, zones[most] > 0 ? (ArmorZone)most : null, raw > 0 ? damage / raw : 0, unprotected > 0 ? damage / unprotected : 1);
        }
        return new(marks, _hits.ToArray(), ranges, forecast) { OwnPlaces = artillery ? CaptureOwn(entities, faction) : [] };
    }

    private void CaptureHits(EntityRegistry entities, MatchRuntime scenario, List<CombatEvent> events, List<CombatPresentationFacts> facts, ulong before)
    {
        for (int index = 0; index < events.Count; index++)
        {
            CombatEvent fact = events[index];
            CombatPresentationFacts seen = facts[index];
            // The same tick is captured again when the player changes a request during a pause.
            if (fact.Tick.Value <= before || !seen.Visible || !seen.PositionVisible) continue;
            // Whoever is seen to fall is not lost.
            if (fact.Type == CombatEventType.EntityDestroyed) _targets.Remove(fact.Target);
            if (!_selected.Contains(fact.Source) || !scenario.Services.Weapons.TryGet(fact.Weapon, out _)) continue;
            switch (fact.Type)
            {
                case CombatEventType.DamageApplied when seen.TargetVisible:
                    bool bounced = fact.ArmorResult is { } armor && armor.AppliedDamage < BounceShare * armor.RawDamage;
                    Mark(fact, bounced ? HitMarkKind.Bounce : HitMarkKind.Hit);
                    break;
                case CombatEventType.EntityDestroyed:
                    Mark(fact, HitMarkKind.Kill);
                    break;
                // Fire at a place is not aimed at anybody and cannot miss.
                case CombatEventType.Impact when !fact.Target.IsValid && !entities.HasComponent<AreaFire>(fact.Source):
                    Mark(fact, HitMarkKind.Miss);
                    break;
            }
        }
    }

    private void Mark(in CombatEvent fact, HitMarkKind kind)
    {
        if (_hits.Count == MaximumMarks) _hits.RemoveAt(0);
        _hits.Add(new(fact.Position, kind, fact.Tick));
    }

    /// <summary>The same units that a shell can hurt, see the area damage of the fire missions.</summary>
    private static Vector2[] CaptureOwn(EntityRegistry entities, FactionId faction)
    {
        var places = new List<Vector2>();
        foreach (EntityId entity in entities.Query<HealthState, WorldTransform>())
        {
            if (!entities.TryGetComponent(entity, out Combatant own) || own.Faction != faction || entities.GetComponent<HealthState>(entity).IsDepleted ||
                entities.TryGetComponent(entity, out AirMovementState flight) && flight.IsAirborne) continue;
            Vector3 position = entities.GetComponent<WorldTransform>(entity).Position;
            places.Add(new(position.X, position.Z));
        }
        return [.. places];
    }
}
