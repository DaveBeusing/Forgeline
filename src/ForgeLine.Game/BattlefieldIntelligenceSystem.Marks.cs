using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

// Observers that point at a target for the guns behind them.
public sealed partial class BattlefieldIntelligenceSystem
{
    private const int MarkSearchTicks = 10;
    private const int MaximumMarkTraces = 8;

    private readonly List<(FactionId Faction, Vector3 Place)> _missions = [];
    private readonly HashSet<(FactionId Faction, EntityId Target)> _marked = [];
    private readonly List<(bool Shelled, int Priority, float Distance, EntityId Entity)> _markChoices = [];

    /// <summary>
    /// Every observer checks its own mark in every tick, so that it ends as soon as the observer loses sight. What own
    /// guns fire at comes first, then what is worth most.
    /// </summary>
    private void ProcessMarks(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<TargetMarker>() == 0) return;
        _missions.Clear();
        foreach (EntityId gun in entities.Query<FireMissionState, Combatant>(QueryIterationOrder.StableByEntityIndex))
        {
            FireMissionState mission = entities.GetComponent<FireMissionState>(gun);
            if (mission.Status is not (FireMissionStatus.Complete or FireMissionStatus.Cancelled))
                _missions.Add((entities.GetComponent<Combatant>(gun).Faction, mission.TargetPosition));
        }

        // Two observers point at two targets.
        _marked.Clear();
        foreach (EntityId observer in entities.Query<TargetMarker, VisualSensorState>(QueryIterationOrder.StableByEntityIndex))
            _marked.Add((entities.GetComponent<VisualSensorState>(observer).Faction, entities.GetComponent<TargetMarker>(observer).Target));

        foreach (EntityId observer in entities.Query<TargetMarker, VisualSensorState>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.HasComponent<WorldTransform>(observer)) continue;
            TargetMarker before = entities.GetComponent<TargetMarker>(observer), next = before;
            VisualSensorState sensor = UnitExperienceRules.SensorOf(entities, observer, entities.GetComponent<VisualSensorState>(observer));
            Sight sight = Sight.Of(entities, observer, sensor, entities.GetComponent<WorldTransform>(observer).Position, context.Tick);
            if (next.Target.IsValid && !Sees(context, observer, sensor.Faction, sight, next.Target)) next = default;
            if (IsSensorDue(context.Tick, observer, MarkSearchTicks) &&
                (!next.Target.IsValid || _missions.Count > 0 && !IsShelled(sensor.Faction, entities.GetComponent<WorldTransform>(next.Target).Position)))
                next = Choose(context, observer, sensor.Faction, sight, next);
            if (next != before)
            {
                entities.SetComponent(observer, next);
                _marked.Add((sensor.Faction, next.Target));
            }

            if (next.Target.IsValid) _intelligence.Mark(sensor.Faction, next.Target, entities.GetComponent<WorldTransform>(next.Target).Position);
        }
    }

    private TargetMarker Choose(SimulationContext context, EntityId observer, FactionId faction, in Sight sight, TargetMarker current)
    {
        EntityRegistry entities = context.Entities;
        _markChoices.Clear();
        foreach (EntityId target in entities.Query<IntelligenceSignature, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.HasComponent<Targetable>(target)) continue;
            Vector3 place = entities.GetComponent<WorldTransform>(target).Position;
            float distance = Vector3.DistanceSquared(sight.From, place);
            if (distance > sight.FarthestMeters * sight.FarthestMeters || !_intelligence.IsEntityCurrentlyIdentified(faction, target) ||
                _marked.Contains((faction, target))) continue;
            bool shelled = IsShelled(faction, place);
            // A mark stays, unless own guns fire at something else that the observer sees.
            if (current.Target.IsValid && !shelled) continue;
            _markChoices.Add((shelled, entities.TryGetComponent(target, out TargetPriority priority) ? priority.Value : 0, distance, target));
        }

        int traces = 0;
        foreach ((_, _, _, EntityId target) in _markChoices.OrderByDescending(static choice => choice.Shelled).ThenByDescending(static choice => choice.Priority)
            .ThenBy(static choice => choice.Distance).ThenBy(static choice => choice.Entity))
        {
            if (traces++ == MaximumMarkTraces) break;
            if (Sees(context, observer, faction, sight, target)) return new(target);
        }

        return current;
    }

    private bool IsShelled(FactionId faction, Vector3 place) => _missions.Exists(mission => mission.Faction == faction &&
        VehicleDockPose.HorizontalDistanceSquared(mission.Place, place) <= TargetMarker.RadiusMeters * TargetMarker.RadiusMeters);

    // With the own eyes, not with those of a friend.
    private bool Sees(SimulationContext context, EntityId observer, FactionId faction, in Sight sight, EntityId target)
    {
        EntityRegistry entities = context.Entities;
        if (!TryGetEnemySignature(entities, observer, faction, target, visual: true, sight, context.Tick, out _, out WorldTransform transform)) return false;
        Vector3 place = transform.Position;
        return Vector3.DistanceSquared(place, sight.From) <= sight.FarthestMeters * sight.FarthestMeters && (_visualOcclusion is null ||
            (IsAirborne(entities, observer) || IsAirborne(entities, target)
                ? _visualOcclusion.EvaluateInAir(sight.From, place, InfantryEyes.Lowered(entities, observer), InfantryEyes.Lowered(entities, target))
                : _visualOcclusion.Evaluate(sight.From, place, InfantryEyes.Lowered(entities, observer), InfantryEyes.Lowered(entities, target))) == VisualTraceResult.Clear);
    }
}
