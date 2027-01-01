using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Everything that is taken over from the simulation inside a tick. After that the picture of the tick can be
/// prepared on another thread. A frame that was never prepared can take over a newer tick; what happened in the
/// ticks between stays in it.
/// </summary>
internal sealed class PresentationFrame
{
    private readonly EntityRegistry _copy = new();

    /// <summary>One completed tick, the end of its entries in <see cref="Events"/> and what the viewing side saw then.</summary>
    internal readonly record struct Step(SimulationTick Tick, int EventEnd, FactionIntelligenceSnapshot? Intelligence);

    internal List<Step> Steps { get; } = [];
    internal List<CombatEvent> Events { get; } = [];
    // Aligned with Events. These facts belong to the event's completed tick, not the newest merged registry.
    internal List<CombatPresentationFacts> CombatFacts { get; } = [];
    internal ConveyorCargoChanges Cargo { get; } = new();

    internal SimulationContext Context { get; private set; } = null!;
    internal PresentationInteractionRequestSnapshot Interaction;
    internal long CaptureTicks;
    internal FactionIntelligenceSnapshot? Intelligence;
    internal CoverMap? Cover;
    /// <summary>Houses of the map that are only rubble. The same array until another one collapses.</summary>
    internal int[] CollapsedHouses = [];
    /// <summary>Houses and rocks that stop sight and shots. The same list until one of them changes.</summary>
    internal IReadOnlyList<SolidBox> MapObstacles = [];
    internal SettlementBuildingKnowledgeSnapshot? SettlementDamage;
    internal SceneryBreakSnapshot? SceneryBreaks;
    internal PlayerExperienceSnapshot? Experience;
    internal CargoFleetCapacityObservation? CargoFleet;
    internal PlayerActionSnapshot? Actions;
    internal StrategicOverlaySnapshot? StrategicOverlay;
    internal IReadOnlyList<DepositView> Deposits = [];
    internal DepositWarning? DepositWarning;
    internal SituationSnapshot? Situation;
    internal BuildingPlacementPreviewReadModel? PlacementPreview;
    internal BuildingConstructionDebugSnapshot? Construction;
    internal PresentationDebugSnapshot? Debug;
    internal OperationsDiagnosisSnapshot? Diagnosis;
    internal OperationsCauseSnapshot? Causes;
    internal OperationsSnapshot? Operations;
    internal SimulationDiagnosticsSnapshot? SimulationDiagnostics;
    internal PlayerHoverSummary? Hover;
    internal PlayerGuidanceSummary? Guidance;
    internal MatchDebriefSummary? Debrief;
    internal NavigationDiagnosticSnapshot? Navigation;
    internal ConstructionTemplatePreview? ConstructionTemplate;
    internal ConveyorPlan? ConveyorPlan;
    internal ulong ConveyorRequest;
    internal double AvailableSteel;
    internal SelectedUnitOrderSnapshot? SelectedOrders;
    internal FireStatusSnapshot? FireStatus;
    internal TransportSnapshot Transports = TransportSnapshot.Empty;
    internal LiftPreview? Lift;
    internal FlightPreview? Flight;
    internal SupplyCrateSnapshot Crates = SupplyCrateSnapshot.Empty;
    internal MissileRackSnapshot Racks = MissileRackSnapshot.Empty;
    internal SeekerSnapshot Seekers = SeekerSnapshot.Empty;
    internal CareSnapshot Care = CareSnapshot.Empty;
    internal TargetMarkSnapshot Marks = TargetMarkSnapshot.Empty;
    internal StrikeSnapshot Strikes = StrikeSnapshot.Empty;
    internal JammingSnapshot Jamming = JammingSnapshot.Empty;
    internal HelipadView[] Helipads = [];
    internal AirfieldView[] Airfields = [];
    internal RankSnapshot Ranks = RankSnapshot.Empty;
    internal CrewDetail? Crew;
    internal AimSnapshot? Aim;

    /// <summary>
    /// Starts to collect the completed tick. <paramref name="merge"/> keeps the ticks that nobody prepared. A copy is
    /// complete after every part of <see cref="CopyEntities"/>.
    /// </summary>
    internal void Begin(SimulationContext live, bool copy, bool merge)
    {
        if (!merge) Discard();

        if (copy)
        {
            live.Entities.PrepareCopyTo(_copy);
            Context = SimulationContext.ForObservation(_copy, live.Tick, live.TickDuration);
        }
        else Context = live;
    }

    internal void CopyEntities(SimulationContext live, int part, int parts) => live.Entities.CopyComponentsTo(_copy, part, parts);

    internal void Discard()
    {
        Steps.Clear();
        Events.Clear();
        CombatFacts.Clear();
        Cargo.Clear();
        SettlementDamage = null; SceneryBreaks = null;
    }

