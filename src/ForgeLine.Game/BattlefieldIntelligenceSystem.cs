using System.Diagnostics;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public readonly record struct IntelligenceSensorDebugEntry(
    EntityId Entity,
    FactionId Faction,
    Vector3 Position,
    float RangeMeters,
    bool IsRadar,
    float IdentificationRangeMeters);

public readonly record struct BattlefieldIntelligenceMetrics(
    int VisualSensorsThisTick,
    int RadarSensorsThisTick,
    int SensorScansThisTick,
    int CandidatesThisTick,
    int DetectedContactsThisTick,
    int IdentifiedContactsThisTick,
    int VisibleCellsThisTick,
    int ExploredCells,
    TimeSpan SensorUpdateDuration,
    ulong TotalSensorScans,
    ulong TotalCandidates,
    ulong TotalDetectedContacts,
    ulong TotalIdentifiedContacts);

public sealed partial class BattlefieldIntelligenceSystem : ISimulationSystem
{
    private readonly FactionIntelligenceStore _intelligence;
    private readonly TechnologyDefinitionCatalog _technologies;
    private readonly SpatialGridIndex? _spatialIndex;
    private readonly VisualOcclusionPolicy? _visualOcclusion;
    public const int MaximumVisualTracesPerTick = 2048;
    public const int MaximumVisualTracesPerSensor = 128;
    private const int FighterGroundScanTicks = 10;
    private int _visualTracesRemaining;
    private int _sensorSlots, _sensorOrdinal;
    private bool _anyConcealed;
    private readonly List<(EntityId Shooter, FactionId Side, LoudShot Shot)> _loudShots = [];
    // Who found which enemy. One trace per enemy keeps it in view, and the others are left to look for new ones.
    private readonly Dictionary<EntityId, List<EntityId>> _found = [];
    private readonly List<EntityId> _bridgeCandidates = new(32);
    private readonly SensorTargets _targets = new();
    private readonly Lookouts _lookouts = new();
    private readonly List<AirTarget> _airTargets = new();
    private readonly List<SensorScan> _scans = new();
    private readonly Dictionary<EntityId, VisualCoverage> _visualCoverage =
        new();
    private readonly HashSet<EntityId> _activeVisualSensors = new();
    private readonly HashSet<FactionId> _activeFactions = new();
    private readonly List<EntityId> _staleVisualSensors = new();
    private readonly List<IntelligenceSensorDebugEntry> _debugSensors =
        new();

    private int _visualSensorsThisTick;
    private int _radarSensorsThisTick;
    private int _sensorScansThisTick;
    private int _candidatesThisTick;
    private int _detectedContactsThisTick;
    private int _identifiedContactsThisTick;
    private TimeSpan _sensorUpdateDuration;

    private ulong _totalSensorScans;
    private ulong _totalCandidates;
    private ulong _totalDetectedContacts;
    private ulong _totalIdentifiedContacts;

    public BattlefieldIntelligenceSystem(
        FactionIntelligenceStore intelligence,
        SpatialGridIndex? spatialIndex = null,
        TechnologyDefinitionCatalog? technologies = null,
        VisualOcclusionPolicy? visualOcclusion = null)
    {
        _intelligence = intelligence ??
            throw new ArgumentNullException(nameof(intelligence));
        _spatialIndex = spatialIndex;
        _visualOcclusion = visualOcclusion;
        _technologies = technologies ?? DirectorateTechnologyDefinitions.CreateCatalog();
    }

    public SimulationPhase Phase => SimulationPhase.Sensors;

    public bool TimingEnabled { get; set; }

    public bool DebugCaptureEnabled { get; set; }

    /// <summary>Positions under nets, which sensors find later.</summary>
    public CamouflageMap? Camouflage { get; init; }

    public IReadOnlyList<IntelligenceSensorDebugEntry> DebugSensors =>
        _debugSensors;

    public FactionIntelligenceStore Intelligence =>
        _intelligence;

