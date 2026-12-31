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
    private readonly List<EntityId> _enemies = new(64);
    private readonly List<AirTarget> _airTargets = new();
    private readonly SpatialQueryBuffer _queryBuffer = new(512);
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
                targets[kept++] = target;
            }
            targets.RemoveRange(kept, targets.Count - kept);
        }
    }

    private void ProcessVisualSensors(
        SimulationContext context)
    {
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
            ScanVisualSensor(
                context,
                sensorEntity,
                sensor,
                sight, traceBudget);
        }
    }

    private void ProcessRadarSensors(
        SimulationContext context)
    {
        LauncherRadar.Link(context.Entities);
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
            ScanRadarSensor(
                context,
                sensorEntity,
                sensor,
                transform.Position, traceBudget);
        }
    }

    private void ScanVisualSensor(
        SimulationContext context,
        EntityId sensorEntity,
        VisualSensorState sensor,
        Sight sight, int sensorBudget)
    {
        Vector3 sensorPosition = sight.From;
        ScanAir(context, sensorEntity, sensor, sight, ref sensorBudget);
        // The pilot of a fighter watches the sky. What was found on the ground stays in view all the same.
        if (_visualOcclusion is not null && context.Entities.HasComponent<AirFighter>(sensorEntity) && (context.Tick.Value + sensorEntity.Index) % FighterGroundScanTicks != 0) return;
        ForEachCandidate(
            context,
            sensorEntity,
            sensor.Faction,
            visual: true,
            sensorBudget,
            sight,
            candidate =>
            {
                if (!TryGetEnemySignature(
                        context.Entities,
                        sensorEntity,
                        sensor.Faction,
                        candidate,
                        visual: true, sight, context.Tick,
                        out IntelligenceSignature signature,
                        out WorldTransform targetTransform))
                {
                    return;
                }

                bool isNew = _visualOcclusion is not null && !_intelligence.IsEntityCurrentlyIdentified(sensor.Faction, candidate);
                if (!VisualClear(context, sensor.Faction, sensorEntity, candidate, sensorPosition, targetTransform.Position, ref sensorBudget)) return;
                if (isNew)
                {
                    if (!_found.TryGetValue(sensorEntity, out List<EntityId>? targets)) _found.Add(sensorEntity, targets = []);
                    targets.Add(candidate);
                }
                _intelligence.Observe(
                    sensor.Faction,
                    candidate,
                    signature,
                    targetTransform.Position,
                    IntelligenceState.Identified,
                    context.Tick);

                _identifiedContactsThisTick++;
                _totalIdentifiedContacts++;
            }, rotation: _visualOcclusion is null ? 0 :
                context.Tick.Value / (ulong)sensor.UpdateIntervalTicks + sensorEntity.Index);
    }

    private void ScanRadarSensor(
        SimulationContext context,
        EntityId sensorEntity,
        RadarSensorState sensor,
        Vector3 sensorPosition, int sensorBudget)
    {
        float identificationRange = RadarOperation.IdentificationRange(context.Entities, sensorEntity, sensor, _technologies);
        float identificationRangeSquared = identificationRange * identificationRange;
        ScanAir(context, sensorEntity, sensor, identificationRange, sensorPosition, ref sensorBudget);
        if (sensor.AirOnly) return;
        var sight = new Sight(sensorPosition, sensor.DetectionRangeMeters);

        ForEachCandidate(
            context,
            sensorEntity,
            sensor.Faction,
            visual: false,
            sensorBudget,
            sight,
            candidate =>
            {
                if (!TryGetEnemySignature(
                        context.Entities,
                        sensorEntity,
                        sensor.Faction,
                        candidate,
                        visual: false, sight, context.Tick,
                        out IntelligenceSignature signature,
                        out WorldTransform targetTransform))
                {
                    return;
                }

                Vector3 delta =
                    targetTransform.Position -
                    sensorPosition;
                IntelligenceState state =
                    identificationRange > 0.0f &&
                    delta.LengthSquared() <=
                    identificationRangeSquared &&
                    VisualClear(context, sensor.Faction, sensorEntity, candidate, sensorPosition, targetTransform.Position, ref sensorBudget)
                        ? IntelligenceState.Identified
                        : IntelligenceState.Detected;

                _intelligence.Observe(
                    sensor.Faction,
                    candidate,
                    signature,
                    targetTransform.Position,
                    state,
                    context.Tick);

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
            }, rotation: _visualOcclusion is null ? 0 :
                context.Tick.Value / (ulong)sensor.UpdateIntervalTicks + sensorEntity.Index);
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

    private void ForEachCandidate(
        SimulationContext context,
        EntityId sensorEntity,
        FactionId faction,
        bool visual,
        int sensorBudget,
        Sight sight,
        Action<EntityId> visitor, ulong rotation = 0)
    {
        Vector3 center = sight.From;
        float rangeMeters = sight.FarthestMeters;
        if (_spatialIndex is not null)
        {
            _spatialIndex.QueryRadius(
                center,
                rangeMeters,
                _queryBuffer);
            if (TryVisitAll(context, sensorEntity, faction, visual, sensorBudget, sight, visitor)) return;

            _queryBuffer.SortStable();
            ReadOnlySpan<EntityId> candidates =
                _queryBuffer.Results;

            int total = candidates.Length + _bridgeCandidates.Count;
            int first = total == 0 ? 0 : (int)(rotation % (ulong)total);
            int slot = first - 1;
            for (int index = 0; index < total; index++)
            {
                if (++slot == total) slot = 0;
                EntityId candidate = slot < candidates.Length ? candidates[slot] : _bridgeCandidates[slot - candidates.Length];
                if (slot >= candidates.Length)
                {
                    Vector3 delta = context.Entities.GetComponent<WorldTransform>(candidate).Position - center;
                    if (delta.LengthSquared() > rangeMeters * rangeMeters) continue;
                }
                _candidatesThisTick++;
                _totalCandidates++;
                visitor(candidate);
            }

            return;
        }

        // Match indexed admission order without retaining entity identities across
        // scans. The temporary set is bounded by the current in-range population.
        var fallback = new List<EntityId>();
        foreach (EntityId candidate in context.Entities.Query<IntelligenceSignature, WorldTransform>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            Vector3 delta = context.Entities.GetComponent<WorldTransform>(candidate).Position - center;
            if (delta.LengthSquared() <= rangeMeters * rangeMeters) fallback.Add(candidate);
        }
        int offset = fallback.Count == 0 ? 0 : (int)(rotation % (ulong)fallback.Count);
        for (int index = 0; index < fallback.Count; index++)
        {
            _candidatesThisTick++;
            _totalCandidates++;
            visitor(fallback[(int)(((long)offset + index) % fallback.Count)]);
        }
    }

    /// <summary>
    /// Most sensors see few enemies among many friends. While every enemy in range can be traced, their order makes
    /// no difference, so neither the order nor the friends cost anything. Returns false without a visit otherwise.
    /// </summary>
    private bool TryVisitAll(
        SimulationContext context,
        EntityId sensorEntity,
        FactionId faction,
        bool visual,
        int sensorBudget,
        in Sight sight,
        Action<EntityId> visitor)
    {
        Vector3 center = sight.From;
        float rangeMeters = sight.FarthestMeters;
        int traces = _visualOcclusion is null ? int.MaxValue : Math.Min(sensorBudget, _visualTracesRemaining);
        int total = _queryBuffer.Count;
        _enemies.Clear();
        foreach (EntityId candidate in _queryBuffer.Results)
        {
            if (TryGetEnemySignature(context.Entities, sensorEntity, faction, candidate, visual, sight, context.Tick, out _, out _))
                _enemies.Add(candidate);
        }

        foreach (EntityId bridge in _bridgeCandidates)
        {
            Vector3 delta = context.Entities.GetComponent<WorldTransform>(bridge).Position - center;
            if (delta.LengthSquared() > rangeMeters * rangeMeters) continue;
            total++;
            if (TryGetEnemySignature(context.Entities, sensorEntity, faction, bridge, visual, sight, context.Tick, out _, out _))
                _enemies.Add(bridge);
        }

        if (_enemies.Count > traces) return false;
        _candidatesThisTick += total;
        _totalCandidates += (ulong)total;
        foreach (EntityId enemy in _enemies) visitor(enemy);
        return true;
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