    internal void AddStep(SimulationTick tick, IReadOnlyList<CombatEvent>? events, FactionIntelligenceSnapshot? intelligence)
    {
        // The same tick is taken again when the player changed a request during a pause.
        if (Steps.Count > 0 && Steps[^1].Tick == tick) return;
        if (Steps.Count > 0 && tick < Steps[^1].Tick)
        {
            Steps.Clear();
            Events.Clear();
            CombatFacts.Clear();
        }

        for (int index = 0; index < events?.Count; index++)
            if (events[index].Tick == tick) Events.Add(events[index]);
        Steps.Add(new(tick, Events.Count, intelligence));
    }
}

/// <summary>Value-only, viewer-authorized inputs retained while preparation skips completed ticks.</summary>
internal readonly record struct CombatPresentationFacts(bool Visible, bool PositionVisible, bool SourceVisible,
    bool TargetVisible, bool SourceAudioKnown, bool TargetAudioKnown, WorldTransform SourceTransform,
    WorldTransform? TargetTransform, System.Numerics.Vector3 MuzzlePosition, System.Numerics.Quaternion MuzzleRotation,
    TargetClass? TargetClass, ImpactSurface ImpactSurface)
{
    /// <summary>A squad inside the source fired, not its own weapon.</summary>
    internal bool IsPassengerShot { get; init; }
}

/// <summary>What the viewing side sees in one tick. Built from a captured snapshot, never from the live state.</summary>
internal sealed class PresentationSight
{
    private readonly HashSet<VisibilityCellCoordinate> _visible = [];
    private readonly HashSet<IntelligenceContactKey> _identified = [];
    private FactionIntelligenceSnapshot? _snapshot;
    private int _minimumX, _minimumZ, _width, _height;

    /// <param name="snapshot">The knowledge of the viewing side.</param>
    /// <param name="grid">True when the cells fill a rectangle row by row.</param>
    internal void Update(FactionIntelligenceSnapshot snapshot, bool grid)
    {
        if (ReferenceEquals(snapshot, _snapshot)) return;
        _snapshot = snapshot;
        _visible.Clear();
        _identified.Clear();
        _width = _height = 0;
        IReadOnlyList<VisibilityCellSnapshot> cells = snapshot.Cells;
        if (grid && cells.Count > 0)
        {
            (_minimumX, _minimumZ) = (cells[0].Cell.X, cells[0].Cell.Z);
            _width = cells[^1].Cell.X - _minimumX + 1;
            _height = cells[^1].Cell.Z - _minimumZ + 1;
        }
        else
            for (int index = 0; index < cells.Count; index++)
                if (cells[index].State == IntelligenceState.Visible) _visible.Add(cells[index].Cell);
        IReadOnlyList<IntelligenceContact> contacts = snapshot.Contacts;
        for (int index = 0; index < contacts.Count; index++)
            if (contacts[index].IsCurrent && contacts[index].IsIdentified) _identified.Add(contacts[index].ContactKey);
    }

    internal bool Sees(System.Numerics.Vector3 position)
    {
        if (_snapshot is null) return false;
        int x = (int)MathF.Floor(position.X / _snapshot.CellSizeMeters), z = (int)MathF.Floor(position.Z / _snapshot.CellSizeMeters);
        if (_width == 0) return _visible.Contains(new(x, z));
        x -= _minimumX;
        z -= _minimumZ;
        return (uint)x < (uint)_width && (uint)z < (uint)_height &&
            _snapshot.Cells[z * _width + x].State == IntelligenceState.Visible;
    }

    internal bool Identifies(EntityId entity) => _identified.Contains(IntelligenceContactKey.FromEntity(entity));
}

/// <summary>Whether an entity of the player is drawn, asked without building the list of everything that is drawn.</summary>
internal static class OwnedEntityVisibility
{
    internal static bool IsDrawn(EntityRegistry entities, EntityId entity, PlayerId player)
    {
        if (!player.IsSpecified || !entity.IsValid || !entities.TryGetComponent(entity, out VisualIdentity visual) ||
            ((RenderVisibilityMask)(uint)visual.Visibility & RenderVisibilityMask.World) == 0 ||
            !entities.HasComponent<WorldTransform>(entity)) return false;
        if (entities.TryGetComponent(entity, out BridgeCombat bridge)) return bridge.Faction.Value == player.Value;
        return entities.TryGetComponent(entity, out ControllableEntity control) && control.IsControllable && control.Owner == player &&
            (!entities.TryGetComponent(entity, out IntelligenceSignature signature) || signature.Faction.Value == player.Value);
    }
}