    public BattlefieldIntelligenceMetrics Metrics
    {
        get
        {
            int visibleCells = 0;
            int exploredCells = 0;

            foreach (FactionId faction in _activeFactions)
            {
                visibleCells +=
                    _intelligence.GetVisibleCellCount(faction);
                exploredCells +=
                    _intelligence.GetExploredCellCount(faction);
            }

            return new BattlefieldIntelligenceMetrics(
                _visualSensorsThisTick,
                _radarSensorsThisTick,
                _sensorScansThisTick,
                _candidatesThisTick,
                _detectedContactsThisTick,
                _identifiedContactsThisTick,
                visibleCells,
                exploredCells,
                _sensorUpdateDuration,
                _totalSensorScans,
                _totalCandidates,
                _totalDetectedContacts,
                _totalIdentifiedContacts);
        }
    }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        long started =
            TimingEnabled
                ? Stopwatch.GetTimestamp()
                : 0;

        ResetTick();
        _visualTracesRemaining = MaximumVisualTracesPerTick;
        _sensorOrdinal = 0;
        _bridgeCandidates.Clear();
        foreach (EntityId bridge in context.Entities.Query<BridgeCombat, WorldTransform>())
        {
            if (_bridgeCandidates.Count == 32) break;
            _bridgeCandidates.Add(bridge);
        }
        CollectAirTargets(context.Entities);
        _anyConcealed = context.Entities.GetComponentCount<Concealment>() != 0;
        _targets.Collect(context.Entities, context.Tick, Camouflage);
        _sensorSlots = (int)Math.Max(1, Math.Min(int.MaxValue,
            (long)context.Entities.GetComponentCount<VisualSensorState>() + context.Entities.GetComponentCount<RadarSensorState>()));
        _intelligence.BeginTick(context.Tick);

        if (_visualOcclusion is not null) KeepInView(context);
        ProcessVisualSensors(context);
        RemoveStaleVisualCoverage();
        ReapplyVisualCoverage();
        ProcessRadarSensors(context);
        ProcessSounds(context);
        LocateJammers(context);
        LocateLaunchers(context);
        ProcessMarks(context);

