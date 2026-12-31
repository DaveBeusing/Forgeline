using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

// Detection of units in the air. It feeds the same knowledge as everything else, but ranges and lines differ.
public sealed partial class BattlefieldIntelligenceSystem
{
    /// <summary>From this height above the ground on, radar sees a unit from twice as far.</summary>
    public const float HighTargetMeters = 80.0f;
    public const float HighTargetRadarFactor = 2.0f;
    private const float RadarAntennaMeters = 12.0f;

    private void CollectAirTargets(EntityRegistry entities)
    {
        _airTargets.Clear();
        if (entities.GetComponentCount<AirMovementState>() == 0) return;
        foreach (EntityId entity in entities.Query<AirMovementState, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.GetComponent<AirMovementState>(entity).IsAirborne ||
                !entities.TryGetComponent(entity, out IntelligenceSignature signature)) continue;
            Vector3 position = entities.GetComponent<WorldTransform>(entity).Position;
            bool known = entities.TryGetComponent(entity, out AirMovement movement);
            float noise = known ? movement.NoiseRangeMeters : 0.0f;
            float sighting = known && movement.SightingRangeMeters > 0.0f ? movement.SightingRangeMeters : float.PositiveInfinity;
            bool high = _visualOcclusion is null || _visualOcclusion.HeightAboveGround(position) >= HighTargetMeters;
            _airTargets.Add(new AirTarget(entity, signature, position, noise, sighting, high));
        }
    }

    private static bool IsAirborne(EntityRegistry entities, EntityId entity) =>
        entities.TryGetComponent(entity, out AirMovementState state) && state.IsAirborne;

    private void ScanAir(SimulationContext context, EntityId sensorEntity, in VisualSensorState sensor, in Sight sight, ref int budget)
    {
        Vector3 position = sight.From;
        int first = FirstAirTarget(context.Tick, sensorEntity, sensor.UpdateIntervalTicks);
        for (int index = 0; index < _airTargets.Count; index++)
        {
            AirTarget target = _airTargets[(first + index) % _airTargets.Count];
            if (target.Signature.Faction == sensor.Faction || !target.Signature.VisualDetectable ||
                MathF.Min(sight.RangeTo(target.Position), target.SightingRangeMeters) is var range && VehicleDockPose.HorizontalDistanceSquared(position, target.Position) > range * range) continue;
            CountCandidate();
            if (!VisualClear(context, sensor.Faction, sensorEntity, target.Entity, position, target.Position, ref budget)) continue;
            Observe(context, sensor.Faction, target, IntelligenceState.Identified);
        }
    }

    private void ScanAir(SimulationContext context, EntityId sensorEntity, in RadarSensorState sensor, float identificationRange,
        Vector3 position, ref int budget)
    {
        int first = FirstAirTarget(context.Tick, sensorEntity, sensor.UpdateIntervalTicks);
        for (int index = 0; index < _airTargets.Count; index++)
        {
            AirTarget target = _airTargets[(first + index) % _airTargets.Count];
            if (target.Signature.Faction == sensor.Faction || !target.Signature.RadarDetectable) continue;
            float range = sensor.DetectionRangeMeters * (target.IsHigh ? HighTargetRadarFactor : 1.0f);
            float distance = VehicleDockPose.HorizontalDistanceSquared(position, target.Position);
            if (distance > range * range) continue;
            CountCandidate();
            if (!RadarClear(position + Vector3.UnitY * RadarAntennaMeters, target.Position, ref budget)) continue;
            Observe(context, sensor.Faction, target, distance <= identificationRange * identificationRange
                ? IntelligenceState.Identified
                : IntelligenceState.Detected);
        }
    }

    // Everyone on the ground who can see can also hear. Hills and woods do not stop the sound.
    private void ProcessSounds(SimulationContext context)
    {
        CollectLoudShots(context);
        if (_loudShots.Count == 0 && !_airTargets.Exists(static target => target.NoiseRangeMeters > 0.0f)) return;
        foreach (EntityId listener in context.Entities.Query<VisualSensorState, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            VisualSensorState sensor = context.Entities.GetComponent<VisualSensorState>(listener);
            if (!IsSensorDue(context.Tick, listener, sensor.UpdateIntervalTicks) || IsAirborne(context.Entities, listener)) continue;
            Vector3 position = context.Entities.GetComponent<WorldTransform>(listener).Position;
            foreach (AirTarget target in _airTargets)
            {
                if (target.Signature.Faction == sensor.Faction || VehicleDockPose.HorizontalDistanceSquared(position, target.Position) >
                    target.NoiseRangeMeters * target.NoiseRangeMeters) continue;
                _intelligence.Hear(sensor.Faction, target.Entity, target.Position, context.Tick);
            }

            foreach ((EntityId shooter, FactionId side, LoudShot shot) in _loudShots)
                if (side != sensor.Faction && VehicleDockPose.HorizontalDistanceSquared(position, shot.From) <= shot.HeardMeters * shot.HeardMeters)
                    _intelligence.Hear(sensor.Faction, shooter, shot.From, context.Tick, isAir: false);
        }
    }

    private void CollectLoudShots(SimulationContext context)
    {
        _loudShots.Clear();
        if (context.Entities.GetComponentCount<LoudShot>() == 0) return;
        foreach (EntityId shooter in context.Entities.Query<LoudShot, Combatant>(QueryIterationOrder.StableByEntityIndex))
        {
            LoudShot shot = context.Entities.GetComponent<LoudShot>(shooter);
            if (shot.IsNoticed(context.Tick)) _loudShots.Add((shooter, context.Entities.GetComponent<Combatant>(shooter).Faction, shot));
        }
    }

    // A strong sender tells everybody where it is, but only roughly. Hills and woods do not hide it.
    private void LocateJammers(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<Jammer>() == 0) return;
        foreach (EntityId unit in entities.Query<Jammer, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            Jammer jammer = entities.GetComponent<Jammer>(unit);
            if (!jammer.IsActive || !entities.TryGetComponent(unit, out IntelligenceSignature signature)) continue;
            Vector3 place = entities.GetComponent<WorldTransform>(unit).Position;
            float range = jammer.Setup.LocatedFromMeters * jammer.Setup.LocatedFromMeters;
            foreach (EntityId listener in entities.Query<VisualSensorState, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            {
                VisualSensorState sensor = entities.GetComponent<VisualSensorState>(listener);
                if (sensor.Faction == signature.Faction || !IsSensorDue(context.Tick, listener, sensor.UpdateIntervalTicks) ||
                    VehicleDockPose.HorizontalDistanceSquared(entities.GetComponent<WorldTransform>(listener).Position, place) > range) continue;
                _intelligence.Hear(sensor.Faction, unit, place, context.Tick, isAir: false, Jammer.LocatedCellMeters);
            }
        }
    }

    // Aircraft have receivers for radar signals. Nobody on the ground notices them.
    private void LocateLaunchers(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<LauncherRadar>() == 0 || _airTargets.Count == 0) return;
        foreach (EntityId unit in entities.Query<LauncherRadar, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!LauncherRadar.Works(entities, unit) || !entities.TryGetComponent(unit, out IntelligenceSignature signature)) continue;
            Vector3 place = entities.GetComponent<WorldTransform>(unit).Position;
            float range = entities.GetComponent<LauncherRadar>(unit).Setup.LocatedFromMeters;
            foreach (AirTarget aircraft in _airTargets)
            {
                if (aircraft.Signature.Faction == signature.Faction || !entities.TryGetComponent(aircraft.Entity, out VisualSensorState sensor) ||
                    !IsSensorDue(context.Tick, aircraft.Entity, sensor.UpdateIntervalTicks) ||
                    VehicleDockPose.HorizontalDistanceSquared(aircraft.Position, place) > range * range) continue;
                _intelligence.Hear(sensor.Faction, unit, place, context.Tick, isAir: false, LauncherRadar.LocatedCellMeters);
            }
        }
    }

    // The same rotation as on the ground, so that a small budget reaches every target in turn.
    private int FirstAirTarget(SimulationTick tick, EntityId sensor, int intervalTicks) => _airTargets.Count == 0
        ? 0
        : (int)((tick.Value / (ulong)intervalTicks + sensor.Index) % (ulong)_airTargets.Count);

    private bool RadarClear(Vector3 source, Vector3 target, ref int sensorBudget)
    {
        if (_visualOcclusion is null) return true;
        if (sensorBudget <= 0 || _visualTracesRemaining <= 0) return false;
        sensorBudget--;
        _visualTracesRemaining--;
        return _visualOcclusion.IsTerrainClear(source, target);
    }

    private void CountCandidate()
    {
        _candidatesThisTick++;
        _totalCandidates++;
    }

    private void Observe(SimulationContext context, FactionId faction, in AirTarget target, IntelligenceState state)
    {
        _intelligence.Observe(faction, target.Entity, target.Signature, target.Position, state, context.Tick, isAir: true);
        if (state == IntelligenceState.Identified)
        {
            _identifiedContactsThisTick++;
            _totalIdentifiedContacts++;
        }
        else
        {
            _detectedContactsThisTick++;
            _totalDetectedContacts++;
        }
    }

    private readonly record struct AirTarget(EntityId Entity, IntelligenceSignature Signature, Vector3 Position,
        float NoiseRangeMeters, float SightingRangeMeters, bool IsHigh);
}