        if (TimingEnabled)
        {
            _sensorUpdateDuration =
                Stopwatch.GetElapsedTime(started);
        }
    }

    private void KeepInView(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        foreach (EntityId sensorEntity in entities.Query<VisualSensorState, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!_found.TryGetValue(sensorEntity, out List<EntityId>? targets) || targets.Count == 0) continue;
            VisualSensorState sensor = UnitExperienceRules.SensorOf(entities, sensorEntity, entities.GetComponent<VisualSensorState>(sensorEntity));
            if (!IsSensorDue(context.Tick, sensorEntity, sensor.UpdateIntervalTicks)) continue;
            Vector3 position = entities.GetComponent<WorldTransform>(sensorEntity).Position;
            Sight sight = Sight.Of(entities, sensorEntity, sensor, position, context.Tick);
            int kept = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                EntityId target = targets[i];
                if (!entities.IsAlive(target) || _intelligence.IsEntityCurrentlyIdentified(sensor.Faction, target) ||
                    !TryGetEnemySignature(entities, sensorEntity, sensor.Faction, target, visual: true, sight, context.Tick, out IntelligenceSignature signature, out WorldTransform place) ||
                    Vector3.DistanceSquared(place.Position, position) > sight.FarthestMeters * sight.FarthestMeters) continue;
                int one = 1;
                if (!VisualClear(context, sensor.Faction, sensorEntity, target, position, place.Position, ref one)) continue;
                _intelligence.Observe(sensor.Faction, target, signature, place.Position, IntelligenceState.Identified, context.Tick);
                _targets.MarkIdentified(sensor.Faction, target);
                targets[kept++] = target;
            }
            targets.RemoveRange(kept, targets.Count - kept);
        }
    }

    private void ProcessVisualSensors(
        SimulationContext context)
    {
        _scans.Clear();
        foreach (EntityId sensorEntity in
                 context.Entities.Query<
                     VisualSensorState,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            int traceBudget = NextSensorBudget(context.Tick);
            VisualSensorState sensor =
                UnitExperienceRules.SensorOf(context.Entities, sensorEntity, context.Entities.GetComponent<VisualSensorState>(
                    sensorEntity));
            WorldTransform transform =
                context.Entities.GetComponent<WorldTransform>(
                    sensorEntity);

            _visualSensorsThisTick++;
            _activeFactions.Add(sensor.Faction);
            _activeVisualSensors.Add(sensorEntity);

            if (DebugCaptureEnabled)
            {
                _debugSensors.Add(
                    new IntelligenceSensorDebugEntry(
                        sensorEntity,
                        sensor.Faction,
                        transform.Position,
                        sensor.RangeMeters,
                        IsRadar: false,
                        IdentificationRangeMeters:
                            sensor.RangeMeters));
            }

            Sight sight = Sight.Of(context.Entities, sensorEntity, sensor, transform.Position, context.Tick);
            bool due =
                IsSensorDue(
                    context.Tick,
                    sensorEntity,
                    sensor.UpdateIntervalTicks);

            if (due ||
                !_visualCoverage.ContainsKey(sensorEntity))
            {
                _visualCoverage[sensorEntity] =
                    new VisualCoverage(
                        sensor.Faction,
                        sight);
            }

            if (!due)
            {
                continue;
            }

            RecordScan();
            // The pilot of a fighter watches the sky. What was found on the ground stays in view all the same.
            bool onlySky = _visualOcclusion is not null && context.Entities.HasComponent<AirFighter>(sensorEntity) &&
                (context.Tick.Value + sensorEntity.Index) % FighterGroundScanTicks != 0;
            _scans.Add(new(sensorEntity, sensor.Faction, sight, traceBudget, sensor.UpdateIntervalTicks, 0, IsVisual: true, onlySky));
        }

        LookForAll(context);
        for (int index = 0; index < _scans.Count; index++) ScanVisualSensor(context, _scans[index], _lookouts.Of(index));
    }

    private void ProcessRadarSensors(
        SimulationContext context)
    {
        LauncherRadar.Link(context.Entities);
        _scans.Clear();
        foreach (EntityId sensorEntity in
                 context.Entities.Query<
                     RadarSensorState,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            int traceBudget = NextSensorBudget(context.Tick);
            if (!RadarOperation.IsOperational(context.Entities, sensorEntity))
            {
                continue;
            }

            RadarSensorState sensor =
                context.Entities.GetComponent<RadarSensorState>(
                    sensorEntity);
            if (LauncherRadar.RangeFactor(context.Entities, sensorEntity) is > 1 and var farther)
                sensor = new(sensor.Faction, sensor.DetectionRangeMeters * farther, sensor.IdentificationRangeMeters * farther, sensor.UpdateIntervalTicks) { AirOnly = sensor.AirOnly };

            _radarSensorsThisTick++;
            _activeFactions.Add(sensor.Faction);

            WorldTransform transform =
                context.Entities.GetComponent<WorldTransform>(
                    sensorEntity);

            if (DebugCaptureEnabled)
            {
                _debugSensors.Add(
                    new IntelligenceSensorDebugEntry(
                        sensorEntity,
                        sensor.Faction,
                        transform.Position,
                        sensor.DetectionRangeMeters,
                        IsRadar: true,
                        RadarOperation.IdentificationRange(context.Entities, sensorEntity, sensor, _technologies)));
            }

            if (!IsSensorDue(
                    context.Tick,
                    sensorEntity,
                    sensor.UpdateIntervalTicks))
            {
                continue;
            }

            RecordScan();
            _scans.Add(new(sensorEntity, sensor.Faction, new Sight(transform.Position, sensor.DetectionRangeMeters), traceBudget, sensor.UpdateIntervalTicks,
                RadarOperation.IdentificationRange(context.Entities, sensorEntity, sensor, _technologies), IsVisual: false, OnlySky: sensor.AirOnly));
        }

        LookForAll(context);
        for (int index = 0; index < _scans.Count; index++) ScanRadarSensor(context, _scans[index], _lookouts.Of(index));
    }

    private void LookForAll(SimulationContext context)
    {
        _lookouts.Look(context, _spatialIndex, _targets, _bridgeCandidates, _scans, rotates: _visualOcclusion is not null);
        _candidatesThisTick += _lookouts.Inspected;
        _totalCandidates += (ulong)_lookouts.Inspected;
    }

    private void ScanVisualSensor(
        SimulationContext context,
        in SensorScan scan,
        ReadOnlySpan<Lookouts.Sighting> sightings)
    {
        (EntityId sensorEntity, FactionId faction, Sight sight, int sensorBudget, int interval, _, _, _) = scan;
        ScanAir(context, sensorEntity, faction, interval, sight, ref sensorBudget);
        foreach ((EntityId candidate, Vector3 position) in sightings)
        {
            // A friend has often found it in this tick, and then there is nothing left to look up or to note.
            if (!_targets.IsIdentified(faction, candidate))
            {
                if (_visualOcclusion is not null && (sensorBudget <= 0 || _visualTracesRemaining <= 0) ||
                    !VisualClear(context, faction, sensorEntity, candidate, sight.From, position, ref sensorBudget)) continue;
                if (_visualOcclusion is not null)
                {
                    if (!_found.TryGetValue(sensorEntity, out List<EntityId>? targets)) _found.Add(sensorEntity, targets = []);
                    targets.Add(candidate);
                }
                _intelligence.Observe(faction, candidate, context.Entities.GetComponent<IntelligenceSignature>(candidate),
                    position, IntelligenceState.Identified, context.Tick);
                _targets.MarkIdentified(faction, candidate);
            }

            _identifiedContactsThisTick++;
            _totalIdentifiedContacts++;
        }
    }

    private void ScanRadarSensor(
        SimulationContext context,
        in SensorScan scan,
        ReadOnlySpan<Lookouts.Sighting> sightings)
    {
        (EntityId sensorEntity, FactionId faction, Sight sight, int sensorBudget, int interval, float identificationRange, _, _) = scan;
        Vector3 sensorPosition = sight.From;
        float identificationRangeSquared = identificationRange * identificationRange;
        ScanAir(context, sensorEntity, faction, interval, sight.NearMeters, identificationRange, sensorPosition, ref sensorBudget);
        foreach ((EntityId candidate, Vector3 position) in sightings)
        {
            bool known = _targets.IsIdentified(faction, candidate);
            bool identified = identificationRange > 0.0f && (position - sensorPosition).LengthSquared() <= identificationRangeSquared &&
                (known || VisualClear(context, faction, sensorEntity, candidate, sensorPosition, position, ref sensorBudget));
            if (!known)
            {
                _intelligence.Observe(faction, candidate, context.Entities.GetComponent<IntelligenceSignature>(candidate),
                    position, identified ? IntelligenceState.Identified : IntelligenceState.Detected, context.Tick);
                if (identified) _targets.MarkIdentified(faction, candidate);
            }

            if (identified)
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
    }

    // Rotate bounded admission across stable sensor slots without an unbounded history.
    private int NextSensorBudget(SimulationTick tick)
    {
        int ordinal = _sensorOrdinal++;
        int admitted = Math.Min(MaximumVisualTracesPerTick, _sensorSlots);
        long relative = (ordinal - (long)(tick.Value % (ulong)_sensorSlots) + _sensorSlots) % _sensorSlots;
        return relative < admitted ? Math.Min(MaximumVisualTracesPerSensor, MaximumVisualTracesPerTick / admitted) : 0;
    }

    private bool VisualClear(SimulationContext context, FactionId faction, EntityId sensor, EntityId candidate, Vector3 source, Vector3 target, ref int sensorBudget)
    {
        if (_visualOcclusion is null) return true;
        // A friend has already found it in this tick. The traces are for those that nobody sees yet.
        if (_intelligence.IsEntityCurrentlyIdentified(faction, candidate)) return true;
        if (sensorBudget <= 0 || _visualTracesRemaining <= 0) return false;
        sensorBudget--; _visualTracesRemaining--;
        float sensorLowered = InfantryEyes.Lowered(context.Entities, sensor), candidateLowered = InfantryEyes.Lowered(context.Entities, candidate);
        bool inAir = IsAirborne(context.Entities, sensor) || IsAirborne(context.Entities, candidate);
        return (inAir ? _visualOcclusion.EvaluateInAir(source, target, sensorLowered, candidateLowered)
            : _visualOcclusion.Evaluate(source, target, sensorLowered, candidateLowered)) == VisualTraceResult.Clear;
    }

    private bool TryGetEnemySignature(
        EntityRegistry entities,
        EntityId sensorEntity,
        FactionId sensorFaction,
        EntityId candidate,
        bool visual,
        in Sight sight, SimulationTick tick,
        out IntelligenceSignature signature,
        out WorldTransform transform)
    {
        signature = default;
        transform = default;

        if (candidate == sensorEntity ||
            !entities.IsAlive(candidate) ||
            !entities.TryGetComponent(
                candidate,
                out signature) ||
            signature.Faction == sensorFaction ||
            // What flies is handled on its own.
            _airTargets.Count != 0 && IsAirborne(entities, candidate) ||
            !entities.TryGetComponent(
                candidate,
                out transform) ||
            Minefield.IsHiddenFrom(entities, candidate, new PlayerId(sensorFaction.Value)) ||
            IsTooFar(entities, candidate, sight, transform.Position, tick))
        {
            return false;
        }

        return visual
            ? signature.VisualDetectable
            : signature.RadarDetectable;
    }

    /// <summary>Outside the sector of an observer, or hidden at this distance. Two ways to hide do not add up.</summary>
    private bool IsTooFar(EntityRegistry entities, EntityId candidate, in Sight sight, Vector3 place, SimulationTick tick)
    {
        float range = sight.RangeTo(place), distance = Vector3.DistanceSquared(sight.From, place);
        if (sight.HasSector && distance > range * range) return true;
        if (_anyConcealed)
        {
            float hidden = range * Concealment.FactorOf(entities, candidate, tick);
            if (distance > hidden * hidden && hidden < range) return true;
        }

        return Camouflage is not null && distance > range * range * CamouflageNets.RangeFactor * CamouflageNets.RangeFactor &&
            Camouflage.Hides(entities, candidate, place);
    }

    private void ReapplyVisualCoverage()
    {
        foreach (VisualCoverage coverage in
                 _visualCoverage.Values)
        {
            _intelligence.MarkVisibleCircle(
                coverage.Faction,
                coverage.Sight.From,
                coverage.Sight.NearMeters);
            if (coverage.Sight.HasSector)
                _intelligence.MarkVisibleSector(coverage.Faction, coverage.Sight.From, coverage.Sight.FarthestMeters, coverage.Sight.Ahead, coverage.Sight.ArcCosine);
        }
    }

    private void RemoveStaleVisualCoverage()
    {
        _staleVisualSensors.Clear();

        foreach (EntityId sensor in
                 _visualCoverage.Keys)
        {
            if (!_activeVisualSensors.Contains(sensor))
            {
                _staleVisualSensors.Add(sensor);
            }
        }

        for (int index = 0;
             index < _staleVisualSensors.Count;
             index++)
        {
            _visualCoverage.Remove(
                _staleVisualSensors[index]);
            _found.Remove(_staleVisualSensors[index]);
        }
    }

    private void RecordScan()
    {
        _sensorScansThisTick++;
        _totalSensorScans++;
    }

    private static bool IsSensorDue(
        SimulationTick tick,
        EntityId sensor,
        int intervalTicks)
    {
        ulong interval =
            (ulong)intervalTicks;
        ulong offset =
            sensor.Index % interval;

        return (tick.Value + offset) %
               interval == 0;
    }

    private void ResetTick()
    {
        _visualSensorsThisTick = 0;
        _radarSensorsThisTick = 0;
        _sensorScansThisTick = 0;
        _candidatesThisTick = 0;
        _detectedContactsThisTick = 0;
        _identifiedContactsThisTick = 0;
        _sensorUpdateDuration = TimeSpan.Zero;
        _activeVisualSensors.Clear();
        _activeFactions.Clear();
        _debugSensors.Clear();
    }

    private readonly record struct VisualCoverage(
        FactionId Faction,
        Sight Sight);
}
