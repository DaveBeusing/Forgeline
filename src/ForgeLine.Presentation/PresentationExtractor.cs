using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Presentation.Squads;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class PresentationExtractor : IPresentationSource, IDecalVisibility, IWorldAudioVisibility
{
    private static readonly ArtilleryWeaponCatalog DefaultArtilleryWeapons = DirectorateContent.CreateArtilleryWeaponCatalog();
    private readonly MechanicalPoseHistory _mechanicalHistory = new();
    private readonly HashSet<EntityId> _mechanicalShots = [];
    private readonly Dictionary<EntityId, SquadHit> _infantryHits = [];
    private readonly HashSet<EntityId> _infantryDeaths = [];
    private readonly Dictionary<string, (RuntimeSkinData Skin, RuntimeAnimationData Clip, int[] Nodes)> _infantrySockets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RuntimeSkinData Skin, RuntimeAnimationData Clip, int[] Nodes)> _captureInfantrySockets = new(StringComparer.Ordinal);
    private readonly PresentationSight _captureSight = new();
    private readonly PresentationSnapshotBuffer _buffer;
    private readonly FactionIntelligenceStore? _intelligence;
    private readonly FactionId _viewingFaction;
    private readonly AxisAlignedBounds? _intelligenceWorldBounds;
    private readonly PresentationExtractionContext? _extraction;
    private readonly RuntimeAssetCatalog? _runtimeAssets;
    private readonly TerrainPresentationProfile? _impactTerrain;
    private readonly SettlementImpactIndex? _impactSettlement;
    private readonly Dictionary<EntityId, (WorldVisualId Visual, ResourceDepositVariantSelection Selection, Vector3 Tint)> _resourceVariants = [];
    private readonly ResourceDepositFieldComposer? _resourceFields;
    private readonly IChunkDecorationProvider? _decorations;
    private readonly RenderInstanceList.Section _staticDressing = RenderInstanceList.Section.Empty;
    private readonly CrossingVisualLayout? _crossingLayout;
    private readonly EntityId[] _visualCrossingEntities = [];
    private readonly Dictionary<EntityId, InfrastructureFeaturePresentationMetadata> _knownCrossings = [];
    private readonly InstanceListBuilder _instances = new();
    private readonly Dictionary<EntityId, bool> _replacedRoads = [];
    private readonly ConveyorNetworkCapture? _conveyors;
    // Used only inside the tick. Everything else with a history belongs to the preparation.
    private readonly ConveyorCargoReader? _cargoReader;
    private readonly PresentationFrame _direct = new();
    private readonly PresentationSight _frameSight = new();
    private PresentationSight? _sight;
    private CoverMap? _cover;
    internal long CaptureScratchRetainedBytes => _instances.RetainedBytes +
        (long)_combatGroupScratch.Capacity * System.Runtime.CompilerServices.Unsafe.SizeOf<CombatGroupMemberReadModel>();
    private readonly KnownAirDefence _knownAirDefence = new();
    private readonly VfxEffectPool _vfxPool = new();
    private readonly DecalPool _decals = new();
    // A match remembers its own traces. These here belong to pictures without one.
    private readonly GroundMarkField _groundMarks = new();
    private GroundMarkSnapshot? _marksWithTracks;
    private (GroundMarkSnapshot Marks, IReadOnlyList<GroundTrackChunk> Tracks) _marksAndTracks;

    // The same object as long as nothing has changed, because the renderers compare it.
    private GroundMarkSnapshot CaptureGroundMarks()
    {
        GroundMarkSnapshot marks = GroundMarks.Capture();
        if (!_viewingFaction.IsSpecified || _extraction?.Scenario.Services.BattleTraces is not { } traces) return marks;
        IReadOnlyList<GroundTrackChunk> tracks = traces.TracksOf(_viewingFaction).Capture();
        if (_marksWithTracks is null || !ReferenceEquals(_marksAndTracks.Marks, marks) || !ReferenceEquals(_marksAndTracks.Tracks, tracks))
            (_marksWithTracks, _marksAndTracks) = (marks with { Tracks = tracks }, (marks, tracks));
        return _marksWithTracks;
    }

    private readonly RunwayCraterMarks _runwayMarks = new();
    private GroundMarkField GroundMarks => _viewingFaction.IsSpecified && _extraction?.Scenario.Services.BattleTraces is { } traces ? traces.Of(_viewingFaction) : _groundMarks;
    private readonly RenderInstance[] _decalScratch = new RenderInstance[128];
    private EntityRegistry? _decalEntities;
    private ulong? _vfxTick;
    private SimulationSessionId _vfxSession;
    private readonly AlertLifecycleTracker _alerts = new();
    private readonly SectorControlTracker _sectorControl = new();
    private readonly AirAttackTracker _airAttacks = new();
    private readonly CargoFleetShortageTracker _cargoFleet = new();
    private readonly List<CombatGroupMemberReadModel> _combatGroupScratch = [];
    private CombatGroupOperationalSnapshot? _previousCombatGroups;
    private readonly WorldAudioEventBridge? _worldAudio;
    public const int MaximumSnapshotEffects = 4096;
    private readonly List<QueuedVfxInstance> _queuedVfx = new(256);
    private int _droppedQueuedVfx;
    // Wrecks smolder for a while from the tick in which they first exist, seen or not.
    internal const ulong WreckFireTicks = 600;
    private const ulong WreckHeavySmokeTicks = 1_800, WreckLightSmokeTicks = 3_000;
    private readonly Dictionary<EntityId, ulong> _seenWrecks = [];
    private readonly Dictionary<EntityId, UnitSupplyState> _previousSupplyStates = [];
    private readonly List<ActiveCollapse> _collapses = [];
    private readonly FallenSoldiers _fallen = new();
    private readonly TrenchNetwork _trenches = new();
    private Func<Vector3, bool>? _isVisible;
    private SquadSurroundings? _surroundings;
    private readonly StrongholdCapture _strongholds = new();
    // The windows of each place in a building do not change.
    // The buildings with a fight inside that the player has already seen, and those of this capture.
    private readonly HashSet<GarrisonPlace> _closeCombats = [], _foughtOver = [];
    private const float WindowDepth = .5f, RifleHeight = 1.35f;
    private const int MaximumKnownPosts = 512;
    private readonly Dictionary<(GarrisonPlace Place, int Slot), SquadPost[]> _posts = [];
    private Vehicles.VehicleGround? _vehicleGround;
    private readonly FireStatusCapture _fireStatus = new();
    private readonly AimCapture _aim = new();
    private int[] _collapsedHouses = [];
    private ulong _houseGeometry;

    public PresentationExtractor(
        PresentationSnapshotBuffer buffer,
        FactionIntelligenceStore? intelligence = null,
        FactionId viewingFaction = default,
        AxisAlignedBounds? intelligenceWorldBounds = null,
        RuntimeAssetCatalog? runtimeAssets = null,
        ITerrainQuery? resourceTerrain = null,
        IChunkDecorationProvider? decorations = null,
        TerrainPresentationProfile? terrainProfile = null)
    {
        _buffer =
            buffer ??
            throw new ArgumentNullException(nameof(buffer));
        _intelligence = intelligence;
        _viewingFaction = viewingFaction;
        _intelligenceWorldBounds = intelligenceWorldBounds;
        _runtimeAssets = runtimeAssets;
        _impactTerrain = terrainProfile;
        _decorations = decorations;
        _resourceFields = resourceTerrain is null ? null : new(resourceTerrain, runtimeAssets);

        if (_intelligence is not null &&
            !_viewingFaction.IsSpecified)
        {
            throw new ArgumentException(
                "Faction-specific intelligence extraction requires a viewing faction.",
                nameof(viewingFaction));
        }
    }

    public PresentationExtractor(
        PresentationSnapshotBuffer buffer,
        PresentationExtractionContext extraction,
        RuntimeAssetCatalog? runtimeAssets = null,
        IChunkDecorationProvider? decorations = null,
        TerrainPresentationProfile? terrainProfile = null)
        : this(
            buffer,
            extraction?.Scenario.Intelligence ??
                throw new ArgumentNullException(nameof(extraction)),
            new FactionId(
                checked((uint)extraction.Player.Value)),
            extraction.Scenario.Terrain.WorldBounds,
            runtimeAssets, decorations: decorations, terrainProfile: terrainProfile)
    {
        _extraction = extraction;
        _impactSettlement = new(extraction.Scenario.Battlefield.Settlement);
        _resourceVariants = ResourceDepositVariantSeed.CreateMap(extraction.Scenario);
        _resourceFields = ResourceDepositFieldComposer.Create(extraction.Scenario, runtimeAssets);
        _worldAudio = new();
        _crossingLayout = CrossingVisualLayout.Create(extraction.Scenario.Battlefield, extraction.Scenario.Terrain);
        _visualCrossingEntities = extraction.Scenario.BattlefieldRuntime.CrossingEntities.Values.ToArray();
        _crossingLayout.FollowCrossings(_visualCrossingEntities);
        _staticDressing = RenderInstanceList.From(CaptureStaticDressing(extraction.Scenario, _crossingLayout, MapWater.Create(extraction.Scenario.Battlefield, extraction.Scenario.Terrain))) is { Length: > 0 } dressing
            ? dressing.Sections[0] : RenderInstanceList.Section.Empty;
        _conveyors = new(extraction.Player);
        _cargoReader = new(extraction.Player);
    }

    private static RenderInstance[] CaptureStaticDressing(MatchRuntime scenario, CrossingVisualLayout layout, MapWater? water)
    {
        var instances = new List<RenderInstance>();
        foreach (var item in scenario.Battlefield.WorldObjects)
        {
            if (!item.PresentationOnly) continue;
            if (!scenario.Terrain.TrySampleHeight(item.Position.X, item.Position.Z, out float height))
                throw new InvalidOperationException($"Dressing '{item.Key}' lies outside terrain.");
            // A river cut this ground away. The gorge now shows the blocked ground that such rocks marked before.
            if (water is not null && water.IsCut(item.Position.X, item.Position.Z)) continue;
            float offset = item.Kind == WorldPresentationKind.Vegetation ? 0
                : item.Kind == WorldPresentationKind.Decal ? .04f : item.Scale.Y * .5f;
            // A separate presentation identity range cannot consume simulation allocator slots.
            uint identity = checked(0xE000_0000U + (uint)instances.Count);
            RenderTransform display = layout.Aprons.TryGetValue(item.Key, out var apron) ? apron :
                new(new(item.Position.X, height + offset, item.Position.Z),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, item.RotationDegrees * MathF.PI / 180), item.Scale);
            RenderInstance dressing = new(new EntityId(identity, 1), display,
                new(checked(5_000u + (uint)item.Visual)), RenderMaterialHandle.Default,
                RenderVisibilityMask.World, identity,
                WorldFeature: new(item.Visual, item.Kind, default, Inspectable: false));
            instances.Add(ForestPalette.TryDress(dressing, out RenderInstance plant) ? plant : dressing);
        }
        instances.AddRange(layout.Approaches);
        instances.AddRange(layout.Roads);
        return instances.ToArray();
    }

    /// <summary>Changes whenever another extraction of the same tick would answer a new player request.</summary>
    public ulong InteractionRevision => _extraction?.Interaction.Revision ?? 0;

    /// <summary>Off, fallen soldiers disappear as soon as they lie on the ground.</summary>
    public bool FallenSoldiersStay { get => _fallen.Stay; set => _fallen.Stay = value; }

    /// <summary>The player requests that the last capture has seen.</summary>
    public ulong CapturedInteractionRevision { get; private set; }

    /// <summary>Takes over a completed tick and prepares its picture at once.</summary>
    public void OnTickCompleted(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        Capture(_direct, context, copy: false, merge: false);
        PresentationSnapshot snapshot = Prepare(_direct, parallel: false);
        _buffer.Publish(snapshot, System.Diagnostics.Stopwatch.GetTimestamp() - started, 0);
    }

    internal PresentationSnapshotBuffer Buffer => _buffer;

    internal SimulationSessionId SessionId => _extraction?.Scenario.Simulation.SessionId ?? SimulationSessionId.None;

    /// <summary>
    /// Copies what the picture of a tick needs. Runs inside the tick and may ask the live services, but changes
    /// nothing that <see cref="Prepare"/> uses.
    /// </summary>
    internal void Capture(PresentationFrame frame, SimulationContext context, bool copy, bool merge)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        frame.Begin(context, copy, merge);
        frame.Interaction = _extraction?.Interaction.Capture() ?? default;
        CapturedInteractionRevision = frame.Interaction.Revision;
        ref readonly PresentationInteractionRequestSnapshot interaction = ref frame.Interaction;
        DebugOverlayCategory requiredDebugData = DebugOverlayPolicy.ResolveRequiredData(
            interaction.DebugCategories, interaction.StrategicOverlay);
        if (_extraction is not null) ApplyDebugCaptureState(_extraction.Scenario, requiredDebugData);
        CaptureAtOnce(frame, context, copy);
        frame.AddStep(context.Tick, _extraction?.Scenario.Services.CombatRuntime.Events, frame.Intelligence);
        if (frame.Intelligence is { } intelligence) _captureSight.Update(intelligence, _intelligenceWorldBounds.HasValue);
        for (int index = frame.CombatFacts.Count; index < frame.Events.Count; index++)
        {
            // Whoever fires out of a vehicle is not on the battlefield himself. His shots belong to the vehicle.
            CombatEvent item = frame.Events[index];
            if (TransportRules.Outside(context.Entities, item.Source) is var shooter && shooter != item.Source) frame.Events[index] = item with { Source = shooter };
            frame.CombatFacts.Add(CaptureCombatFacts(context.Entities, frame.Events[index], _captureSight));
        }
        if (_extraction is { } extraction) CaptureServices(frame, context, extraction, requiredDebugData != DebugOverlayCategory.None);
        frame.CaptureTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
    }

    private const int CopyParts = 3;

    // The largest models do not depend on each other, so the workers of the simulation share them. They rest at the
    // end of a tick. Each part only reads the match and fills fields of its own.
    private void CaptureAtOnce(PresentationFrame frame, SimulationContext context, bool copy)
    {
        PresentationExtractionContext? extraction = _extraction;
        context.Jobs.Run(copy ? 5 + CopyParts : 5, part =>
        {
            switch (part)
            {
                case 0:
                    frame.Intelligence = CaptureIntelligence();
                    if (extraction is not null) frame.Guidance = PlayerGuidanceSummaryFactory.Capture(context, extraction, frame.Intelligence);
                    break;
                case 1:
                    if (extraction is not null) _cargoReader!.Read(context.Entities, extraction.Scenario.Inventories, frame.Cargo);
                    break;
                case 2:
                    if (extraction is not null) frame.Actions = PlayerActionSnapshotFactory.Capture(context, extraction, frame.Interaction);
                    break;
                case 3:
                    if (extraction is not null) frame.Causes = OperationsCauseCapture.Capture(context, extraction);
                    break;
                case 4:
                    if (extraction is not null) frame.Experience = CapturePlayerExperience(context, frame.Interaction);
                    break;
                default:
                    frame.CopyEntities(context, part - 5, CopyParts);
                    break;
            }
        }, maximumHelpers: 3);
    }

    // Models that read services of the running match. All of them are copies when this returns.
    private void CaptureServices(PresentationFrame frame, SimulationContext context, PresentationExtractionContext extraction,
        bool diagnosticsRequested)
    {
        ref readonly PresentationInteractionRequestSnapshot interaction = ref frame.Interaction;
        MatchRuntime scenario = extraction.Scenario;
        frame.Cover = scenario.Services.Cover.Freeze();
        SettlementBuildingState houses = scenario.Services.SettlementBuildings;
        if (_houseGeometry != houses.GeometryVersion)
        {
            _houseGeometry = houses.GeometryVersion;
            _collapsedHouses = [.. houses.CaptureChanges().Where(static house => house.Health == 0).Select(static house => house.ObjectIndex)];
        }
        frame.CollapsedHouses = _collapsedHouses;
        frame.MapObstacles = scenario.Services.Obstacles.Fixed;
        frame.SettlementDamage = scenario.Services.SettlementKnowledge.Capture(_viewingFaction);
        frame.SceneryBreaks = scenario.Services.SceneryKnowledge.Capture(_viewingFaction);

        PlayerExperienceSnapshot experience = frame.Experience!.Value;
        frame.CargoFleet = null;
        if (!experience.IsMatchComplete)
        {
            frame.CargoFleet = _cargoFleet.Observe(context, scenario.Simulation.SessionId, extraction.Player,
                scenario.AutomatedDistribution.LastDebugSnapshot, scenario.Inventories);
            if (frame.CargoFleet.HasValue)
                experience = experience with { Alerts = experience.Alerts | PlayerAlertState.CargoFleetShortage };
        }
        frame.Experience = experience;
        if (frame.Intelligence is { } known)
            _knownAirDefence.Observe(known, position => IsPositionVisible(position, _captureSight), scenario.Simulation.Clock.TicksPerSecond);
        frame.StrategicOverlay = interaction.StrategicOverlay == StrategicOverlayMode.None ? null
            : StrategicOverlaySnapshotFactory.Capture(context, extraction, interaction.StrategicOverlay,
                frame.Intelligence, _crossingLayout, _knownAirDefence);
        frame.PlacementPreview = CapturePlacementPreview(context, interaction);
        frame.Construction = CaptureConstruction(context, interaction.DebugEnabled);
        frame.Debug = diagnosticsRequested ? CaptureDebug(context, interaction, frame.Construction) : null;

        scenario.Services.GroundMovement.SetNavigationDiagnosticObservations(interaction.NavigationDiagnosticsOpen);
        scenario.Progress.SetNavigationDiagnosticWindow(extraction.Player, interaction.NavigationDiagnosticsOpen, context.Tick);
        frame.Diagnosis = OperationsMeasurementCapture.Attach(context, extraction,
            OperationsChainCapture.Capture(context, extraction, frame.Actions, experience, interaction.SelectedEntities),
            frame.Actions, interaction.OperationsOpen && !experience.IsMatchComplete);
        if (experience.IsMatchComplete) frame.Causes = null;
        frame.Operations = interaction.OperationsOpen ? OperationsSnapshotFactory.Capture(context, extraction,
            interaction.SelectedEntities.Count == 1 ? interaction.SelectedEntities[0] : default, interaction.SelectedEntities) : null;

        frame.SimulationDiagnostics = scenario.Simulation.Diagnostics.Capture(scenario.Simulation);
        frame.Hover = interaction.HoverSessionId != scenario.Simulation.SessionId ? null
            : PlayerHoverSummaryFactory.Capture(context, extraction, interaction.HoveredEntity);
        frame.Debrief = CaptureMatchDebrief(experience);
        frame.Navigation = interaction.NavigationDiagnosticsOpen ? CaptureNavigationDiagnostics(context) : null;
        frame.ConstructionTemplate = ConstructionTemplatePreviewFactory.Capture(context, extraction);
        ConveyorPreviewRequest? conveyor = extraction.Interaction.CaptureConveyorRequest();
        frame.ConveyorRequest = conveyor?.Id ?? 0;
        frame.ConveyorPlan = conveyor is { } request && request.Issuer == extraction.Player
            ? scenario.Services.Conveyors.Preview(context.Entities, extraction.Player, request.Request, extraction.Side.CommandCore) : null;
        frame.AvailableSteel = context.Entities.TryGetComponent(extraction.Side.CommandCore, out InventoryStorage storage)
            ? scenario.Inventories.GetAvailableQuantity(storage.InventoryId, ResourceIds.Steel) : 0;
        frame.SelectedOrders = interaction.SelectedEntities.Count == 0 ? null
            : SelectedUnitOrderSnapshotFactory.Capture(context, extraction, interaction.SelectedEntities);
        frame.Situation = interaction.MapOpen ? SituationSnapshot.Capture(context, extraction) : null;
        frame.Transports = TransportSnapshot.Capture(context.Entities, extraction.Player, interaction.SelectedEntities);
        frame.Lift = interaction.Lift is { } lift ? new(lift.Task, lift.Goal, scenario.Services.AirLift.Preview(context.Entities, interaction.SelectedEntities, lift.Task, lift.Goal)) : null;
        frame.Flight = interaction.Flight is { } planned ? FlightPreview.Capture(context.Entities, scenario.Services.AirFlights, interaction.SelectedEntities, planned) : null;
        frame.Crates = SupplyCrateSnapshot.Capture(context.Entities, scenario.Inventories, extraction.Player, interaction.SelectedEntities);
        frame.Seekers = SeekerSnapshot.Capture(context.Entities, scenario.Services.Weapons, extraction.Player, interaction.SelectedEntities, context.Tick);
        frame.Racks = MissileRackSnapshot.Capture(context.Entities, scenario.Services.Weapons, extraction.Player, interaction.SelectedEntities, context.Tick);
        frame.Marks = TargetMarkSnapshot.Capture(extraction.Scenario.Intelligence, extraction.Player);
        frame.Strikes = StrikeSnapshot.Capture(context.Entities, extraction.Player, entity => IsVisibleToViewer(context.Entities, entity));
        frame.Helipads = HelipadText.Capture(context.Entities, extraction.Player);
        frame.Airfields = AirfieldText.Capture(context.Entities, extraction.Player);
        frame.Jamming = JammingSnapshot.Capture(context.Entities, extraction.Player, interaction.SelectedEntities, entity => IsVisibleToViewer(context.Entities, entity));
        frame.Care = CareSnapshot.Capture(context.Entities, extraction.Player, interaction.SelectedEntities);
        frame.Ranks = RankSnapshot.Capture(context.Entities, extraction.Player, interaction.SelectedEntities);
        frame.Crew = CrewDetail.Capture(context, extraction, interaction.SelectedEntities, entity => ResolveAimYaw(context.Entities, entity));
        EntityId aimed = frame.Hover is { Category: PlayerHoverCategory.IdentifiedContact } enemy ? enemy.Entity : default;
        frame.FireStatus = _fireStatus.Capture(context, extraction, interaction.SelectedEntities, aimed);
        frame.Aim = _aim.Capture(context, extraction, interaction.SelectedEntities, aimed, frame.Events, frame.CombatFacts);
    }

    /// <summary>
    /// Builds the picture of a captured frame. Reads only the frame and data that never changes during a match, so it
    /// may run beside the simulation. Frames must be prepared one after the other.
    /// </summary>
    internal PresentationSnapshot Prepare(PresentationFrame frame, bool parallel)
    {
        SimulationContext context = frame.Context;
        PresentationInteractionRequestSnapshot interaction = frame.Interaction;
        FactionIntelligenceSnapshot? intelligenceSnapshot = frame.Intelligence;
        SimulationTick first = frame.Steps[0].Tick;
        _cover = frame.Cover;
        if (_extraction is { } match)
            (_surroundings ??= SquadSurroundings.Of(match.Scenario)).Update(context.Entities, frame.CollapsedHouses);
        LookWith(intelligenceSnapshot);
        _trenches.Update(context.Entities, entity => IsVisibleToViewer(context.Entities, entity));

        SimulationSessionId session = _extraction?.Scenario.Simulation.SessionId ?? SimulationSessionId.None;
        _worldAudio?.Begin(session, _extraction?.Player ?? default, context.Tick, context.TickDuration, first);
        _mechanicalShots.Clear(); _infantryHits.Clear(); _infantryDeaths.Clear();
        _mechanicalHistory.Begin(session, context.Tick.Value, context.TickDuration.TotalSeconds, first.Value);
        if (_vfxTick.HasValue && (session != _vfxSession || first.Value < _vfxTick.Value))
        {
            _vfxPool.Reset(); _decals.Reset(); _groundMarks.Reset(); _seenWrecks.Clear(); _instances.Restart(); _replacedRoads.Clear(); _knownCrossings.Clear(); _collapses.Clear(); _fallen.Clear(); _posts.Clear(); _slides.Clear(); _ropeRiders.Clear(); _flaresSeen.Clear(); _closeCombats.Clear(); _previousSupplyStates.Clear(); _vfxTick = _dustTick = null;
            _projectileTrailPositions.Clear(); _visibleTrailProjectiles.Clear(); _retiredTrailProjectiles.Clear();
        }
        _decalEntities = context.Entities;
        // A capture that starts later than the first tick comes from a save: its wrecks are old news.
        if (_vfxTick is null && context.Tick.Value > 1) AdoptExistingWrecks(context.Entities);
        int eventStart = 0;
        foreach (PresentationFrame.Step step in frame.Steps)
        {
            _vfxPool.BeginTick(step.Tick);
            _decals.BeginTick(step.Tick);
            // A shot counts as seen when it was seen in its own tick.
            LookWith(step.Intelligence);
            if (_vfxTick is null || step.Tick.Value > _vfxTick.Value)
                CaptureCombatVfx(frame.Events, frame.CombatFacts, eventStart, step.EventEnd);
            eventStart = step.EventEnd;
        }
        LookWith(intelligenceSnapshot);
        _vfxTick = context.Tick.Value; _vfxSession = session;
        CaptureNewWreckVfx(context);
        CaptureLifts(context.Entities, context.Tick, context.TickDuration.TotalSeconds);
        CaptureCargo(context.Entities);
        CaptureCloseCombatVfx(context);

        // Both only read the frame and their own history, so they need not wait for the instances.
        Task? beside = null;
        SectorControlSnapshot? sectorControl = null;
        CombatGroupOperationalSnapshot? combatGroups = null;
        if (parallel && _extraction is not null) beside = Task.Run(CaptureArmy);
        else CaptureArmy();
        RenderInstanceList instances;
        InstanceChanges changes;
        try
        {
            _conveyors?.Update(context.Entities, frame.Cargo);
            (instances, changes) = CaptureRenderInstances(context);
        }
        finally
        {
            // Nobody may touch the frame again before the other part has finished, not even after a failure.
            // Waiting runs the part here when no other thread has started it yet. Its failure is thrown below.
            try { beside?.Wait(); } catch (AggregateException) { }
        }
        beside?.GetAwaiter().GetResult();

        void CaptureArmy()
        {
            if (_extraction is null) return;
            if (intelligenceSnapshot is not null) sectorControl = _sectorControl.Update(context, _extraction, intelligenceSnapshot);
            combatGroups = CombatGroupOperationalSnapshotFactory.Capture(context, _extraction.Player,
                _extraction.Scenario.Simulation.SessionId, _combatGroupScratch, _previousCombatGroups);
        }

        PlayerExperienceSnapshot? playerExperience = frame.Experience;
        ActionableAlertSnapshot? actionableAlerts = null;
        if (_extraction is not null && playerExperience is { } experience)
        {
            actionableAlerts = _alerts.Capture(context, _extraction, experience, frame.Events, first, frame.CargoFleet, interaction.Notifications,
                experience.IsMatchComplete ? null : _sectorControl.Alert,
                experience.IsMatchComplete || intelligenceSnapshot is null ? null : _airAttacks.Update(session, experience.Player, intelligenceSnapshot,
                    context.Entities.TryGetComponent(_extraction.Side.CommandCore, out WorldTransform core) ? core.Position : null,
                    _extraction.Scenario.Simulation.Clock.TicksPerSecond)).WithCauses(frame.Causes)
                .WithPlaces(context.Entities, _extraction.Scenario.Terrain.WorldBounds);
            PlayerAlertState currentAlerts = PlayerAlertState.None;
            foreach (var alert in actionableAlerts.Alerts) currentAlerts |= alert.Identity.Kind;
            playerExperience = experience with { Alerts = currentAlerts };
        }
        frame.StrategicOverlay?.AttachSectors(sectorControl);
        _previousCombatGroups = combatGroups;
        bool selected = _extraction is not null && interaction.SelectedEntities.Count != 0;
        return new PresentationSnapshot(instances, context.Tick, context.TickDuration, context.Entities.EntityCount,
            intelligenceSnapshot, session, playerExperience, frame.PlacementPreview, frame.Debug, frame.Construction,
            frame.SimulationDiagnostics, frame.Actions,
            _vfxPool.Metrics with { PublishedEffects = _queuedVfx.Count, DiscardedSnapshotEffects = _droppedQueuedVfx },
            frame.StrategicOverlay, combatGroups, frame.Hover, frame.Guidance, frame.Operations, actionableAlerts)
        {
            Changes = changes,
            ChunkDecorations = _decorations?.Capture(),
            SettlementDamage = frame.SettlementDamage,
            SceneryBreaks = frame.SceneryBreaks,
            Diagnosis = frame.Diagnosis,
            Situation = frame.Situation,
            OperationsCauses = frame.Causes,
            MatchDebrief = frame.Debrief,
            Goal = _extraction is null ? default : MatchGoalReadModel.Capture(context.Entities, _extraction, intelligenceSnapshot),
            NavigationDiagnosis = frame.Navigation,
            ConstructionTemplate = frame.ConstructionTemplate,
            Conveyors = CaptureConveyors(frame, playerExperience?.Selection),
            DecalMetrics = _decals.Metrics,
            GroundMarks = _runwayMarks.With(CaptureGroundMarks(), context.Entities, entity => _extraction is null || IsVisibleToViewer(context.Entities, entity)),
            WorldAudio = _worldAudio?.Complete(playerExperience, this),
            SelectedOrders = frame.SelectedOrders,
            FireStatus = frame.FireStatus,
            Transports = frame.Transports,
            Lift = frame.Lift,
            Flight = frame.Flight,
            Crates = frame.Crates,
            Racks = frame.Racks,
            Seekers = frame.Seekers,
            Care = frame.Care,
            Marks = frame.Marks,
            Strikes = frame.Strikes,
            Jamming = frame.Jamming,
            Helipads = frame.Helipads,
            Airfields = frame.Airfields,
            Ranks = frame.Ranks,
            Crew = frame.Crew,
            Aim = frame.Aim,
            Obstacles = _extraction is null ? ObstacleSnapshot.Empty
                : ObstacleSnapshot.Capture(context.Entities, _extraction.Player, context.Tick.Value, entity => IsVisibleToViewer(context.Entities, entity)),
            FieldWork = _extraction is null ? FieldWorkSnapshot.Empty : FieldWorkSnapshot.Capture(context.Entities, _extraction.Player),
            MapObstacles = frame.MapObstacles,
            Strongholds = _extraction is null ? StrongholdSnapshot.Empty : _strongholds.Capture(context.Entities, _extraction.Scenario.Services.Garrisons,
                _extraction.Player, frame.CollapsedHouses, entity => IsVisibleToViewer(context.Entities, entity)),
            SelectedSight = selected ? SelectedSightSnapshot.Capture(context, _extraction!, interaction.SelectedEntities) : null,
            DockingZones = _extraction is null ? null : LogisticsZoneSnapshot.Capture(context.Entities, _extraction.Player,
                _extraction.Scenario.Terrain, interaction.SelectedEntities,
                interaction.HoverSessionId == session ? interaction.HoveredEntity : default)
        };
    }

    private ConveyorConstructionReadModel? CaptureConveyors(PresentationFrame frame, PlayerSelectionSummary? selected)
    {
        if (_extraction is null) return null;
        EntityRegistry entities = frame.Context.Entities;
        var scenario = _extraction.Scenario;
        var ports = _conveyors!.Ports;
        // The marker/description budget is independent of the authoritative port set.
        var information = ports.Take(128).Select(port =>
        {
            int mask = scenario.Services.ConveyorFlow.AllowedResources(entities, port);
            return new ConveyorPortInformation(port.Building, port.Input,
                ConveyorPortInformationCapture.Materials(scenario, mask), mask);
        }).ToArray();
        var pieces = _conveyors.Pieces;
        BuildingConveyorConnectionSnapshot? selectedConnections = null;
        if (selected is { Count: 1, Kind: PlayerSelectionKind.Building } focus &&
            entities.IsAlive(focus.PrimaryEntity) &&
            entities.TryGetComponent(focus.PrimaryEntity, out ControllableEntity control) &&
            control.Owner == _extraction.Player &&
            (control.Category & ControllableEntityCategory.Building) != 0)
        {
            bool unavailable = !entities.TryGetComponent(focus.PrimaryEntity, out CompletedBuilding completed) ||
                completed.Owner != _extraction.Player ||
                entities.TryGetComponent(focus.PrimaryEntity, out HealthState health) && health.IsDepleted;
            selectedConnections = BuildingConveyorConnectionCapture.Capture(focus.PrimaryEntity,
                _extraction.Player, ports, pieces,
                port => ConveyorPortInformationCapture.Materials(scenario,
                    scenario.Services.ConveyorFlow.AllowedResources(entities, port)), unavailable);
        }
        return new(frame.ConveyorRequest, frame.Context.Tick, frame.ConveyorPlan, frame.AvailableSteel, pieces, ports)
        { PortInformation = Array.AsReadOnly(information), SelectedBuildingConnections = selectedConnections,
            BeltMaterials = ConveyorPortInformationCapture.Materials(scenario, (1 << ConveyorSimulationSystem.EligibleResources.Count) - 1) };
    }

    private (RenderInstanceList Instances, InstanceChanges Changes) CaptureRenderInstances(
        SimulationContext context)
    {
        EntityRegistry entities =
            context.Entities;

        _queuedVfx.Clear(); _droppedQueuedVfx = 0;
        CaptureResourceFields(entities);
        _instances.Begin(context.Tick.Value * context.TickDuration.TotalSeconds);

        bool bridgeOperational = false, fordOperational = false;
        if (_intelligence is null) _crossingLayout?.ReadCrossings(entities, out bridgeOperational, out fordOperational);
        if (_crossingLayout is not null)
        {
            foreach (EntityId crossing in _visualCrossingEntities)
            {
                if (!entities.TryGetComponent(crossing, out InfrastructurePresentationIdentity identity)) continue;
                InfrastructureFeaturePresentationMetadata known = IsVisibleToViewer(entities, crossing)
                    ? ResolveInfrastructurePresentationState(entities, crossing)
                    : _knownCrossings.GetValueOrDefault(crossing, new(identity.Kind, InfrastructurePresentationState.Operational));
                _knownCrossings[crossing] = known;
                if (_intelligence is null || known.State != InfrastructurePresentationState.Operational) continue;
                bridgeOperational |= known.Kind == InfrastructurePresentationKind.RoadBridge;
                fordOperational |= known.Kind == InfrastructurePresentationKind.Ford;
            }
        }
        foreach (EntityId entity in entities.Query<
                     WorldTransform,
                     VisualIdentity>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            if (!IsVisibleToViewer(
                    entities,
                    entity))
            {
                if (_knownCrossings.TryGetValue(entity, out InfrastructureFeaturePresentationMetadata remembered))
                    _instances.Add(CaptureRememberedCrossing(entities, entity, remembered));
                continue;
            }

            WorldTransform transform =
                entities.GetComponent<WorldTransform>(
                    entity);
            VisualIdentity visual =
                entities.GetComponent<VisualIdentity>(
                    entity);

            RenderVisibilityMask visibility =
                (RenderVisibilityMask)(uint)visual.Visibility;

            SelectablePresentationMetadata selectable =
                entities.TryGetComponent(
                    entity,
                    out ControllableEntity controllable) &&
                controllable.IsControllable
                    ? new SelectablePresentationMetadata(
                        controllable.Owner,
                        controllable.Category,
                        _extraction is not null && controllable.Owner == _extraction.Player &&
                        entities.HasComponent<GroundMovement>(entity))
                    : SelectablePresentationMetadata.None;

            if (entities.TryGetComponent(entity, out BridgeCombat bridgeCombat))
                selectable = new SelectablePresentationMetadata(new PlayerId(bridgeCombat.Faction.Value),
                    ControllableEntityCategory.Building, false);

            // A player can order an attack on the crate of an enemy.
            bool isCrate = entities.TryGetComponent(entity, out SupplyCrate crate) && _extraction is not null;
            if (isCrate && crate.Owner != _extraction!.Player)
                selectable = new(crate.Owner, ControllableEntityCategory.Logistics, false);

            WorldFeaturePresentationMetadata worldFeature =
                entities.TryGetComponent(
                    entity,
                    out WorldPresentationIdentity worldPresentation)
                    ? new WorldFeaturePresentationMetadata(
                        worldPresentation.Visual,
                        worldPresentation.Kind,
                        ResolveResourcePresentationState(
                            entities,
                            entity,
                            worldPresentation.Kind),
                        worldPresentation.Inspectable)
                    : WorldFeaturePresentationMetadata.None;

            if (worldFeature.Kind == WorldPresentationKind.ResourceDeposit &&
                _resourceVariants.TryGetValue(entity, out var resourceVariant) && resourceVariant.Visual == worldFeature.Visual)
                worldFeature = worldFeature with { ResourceVariant = resourceVariant.Selection, ResourceTint = resourceVariant.Tint };

            UnitFeaturePresentationMetadata unitFeature =
                ResolveUnitPresentationState(
                    entities,
                    entity,
                    context.Tick);
            BuildingFeaturePresentationMetadata buildingFeature =
                ResolveBuildingPresentationState(
                    entities,
                    entity);
            if ((buildingFeature.Building == BuildingIds.WeaponPosition || buildingFeature.Building == BuildingIds.AirDefencePosition) && !buildingFeature.IsConstruction && !buildingFeature.IsDestroyed)
                buildingFeature = buildingFeature with { AimYawRadians = ResolveAimYaw(entities, entity) };
            if (buildingFeature.Building == BuildingIds.Trench && !buildingFeature.IsConstruction && !buildingFeature.IsDestroyed)
                buildingFeature = buildingFeature with { Joints = _trenches.Resolve(entity, transform) };
            if (buildingFeature.IsSpecified && CamouflageNets.Covers(entities, entity)) buildingFeature = buildingFeature with { IsCamouflaged = true };
            InfrastructureFeaturePresentationMetadata infrastructureFeature =
                ResolveInfrastructurePresentationState(
                    entities,
                    entity);

            // Keep legacy ECS transforms replay-stable; root the mesh only in presentation.
            if (_extraction is not null && worldFeature.Kind == WorldPresentationKind.Vegetation &&
                _extraction.Scenario.Terrain.TrySampleHeight(transform.Position.X, transform.Position.Z, out float ground))
                transform = transform with { Position = transform.Position with { Y = ground } };

            bool ownedProductionMotion = _extraction is not null &&
                MechanicalDoorPolicy.CanReadProduction(selectable.Owner, _extraction.Player);

            // Keep simulation transforms and mechanical travel untouched; adjust only the drawn copy.
            var renderTransform = ResourceDepositVisualTransform.Apply(
                new RenderTransform(transform.Position, transform.Rotation, transform.Scale), worldFeature);
            if (isCrate) ShowCrate(entity, crate, transform.Position, ref renderTransform, ref worldFeature);
            if (_crossingLayout is not null)
            {
                // Terrain wear lies under the opaque intact deck; do not project soil through concrete.
                if (_crossingLayout.IsCoveredGroundWear(renderTransform,worldFeature.Visual,bridgeOperational)) continue;
                if (worldFeature.Visual is WorldVisualId.DecalConcreteCrack or WorldVisualId.DecalRoadWear)
                    renderTransform = _crossingLayout.AlignBridgeOverlay(renderTransform,worldFeature.Visual,bridgeOperational);
                if (infrastructureFeature.Kind is InfrastructurePresentationKind.RoadSegment or InfrastructurePresentationKind.RoadShoulder or
                    InfrastructurePresentationKind.RoadCurveShort or InfrastructurePresentationKind.RoadCurveLong or
                    InfrastructurePresentationKind.RoadJunctionT or InfrastructurePresentationKind.RoadJunctionCross &&
                    IsReplacedRoad(entities, entity)) continue;
                if (infrastructureFeature.Kind is InfrastructurePresentationKind.RoadCurveShort or InfrastructurePresentationKind.RoadCurveLong or
                    InfrastructurePresentationKind.RoadJunctionT or InfrastructurePresentationKind.RoadJunctionCross &&
                    entities.TryGetComponent(entity, out InfrastructurePresentationIdentity node))
                    renderTransform = _crossingLayout.AlignRoadNode(renderTransform, node.Key);
                if (infrastructureFeature.Kind is InfrastructurePresentationKind.RoadBridge or InfrastructurePresentationKind.Ford &&
                    entities.TryGetComponent(entity, out InfrastructurePresentationIdentity crossingIdentity) &&
                    _crossingLayout.Crossings.TryGetValue(crossingIdentity.Key, out var crossingTransform))
                    renderTransform = crossingTransform;
                if (!unitFeature.IsWreck && UnitRoles.Of(unitFeature.Unit).Has(UnitRole.Truck))
                    renderTransform = _crossingLayout.GroundTruck(renderTransform, UnitRoles.Of(unitFeature.Unit).Has(UnitRole.CargoTruck),
                        bridgeOperational, fordOperational);
            }
            ConveyorFeaturePresentationMetadata conveyor=default;
            if (entities.TryGetComponent(entity,out ConveyorPiece piece))
            {
                string state=piece.Placement.IsSupport || piece.Placement.Module==ConveyorModule.Endcap?"structural_intact":"idle_no_input";
                if(_conveyors is not null && _conveyors.TryGetStatus(entity,out ConveyorLinkStatus link))state=ConveyorFeaturePresentationMetadata.Surface(link);
                if (entities.TryGetComponent(entity,out HealthState health) && health.Fraction<.7)
                    state=health.IsDepleted?"destroyed":health.Fraction<.25?"critical":"damaged";
                conveyor=new(piece.Placement,state);
                renderTransform=new(piece.Placement.RenderPivot,piece.Placement.Rotation,new Vector3(18)*piece.Placement.LocalScale);
            }
            InstanceDraft draft = _instances.Draft;
            draft.ClearDetails();
            draft.Entity = entity;
            draft.Transform = renderTransform;
            draft.Mesh = new RenderMeshHandle(visual.VisualId);
            draft.Material = RenderMaterialHandle.Default;
            draft.Visibility = visibility;
            draft.DebugIdentity = entity.Index;
            draft.Selectable = selectable;
            draft.UnitFeature = unitFeature;
            draft.BuildingFeature = buildingFeature;
            draft.InfrastructureFeature = infrastructureFeature;
            if (worldFeature.Kind != default || worldFeature.IsSpecified || worldFeature.Inspectable)
            {
                draft.HasDetails = true;
                draft.WorldFeature = worldFeature;
                draft.ResourceField = _resourceFields?.Find(entity);
            }
            if (conveyor.IsSpecified)
            {
                draft.HasDetails = true;
                draft.ConveyorFeature = conveyor;
            }
            bool raises = entities.HasComponent<LauncherRadar>(entity);
            draft.MechanicalPose = conveyor.IsSpecified && _conveyors is not null && _conveyors.TryGetStatus(entity, out _) && entities.TryGetComponent(entity,out ConveyorFlowState flowPose)
                ? new MechanicalPose(true,0,flowPose.ActiveSeconds,context.Tick.Value*context.TickDuration.TotalSeconds,-1,0,0)
                : unitFeature.IsSpecified || buildingFeature.IsSpecified
                ? _mechanicalHistory.Capture(entity, transform.Position, transform.Rotation,
                    unitFeature.IsSpecified && !unitFeature.IsWreck && (!raises || LauncherRadar.Works(entities, entity)) || buildingFeature.State == BuildingPresentationState.Operational,
                    _mechanicalShots.Contains(entity), ResolveAimElevation(entities, entity),
                    buildingFeature.State == BuildingPresentationState.Operational,
                    MechanicalDoorPolicy.CanMove(buildingFeature.State,
                        ownedProductionMotion && entities.TryGetComponent(entity, out UnitProductionFacility motionFactory) ? motionFactory.Status : null,
                        ownedProductionMotion && entities.TryGetComponent(entity, out ProductionFacility motionProduction) ? motionProduction.Status : null),
                    ResolveInfantryAction(entities, entity, unitFeature, context.Tick, context.TickDuration.TotalSeconds), ResolveSquad(entities, entity, unitFeature, context.Tick.Value * context.TickDuration.TotalSeconds),
                    ResolveVehicle(entities, entity, unitFeature), ResolveAircraft(entities, entity, unitFeature, out EntityId flew), flew, raises ? LauncherRaiseRate : 0) : default;
            if (draft.MechanicalPose.Infantry.Soldiers is { } soldiers)
            {
                if (!unitFeature.IsWreck) _fallen.Compare(draft, soldiers, _mechanicalHistory, entity, _infantryHits.GetValueOrDefault(entity), _surroundings);
                else if (draft.MechanicalPose.Infantry.Phase == 0) _fallen.AddWreck(entity, soldiers, _mechanicalHistory.Seconds);
            }
            _instances.AddDraft();

            CaptureWorldAudioEntity(entities, entity, transform.Position, selectable, unitFeature, buildingFeature);

            if (unitFeature.IsSpecified || buildingFeature.IsSpecified)
                QueuePersistentStateVfx(
                    entities,
                    entity,
                    transform,
                    unitFeature,
                    buildingFeature,
                    context.Tick,
                    TrailOf(entities, entity));
            if (unitFeature.IsSpecified && !unitFeature.IsWreck &&
                entities.TryGetComponent(entity, out UnitIdentity movingUnit) &&
                !movingUnit.Roles.Has(UnitRole.Infantry) && !unitFeature.IsAirborne &&
                _mechanicalHistory.HasMoved(entity))
            {
                Vector3 dust = transform.Position - Vector3.Transform(Vector3.UnitZ * MathF.Abs(transform.Scale.Z) * .35f, transform.Rotation);
                if (_extraction is not null && _extraction.Scenario.Terrain.TrySampleHeight(dust.X, dust.Z, out float dustGround))
                    dust.Y = dustGround + .15f;
                QueueAt(VfxEffectKind.PersistentDust, dust, entity);
                if (context.Tick.Value % 8 == entity.Index % 8 && (!_viewingFaction.IsSpecified ||
                    entities.TryGetComponent(entity, out IntelligenceSignature signature) && signature.Faction == _viewingFaction))
                {
                    Vector3 trackPosition = dust with { Y = dust.Y - .09f };
                    bool tracked = UnitPresentationCatalog.TryGet(movingUnit.UnitId, out UnitPresentationDefinition? moving) && moving.IsTracked;
                    _decals.TrySpawn(new(tracked ? DecalKind.TrackedVehicle : DecalKind.TireTrack, DecalSurface.Ground,
                        new(trackPosition, transform.Rotation, new(Math.Clamp(MathF.Abs(transform.Scale.X) * .8f, .5f, 12), 1, 4)),
                        LifetimeTicks: 200, Strength: .28f), context.Tick, out _);
                }
            }
            QueueIndustrialVfx(entities, entity, transform, buildingFeature);
            QueueLogisticsVfx(
                entities,
                entity,
                transform);
        }

        _instances.AddFixed(_staticDressing);

        AdvanceCollapses(entities, context.Tick);
        QueueProjectileVfx(
            context);
        QueuePooledVfx();
        QueueSmokeScreens(context.Entities, context.Tick);
        int decalCount = _decals.CopyVisibleTo(_decalScratch, context.Tick, this);

        const uint SyntheticBase =
            0xF000_0000U;

        for (int index = 0;
             index < _queuedVfx.Count;
             index++)
        {
            QueuedVfxInstance queued =
                _queuedVfx[index];
            uint syntheticIndex =
                checked(
                    SyntheticBase +
                    (uint)index);

            _instances.Add(
                new RenderInstance(
                    new EntityId(
                        syntheticIndex,
                        1),
                    queued.Transform,
                    new RenderMeshHandle(
                        1),
                    RenderMaterialHandle.Default,
                    RenderVisibilityMask.World,
                    (uint)queued.Kind,
                    VfxFeature:
                        new VfxFeaturePresentationMetadata(
                            queued.Kind, queued.EmitterId, queued.Generation, queued.Continuous, queued.SpawnedAtTick) { SourceVelocity = queued.SourceVelocity }));
        }
        _instances.EndSection();

        for (int index = 0; index < decalCount; index++) _instances.Add(_decalScratch[index]);
        _instances.EndSection();
        for (int index = 0; index < _collapses.Count; index++)
            _instances.Add(CaptureCollapse(_collapses[index], context.Tick, context.TickDuration));
        foreach (RenderInstance goods in _cargo) _instances.Add(goods);
        _fallen.AddTo(_instances, _mechanicalHistory.Seconds, _isVisible ??= position => IsPositionVisible(position));
        return _instances.Finish();
    }

    private bool IsReplacedRoad(EntityRegistry entities, EntityId entity)
    {
        // The key of a piece of road never changes, so its text is compared only once.
        if (_replacedRoads.TryGetValue(entity, out bool replaced)) return replaced;
        replaced = entities.TryGetComponent(entity, out InfrastructurePresentationIdentity road) && _crossingLayout!.IsReplacedRoad(road.Key);
        _replacedRoads.Add(entity, replaced);
        return replaced;
    }

    // The share of every deposit depends on how many are visible, so they are counted before the instances are built.
    private void CaptureResourceFields(EntityRegistry entities)
    {
        if (_resourceFields is null) return;
        _resourceFields.Begin(entities);
        foreach (EntityId entity in entities.Query<ResourceDeposit, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            if (entities.TryGetComponent(entity, out VisualIdentity visual) &&
                ((RenderVisibilityMask)(uint)visual.Visibility & RenderVisibilityMask.World) != 0 &&
                entities.TryGetComponent(entity, out WorldPresentationIdentity identity) &&
                identity.Kind == WorldPresentationKind.ResourceDeposit && IsVisibleToViewer(entities, entity))
                _resourceFields.Admit(entity);
        _resourceFields.Compose();
    }

    private UnitFeaturePresentationMetadata ResolveUnitPresentationState(
        EntityRegistry entities,
        EntityId entity,
        SimulationTick tick)
    {
        if (entities.TryGetComponent(
                entity,
                out UnitWreckPresentationIdentity wreck))
        {
            return new UnitFeaturePresentationMetadata(
                wreck.UnitId,
                UnitPresentationDamageState.Wreck)
            {
                IsAirborne = entities.HasComponent<FallingWreck>(entity),
                WreckPhase = PhaseOf(WreckAge(entities, entity, tick)), WreckShape = UnitPresentationCatalog.ShapeOf(wreck)
            };
        }

        if (!entities.TryGetComponent(
                entity,
                out UnitIdentity unit) ||
            !UnitPresentationCatalog.TryGet(
                unit.UnitId,
                out _))
        {
            return UnitFeaturePresentationMetadata.None;
        }

        UnitPresentationDamageState state =
            UnitPresentationDamageState.Intact;

        if (entities.TryGetComponent(
                entity,
                out HealthState health))
        {
            state =
                health.Fraction switch
                {
                    <= 0.0 =>
                        UnitPresentationDamageState.Wreck,
                    <= 0.33 =>
                        UnitPresentationDamageState.Critical,
                    <= 0.67 =>
                        UnitPresentationDamageState.Damaged,
                    _ =>
                        UnitPresentationDamageState.Intact
                };
        }

        return new UnitFeaturePresentationMetadata(
            unit.UnitId,
            state,
            ResolveAimYaw(
                entities,
                entity))
        {
            IsAirborne = entities.TryGetComponent(entity, out AirMovementState flight) && flight.IsAirborne,
            RopeMeters = RopesOf(entities, entity),
            Sling = SlingOf(entities, entity)
        };
    }

    private static ulong WreckAge(EntityRegistry entities, EntityId wreck, SimulationTick tick)
    {
        ulong lost = entities.TryGetComponent(wreck, out UnitWreckPresentationIdentity unit) ? unit.DestroyedTick :
            entities.TryGetComponent(wreck, out BuildingWreckPresentationIdentity building) ? building.DestroyedTick : tick.Value;
        return tick.Value > lost ? tick.Value - lost : 0;
    }

    internal static WreckPhase PhaseOf(ulong age) =>
        age < WreckFireTicks ? WreckPhase.Burning : age < WreckLightSmokeTicks ? WreckPhase.Smouldering : WreckPhase.Cold;

    private float ResolveAimYaw(
        EntityRegistry entities,
        EntityId entity, PresentationSight? sight = null)
    {
        // A gun that needs time to turn shows where it points, also on the way to its target.
        if (entities.TryGetComponent(entity, out GunMount mount) && entities.TryGetComponent(entity, out WorldTransform hull))
        {
            Vector3 ahead = Vector3.Transform(Vector3.UnitZ, hull.Rotation);
            return MathF.IEEERemainder(mount.HeadingRadians - MathF.Atan2(ahead.X, ahead.Z), MathF.Tau);
        }

        if (!entities.TryGetComponent(
                entity,
                out WeaponState weapon) ||
            !weapon.Target.IsValid ||
            !IsVisibleToViewer(entities, weapon.Target, sight) ||
            !entities.IsAlive(
                weapon.Target) ||
            !entities.TryGetComponent(
                entity,
                out WorldTransform source) ||
            !entities.TryGetComponent(
                weapon.Target,
                out WorldTransform target))
        {
            return TryReadGroundAim(entities, entity, out Vector3 missionDirection, out _)
                ? MathF.Atan2(missionDirection.X, missionDirection.Z) : 0.0f;
        }

        Vector3 direction =
            target.Position -
            source.Position;
        direction.Y =
            0.0f;

        if (direction.LengthSquared() <=
            0.0001f)
        {
            return 0.0f;
        }

        Vector3 forward =
            Vector3.Transform(
                Vector3.UnitZ,
                source.Rotation);
        float bodyYaw =
            MathF.Atan2(
                forward.X,
                forward.Z);
        float targetYaw =
            MathF.Atan2(
                direction.X,
                direction.Z);
        float delta =
            targetYaw -
            bodyYaw;

        return MathF.Atan2(
            MathF.Sin(
                delta),
            MathF.Cos(
                delta));
    }

    /// <summary>How far the tubes of an air-defence launcher point up while it waits, and how fast they rise.</summary>
    private const float LauncherRestRadians = .45f, LauncherRaiseRate = .7f;

    private float ResolveAimElevation(EntityRegistry entities, EntityId entity, PresentationSight? sight = null)
    {
        if (!entities.TryGetComponent(entity, out WeaponState weapon) || !weapon.Target.IsValid ||
            !entities.IsAlive(weapon.Target) || !IsVisibleToViewer(entities, weapon.Target, sight) ||
            !entities.TryGetComponent(entity, out WorldTransform source) ||
            !entities.TryGetComponent(weapon.Target, out WorldTransform target))
        {
            if (entities.HasComponent<LauncherRadar>(entity))
                return entities.TryGetComponent(entity, out WeaponSetupState setup) && setup.Status == WeaponSetupStatus.Ready ? LauncherRestRadians : 0;
            if (!TryReadGroundAim(entities, entity, out Vector3 missionDirection, out float launchRise)) return 0;
            return Math.Clamp(MathF.Atan2(missionDirection.Y + launchRise,
                MathF.Sqrt(missionDirection.X * missionDirection.X + missionDirection.Z * missionDirection.Z)), -0.15f, 0.55f);
        }
        Vector3 direction = Vector3.Transform(target.Position - source.Position, Quaternion.Inverse(source.Rotation));
        return Math.Clamp(MathF.Atan2(direction.Y, MathF.Sqrt(direction.X * direction.X + direction.Z * direction.Z)),
            entities.HasComponent<LauncherRadar>(entity) ? LauncherRestRadians : -0.15f,
            entities.HasComponent<GunMount>(entity) ? MechanicalTransforms.MostFlakElevation : 0.55f);
    }
    /// <summary>Aim of a weapon that fires at a place, not at a unit.</summary>
    private bool TryReadGroundAim(EntityRegistry entities, EntityId entity, out Vector3 direction, out float launchRise)
    {
        if (!entities.TryGetComponent(entity, out AreaFire area) || !entities.TryGetComponent(entity, out WorldTransform source))
            return TryReadArtilleryAim(entities, entity, out direction, out launchRise);
        launchRise = 0;
        direction = Vector3.Transform(area.Center - source.Position, Quaternion.Inverse(source.Rotation));
        return direction.X * direction.X + direction.Z * direction.Z >= .0001f;
    }
    private bool TryReadArtilleryAim(EntityRegistry entities, EntityId entity, out Vector3 direction, out float launchRise)
    {
        direction = Vector3.Zero;
        launchRise = 0;
        if (!entities.TryGetComponent(entity, out UnitIdentity unit) || !unit.Roles.Has(UnitRole.Artillery) ||
            (_viewingFaction.IsSpecified && (!entities.TryGetComponent(entity, out IntelligenceSignature signature) ||
                signature.Faction != _viewingFaction)) ||
            !entities.TryGetComponent(entity, out FireMissionState mission) ||
            mission.Status is not (FireMissionStatus.Acquiring or FireMissionStatus.Firing or FireMissionStatus.WaitingReload) ||
            !entities.TryGetComponent(entity, out ArtilleryCapability capability) ||
            !entities.TryGetComponent(entity, out WorldTransform source)) return false;
        var weapons = _extraction?.Scenario.Services.ArtilleryWeapons ?? DefaultArtilleryWeapons;
        if (!weapons.TryGet(capability.WeaponId, out ArtilleryWeaponDefinition? definition) || definition is null) return false;
        direction = Vector3.Transform(mission.TargetPosition - source.Position, Quaternion.Inverse(source.Rotation));
        if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || !float.IsFinite(direction.Z) ||
            direction.X * direction.X + direction.Z * direction.Z < .0001f) return false;
        // Tangent of the existing parabolic trajectory; retain bounded cosmetic elevation.
        launchRise = 4 * definition.ApexHeightMeters;
        return true;
    }

    private static BuildingFeaturePresentationMetadata ResolveBuildingPresentationState(
        EntityRegistry entities,
        EntityId entity)
    {
        if (entities.TryGetComponent(
                entity,
                out BuildingWreckPresentationIdentity wreck) &&
            BuildingPresentationCatalog.TryGet(
                wreck.BuildingId,
                out _))
        {
            return new BuildingFeaturePresentationMetadata(
                wreck.BuildingId,
                BuildingPresentationState.Destroyed);
        }

        if (entities.TryGetComponent(
                entity,
                out ConstructionSite site) &&
            BuildingPresentationCatalog.TryGet(
                site.BuildingId,
                out _))
        {
            BuildingPresentationState constructionState =
                site.Progress switch
                {
                    < 0.34f =>
                        BuildingPresentationState.ConstructionFoundation,
                    < 0.67f =>
                        BuildingPresentationState.ConstructionFrame,
                    _ =>
                        BuildingPresentationState.ConstructionShell
                };

            return new BuildingFeaturePresentationMetadata(
                site.BuildingId,
                constructionState,
                site.Progress);
        }

        if (!entities.TryGetComponent(
                entity,
                out CompletedBuilding building) ||
            !BuildingPresentationCatalog.TryGet(
                building.BuildingId,
                out _))
        {
            return BuildingFeaturePresentationMetadata.None;
        }

        BuildingPresentationState state =
            BuildingPresentationState.Operational;

        if (entities.TryGetComponent(
                entity,
                out HealthState health))
        {
            state =
                health.Fraction switch
                {
                    <= 0.0 =>
                        BuildingPresentationState.Destroyed,
                    <= 0.33 =>
                        BuildingPresentationState.Critical,
                    <= 0.67 =>
                        BuildingPresentationState.Damaged,
                    _ =>
                        BuildingPresentationState.Operational
                };

            if (state is
                BuildingPresentationState.Destroyed or
                BuildingPresentationState.Critical or
                BuildingPresentationState.Damaged)
            {
                return new BuildingFeaturePresentationMetadata(
                    building.BuildingId,
                    state);
            }
        }

        if ((entities.HasComponent<RadarSensorState>(entity) &&
             !RadarOperation.IsOperational(entities, entity)) ||
            (entities.TryGetComponent(
                entity,
                out PowerConsumer consumer) &&
            (!consumer.Enabled ||
             consumer.State !=
             PowerOperationalState.Powered)))
        {
            state =
                BuildingPresentationState.Unpowered;
        }
        else if (entities.TryGetComponent(
                     entity,
                     out PowerGenerator generator) &&
                 (!generator.Enabled ||
                  generator.State ==
                  PowerGeneratorState.Offline))
        {
            state =
                BuildingPresentationState.Unpowered;
        }
        else if (entities.TryGetComponent(
                     entity,
                     out ResourceExtractor extractor) &&
                 extractor.State !=
                 ResourceExtractorState.Extracting)
        {
            state =
                BuildingPresentationState.Idle;
        }
        else if (entities.TryGetComponent(
                     entity,
                     out ProductionFacility production) &&
                 production.Status !=
                 ProductionStatus.Running)
        {
            state =
                BuildingPresentationState.Idle;
        }
        else if (entities.TryGetComponent(
                     entity,
                     out UnitProductionFacility unitProduction) &&
                 unitProduction.Status !=
                 UnitProductionStatus.Running)
        {
            state =
                BuildingPresentationState.Idle;
        }

        return new BuildingFeaturePresentationMetadata(
            building.BuildingId,
            state);
    }

    private static InfrastructureFeaturePresentationMetadata ResolveInfrastructurePresentationState(
        EntityRegistry entities,
        EntityId entity)
    {
        if (!entities.TryGetComponent(
                entity,
                out InfrastructurePresentationIdentity presentation))
        {
            return InfrastructureFeaturePresentationMetadata.None;
        }

        InfrastructurePresentationState state =
            InfrastructurePresentationState.Operational;

        if (entities.TryGetComponent(
                entity,
                out StrategicInfrastructureState infrastructure))
        {
            state =
                infrastructure.State switch
                {
                    StrategicInfrastructureOperationalState.Operational =>
                        InfrastructurePresentationState.Operational,
                    StrategicInfrastructureOperationalState.Restoring =>
                        InfrastructurePresentationState.Restoring,
                    StrategicInfrastructureOperationalState.Disabled =>
                        InfrastructurePresentationState.Disabled,
                    _ =>
                        InfrastructurePresentationState.Operational
                };
        }

        return new InfrastructureFeaturePresentationMetadata(
            presentation.Kind,
            state);
    }

    private static ResourceDepositPresentationState ResolveResourcePresentationState(
        EntityRegistry entities,
        EntityId entity,
        WorldPresentationKind kind)
    {
        if (kind != WorldPresentationKind.ResourceDeposit ||
            !entities.TryGetComponent(
                entity,
                out ResourceDeposit deposit))
        {
            return ResourceDepositPresentationState.None;
        }

        if (deposit.IsDepleted)
        {
            return ResourceDepositPresentationState.Depleted;
        }

        foreach (EntityId extractorEntity in entities.Query<ResourceExtractor>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            ResourceExtractor extractor =
                entities.GetComponent<ResourceExtractor>(
                    extractorEntity);

            if (extractor.Deposit == entity &&
                extractor.State == ResourceExtractorState.Extracting)
            {
                return ResourceDepositPresentationState.Active;
            }
        }

        return deposit.RemainingFraction >= 0.999_999
            ? ResourceDepositPresentationState.Untouched
            : ResourceDepositPresentationState.Active;
    }

    private PlayerExperienceSnapshot CapturePlayerExperience(
        SimulationContext context,
        in PresentationInteractionRequestSnapshot interaction)
    {
        PresentationExtractionContext extraction =
            _extraction!;
        MatchRuntime scenario =
            extraction.Scenario;

        var experience = PlayerExperienceSnapshotFactory.Capture(
            context.Entities,
            extraction.Player,
            extraction.Side.CommandCore,
            extraction.Side.StartingInventory,
            scenario.BattlefieldRuntime.MatchStateEntity,
            interaction.SelectedEntities,
            scenario.Inventories,
            scenario.Power,
            scenario.Production,
            scenario.UnitProduction,
            extraction.Commands.LatestFeedback,
            scenario.Intelligence,
            scenario.Services.UnitDefinitions,
            scenario.Services.BuildingDefinitions,
            context.Tick,
            scenario.Simulation.Clock.TicksPerSecond);
        return experience with { FrontLine = scenario.FrontLine?.Capture(), HoldTheLine = scenario.HoldTheLine?.Capture(), Selection = PlayerTacticalProtection.Attach(context.Entities,
            extraction.Player, experience.Selection, scenario.Services.Cover) };
    }

    private BuildingPlacementPreviewReadModel? CapturePlacementPreview(
        SimulationContext context,
        in PresentationInteractionRequestSnapshot interaction)
    {
        if (interaction.PlacementRequest is not
            BuildingPlacementPreviewRequest request ||
            request.Issuer !=
            _extraction!.Player)
        {
            return null;
        }

        if (request.LineEnd is { } lineEnd) return CaptureLinePreview(context, request, lineEnd);

        BuildingPlacementPreview preview =
            _extraction.Scenario.Services.BuildingPlacement.CreatePreview(
                context.Entities,
                request.Issuer,
                request.BuildingId,
                request.RequestedPosition,
                request.Orientation,
                newPlayerPlacement: true);

        if (_extraction.Scenario.Services.BuildingDefinitions.TryGet(preview.BuildingId, out var building))
        {
            var scenario = _extraction.Scenario;
            var deposit = context.Entities.TryGetComponent(preview.ResourceDeposit, out ResourceDeposit resource)
                ? resource.ResourceId : default;
            preview = preview with
            {
                ConveyorInputMaterials = preview.ConveyorInput.HasValue
                    ? ConveyorPortInformationCapture.Materials(scenario, scenario.Services.ConveyorFlow.PreviewAllowedResources(building, true, deposit)) : string.Empty,
                ConveyorOutputMaterials = preview.ConveyorOutput.HasValue
                    ? ConveyorPortInformationCapture.Materials(scenario, scenario.Services.ConveyorFlow.PreviewAllowedResources(building, false, deposit)) : string.Empty
            };
        }
        return new BuildingPlacementPreviewReadModel(
            request.RequestId,
            context.Tick,
            preview) { Airfield = CaptureAirfieldHelp(context, preview) };
    }

    // Suitable places change only when somebody builds or destroys something, and the search looks at many of them.
    private const ulong AirfieldSearchTicks = 100;
    private const int AirfieldSiteCount = 4;
    private IReadOnlyList<BuildingPlacementResult> _airfieldSites = [];
    private (EntityRegistry? Match, ulong Tick) _airfieldSearch;

    private AirfieldPlacementHelp? CaptureAirfieldHelp(SimulationContext context, in BuildingPlacementPreview preview)
    {
        if (preview.BuildingId != BuildingIds.Airfield) return null;
        MatchRuntime scenario = _extraction!.Scenario;
        if (!ReferenceEquals(_airfieldSearch.Match, context.Entities) || context.Tick.Value >= _airfieldSearch.Tick + AirfieldSearchTicks || context.Tick.Value < _airfieldSearch.Tick)
        {
            _airfieldSites = AirfieldSites.Find(scenario.Services.BuildingPlacement, context.Entities, _extraction.Player, AirfieldSiteCount);
            _airfieldSearch = (context.Entities, context.Tick.Value);
        }

        return new(AirfieldRules.IsReversed(scenario.Terrain.WorldBounds, new WorldTransform(preview.GroundPosition, BuildingFootprint.GetRotation(preview.Orientation), Vector3.One)), _airfieldSites);
    }

    // Which ground stays connected changes slowly and costs a search over the whole map.
    private const ulong RouteCheckIntervalTicks = 20;
    private readonly FortificationRouteCheck _routeCheck = new();
    private FortificationRouteImpact _routeImpact;
    private ulong _routeImpactRequest;
    private ulong _routeImpactTick;

    private BuildingPlacementPreviewReadModel CaptureLinePreview(
        SimulationContext context, in BuildingPlacementPreviewRequest request, Vector3 end)
    {
        MatchRuntime scenario = _extraction!.Scenario;
        IReadOnlyList<BuildingPlacementPreview> line = scenario.Services.BuildingPlacement.CreateLinePreview(
            context.Entities, request.Issuer, request.BuildingId, request.RequestedPosition, end, request.Orientation);
        if (_routeImpactRequest != request.RequestId || context.Tick.Value < _routeImpactTick ||
            context.Tick.Value >= _routeImpactTick + RouteCheckIntervalTicks)
        {
            _routeImpact = _routeCheck.Evaluate(context.Entities, request.Issuer, scenario.GetBase(request.Issuer).CommandCore,
                scenario.Services.Navigation.World.Grid, scenario.Logistics, line, scenario.Services.BuildingDefinitions[request.BuildingId]);
            _routeImpactRequest = request.RequestId;
            _routeImpactTick = context.Tick.Value;
        }
        return new(request.RequestId, context.Tick, line[0], line, _routeImpact,
            AirCover.Capture(context.Entities, scenario.Services, request.Issuer, request.BuildingId, line));
    }

    private BuildingConstructionDebugSnapshot? CaptureConstruction(
        SimulationContext context,
        bool debugEnabled)
    {
        MatchRuntime scenario =
            _extraction!.Scenario;

        if (!debugEnabled &&
            scenario.Services.BuildingConstruction.Metrics.ActiveSites <= 0)
        {
            return null;
        }

        return BuildingConstructionDebugSnapshot.Capture(
            context.Entities,
            scenario.Services.BuildingDefinitions);
    }

    private PresentationDebugSnapshot CaptureDebug(
        SimulationContext context,
        in PresentationInteractionRequestSnapshot interaction,
        BuildingConstructionDebugSnapshot? construction)
    {
        MatchRuntime scenario =
            _extraction!.Scenario;

        ResourceExtractionDebugSnapshot resources =
            ResourceExtractionDebugSnapshot.Capture(
                context.Entities,
                scenario.Extraction.Metrics,
                scenario.Services.Resources);
        LogisticsNetworkDebugSnapshot logistics =
            LogisticsNetworkDebugSnapshot.Capture(
                scenario.Logistics);

        return new PresentationDebugSnapshot(
            scenario.Services.GroundMovement.CaptureDebugSnapshot(),
            scenario.Services.FormationMovement.CaptureDebugSnapshot(),
            scenario.Services.Navigation.World,
            scenario.Services.Navigation.LastCompletedPath,
            scenario.Services.SpatialIndex.CaptureDebugSnapshot(
                interaction.DebugPlaneHeight + 0.1f),
            construction,
            resources,
            logistics,
            scenario.CargoTransport.LastDebugSnapshot,
            scenario.AutomatedDistribution.LastDebugSnapshot,
            scenario.AutomatedDistribution.LastCapacityDebugSnapshot,
            scenario.BattlefieldSupply.LastDebugSnapshot,
            scenario.Services.CombatDebugSnapshots.LastDebugSnapshot,
            scenario.Artillery.LastDebugSnapshot,
            scenario.Readiness.LastDebugSnapshot,
            scenario.Services.TacticalCombat.DebugEntries,
            scenario.Services.TacticalCombat.Metrics,
            scenario.Services.AutomaticResupply.Metrics,
            scenario.Services.BattlefieldIntelligence.DebugSensors,
            scenario.Services.BattlefieldIntelligence.Metrics,
            scenario.Opponents.DebugSnapshot,
            CaptureCrossingStates(
                context.Entities,
                scenario.BattlefieldRuntime));
    }

    private CombatPresentationFacts CaptureCombatFacts(EntityRegistry entities, in CombatEvent item, PresentationSight? sight)
    {
        // The crew sees its own shells burst in the sky, also beyond the ground in sight.
        bool ownAirburst = item.Type == CombatEventType.Impact && IsAirburst(item) && IsOwnedAudioEntity(entities, item.Source);
        bool positionVisible = ownAirburst || IsPositionVisible(item.Position, sight);
        bool sourceVisible = item.Source.IsValid && entities.IsAlive(item.Source) && IsVisibleToViewer(entities, item.Source, sight);
        bool targetVisible = item.Target.IsValid && entities.IsAlive(item.Target) && IsVisibleToViewer(entities, item.Target, sight);
        var source = new WorldTransform(item.Position, Quaternion.Identity, Vector3.One);
        bool hasSource = sourceVisible && entities.TryGetComponent(item.Source, out source);
        if (!hasSource) source = new(item.Position, Quaternion.Identity, Vector3.One);
        WorldTransform? target = targetVisible && entities.TryGetComponent(item.Target, out WorldTransform targetPose) ? targetPose : null;
        TargetClass? targetClass = targetVisible && entities.TryGetComponent(item.Target, out Targetable targetable) ? targetable.Class : null;
        Vector3 muzzle = item.Position;
        Quaternion rotation = Quaternion.Identity;
        bool passenger = false;
        if (item.Type == CombatEventType.ShotFired && hasSource)
        {
            passenger = IsPassengerShot(entities, item);
            muzzle = passenger
                ? source.Position + Vector3.Transform(new Vector3((item.Tick.Value / 4 % 2 == 0 ? .5f : -.5f) * source.Scale.X, .2f * source.Scale.Y, -.25f * source.Scale.Z), source.Rotation)
                // It leaves the rack below the wing, which is where the event happens.
                : GroundAttackText.IsLoad(item.Weapon) || item.Weapon == DirectorateContent.WeaponIds.FighterMissile ? item.Position
                : entities.HasComponent<Gunship>(item.Source) && item.Weapon != DirectorateContent.WeaponIds.NoseGun
                ? source.Position + Vector3.Transform(GunshipView.WingMuzzle(item.Weapon, item.Tick), source.Rotation)
                : ResolveSocketWorldPosition(entities, item.Source, "weapon_muzzle", source.Position, sight,
                    otherBarrel: DirectorateContent.WeaponIds.IsFlak(item.Weapon) && item.Tick.Value % 2 == 1);
            if (entities.TryGetComponent(item.Source, out SecondGun gun) && gun.Weapon == item.Weapon)
            {
                muzzle = SecondMuzzle(entities, item.Source, source, sight);
                Vector3 way = target.HasValue ? target.Value.Position - muzzle : Vector3.Transform(Vector3.UnitZ, source.Rotation);
                return new(IsCombatEffectVisible(entities, item, sight), positionVisible, sourceVisible, targetVisible,
                    IsOwnedAudioEntity(entities, item.Source) || IsPositionVisible(source.Position, sight),
                    target.HasValue && (IsOwnedAudioEntity(entities, item.Target) || IsPositionVisible(target.Value.Position, sight)),
                    source, target, muzzle, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(way.X, way.Z)), targetClass, default);
            }
            rotation = source.Rotation * Quaternion.CreateFromYawPitchRoll(ResolveAimYaw(entities, item.Source, sight),
                -ResolveAimElevation(entities, item.Source, sight), 0);
        }
        return new(ownAirburst || IsCombatEffectVisible(entities, item, sight), positionVisible, sourceVisible, targetVisible,
            hasSource && (IsOwnedAudioEntity(entities, item.Source) || IsPositionVisible(source.Position, sight)),
            target.HasValue && (IsOwnedAudioEntity(entities, item.Target) || IsPositionVisible(target.Value.Position, sight)),
            source, target, muzzle, rotation, targetClass,
            item.Type == CombatEventType.Impact ? ResolveImpactSurface(entities, item.Target, item.Position, targetClass, sight) : default) { IsPassengerShot = passenger };
    }

    // The machine gun stands on the turret and turns with it.
    private Vector3 SecondMuzzle(EntityRegistry entities, EntityId tank, in WorldTransform hull, PresentationSight? sight)
    {
        if (!entities.TryGetComponent(tank, out UnitIdentity identity) || !UnitPresentationCatalog.TryGet(identity.UnitId, out UnitPresentationDefinition? definition)) return hull.Position;
        Vector3 place = definition!.TurretPivot * hull.Scale + Vector3.Transform(definition.SecondMuzzle, Quaternion.CreateFromAxisAngle(Vector3.UnitY, ResolveAimYaw(entities, tank, sight)));
        return hull.Position + Vector3.Transform(place, hull.Rotation);
    }

    private static bool IsPassengerShot(EntityRegistry entities, in CombatEvent item) => item.Type == CombatEventType.ShotFired &&
        entities.IsAlive(item.Source) && entities.TryGetComponent(item.Source, out TroopCarrier carrier) && carrier.PassengerFire > 0 &&
        entities.TryGetComponent(item.Source, out WeaponState weapon) && weapon.WeaponId != item.Weapon;

    private void CaptureCombatVfx(
        List<CombatEvent> events,
        List<CombatPresentationFacts> facts,
        int start,
        int end)
    {
        for (int index = start;
             index < end;
             index++)
        {
            CombatEvent combatEvent =
                events[index];

            CombatPresentationFacts observed = facts[index];
            if (!observed.Visible)
            {
                continue;
            }

            if (combatEvent.Type == CombatEventType.DamageApplied && combatEvent.Amount > 0)
                _infantryHits[combatEvent.Target] = _infantryHits.GetValueOrDefault(combatEvent.Target).Or(SquadHit.Of(combatEvent, observed));
            if (combatEvent.Type == CombatEventType.EntityDestroyed) _infantryDeaths.Add(combatEvent.Target);
            CaptureWorldAudioCombat(combatEvent, observed);

            switch (combatEvent.Type)
            {
                case CombatEventType.ShotFired when VfxPresentationCatalog.IsThrown(combatEvent.Weapon):
                    break;
                case CombatEventType.ShotFired:
                    // The roof gun only kicks when it fires itself.
                    if (!observed.IsPassengerShot) _mechanicalShots.Add(combatEvent.Source);
                    CaptureShotVfx(
                        events,
                        facts,
                        index,
                        combatEvent);
                    break;

                case CombatEventType.Impact:
                    CaptureImpactVfx(
                        combatEvent, observed);
                    break;
                case CombatEventType.DamageApplied when combatEvent.ArmorResult is { } armor:
                    // A visible impact may reveal its result, never a hidden target's armor or the shooter's direction.
                    if (observed.PositionVisible && observed.TargetVisible)
                        SpawnAt(VfxPresentationCatalog.ResolveArmorResult(armor), combatEvent.Position, combatEvent.Tick);
                    break;
            }
        }
    }

    private InfantryActionInput ResolveInfantryAction(EntityRegistry entities, EntityId entity, UnitFeaturePresentationMetadata feature,
        SimulationTick tick, double tickSeconds)
    {
        if (!UnitRoles.IsInfantry(feature.Unit)) return default;
        bool hasWeapon = entities.TryGetComponent(entity, out WeaponState weapon);
        bool reload = hasWeapon && weapon.ReloadUntilTick > tick;
        ulong busyUntil = weapon.ReloadUntilTick.Value;
        // Putting a weapon down looks like loading it: the cover opens and the belt goes in.
        if (entities.TryGetComponent(entity, out WeaponSetupState setup) && setup.Status == WeaponSetupStatus.SettingUp && setup.ReadyAt > tick) (reload, busyUntil) = (true, setup.ReadyAt.Value);
        return new(true, feature.IsWreck, feature.IsWreck && entities.TryGetComponent(entity, out UnitWreckPresentationIdentity wreck) && _infantryDeaths.Contains(wreck.SourceEntity),
            hasWeapon && (weapon.Target.IsValid || entities.HasComponent<AreaFire>(entity)), reload, reload ? (busyUntil - tick.Value) * tickSeconds : 0,
            _infantryHits.ContainsKey(entity), ResolvePosture(entities, entity))
            { BodiesStay = feature.IsWreck && _fallen.SunkOf(entity, tick.Value * tickSeconds).HasValue, Slope = _extraction is not null && entities.TryGetComponent(entity, out WorldTransform place) ? InfantryAnimationState.SlopeAt(_extraction.Scenario.Terrain, place) : default };
    }

    private SquadInput ResolveSquad(EntityRegistry entities, EntityId entity, UnitFeaturePresentationMetadata feature, double seconds)
    {
        if (_surroundings is null || !UnitRoles.IsInfantry(feature.Unit)) return default;
        CrewWeapon weapon = UnitPresentationCatalog.Get(feature.Unit).CrewWeapon;
        bool hasTarget = entities.TryGetComponent(entity, out WeaponState aim) && aim.Target.IsValid;
        int crew = SquadSoldiers.CrewOf(feature.Unit), count = crew > 0 ? crew : SquadSoldiers.Count;
        int strength = entities.TryGetComponent(entity, out HealthState health) ? SquadSoldiers.Strength(health.Current, health.Maximum, count) : count;
        EntityId source = feature.IsWreck && entities.TryGetComponent(entity, out UnitWreckPresentationIdentity wreck) ? wreck.SourceEntity : default;
        return new(_surroundings, strength, source)
        {
            Posts = FindPosts(entities, entity),
            MiddleHeight = entities.TryGetComponent(entity, out WorldTransform place) ? place.Scale.Y * .5f : 0,
            Hit = _infantryHits.GetValueOrDefault(feature.IsWreck ? source : entity),
            // Assault squads carry charges instead of a launcher.
            HasSupport = UnitRoles.Of(feature.Unit).Has(UnitRole.LineInfantry) && !UnitRoles.HasCharges(feature.Unit),
            Crew = crew,
            SteersMissiles = weapon is CrewWeapon.GuidedMissile or CrewWeapon.SeekingMissile,
            HasMortar = weapon == CrewWeapon.Mortar,
            SteersDrones = weapon == CrewWeapon.AttackDrones,
            MissileFlies = weapon == CrewWeapon.GuidedMissile && SteersNow(entities, entity),
            Care = entities.TryGetComponent(entity, out MedicState medic) ? medic.Phase : MedicPhase.None,
            Work = WorkOf(entities, entity),
            Ropes = _slides.TryGetValue(entity, out var slide) ? new(slide.Middle, slide.Yaw, slide.Meters, (float)seconds - slide.Start) : null,
            // Observers lie down behind their telescope like a crew behind its weapon.
            WeaponIsDown = entities.TryGetComponent(entity, out WeaponSetupState setup) && setup.Status != WeaponSetupStatus.Packed ||
                entities.HasComponent<SeekerLock>(entity) && hasTarget ||
                entities.TryGetComponent(entity, out ObservationPost post) && post.Still ||
                entities.TryGetComponent(entity, out StrikeLauncher drones) && drones.InAir > 0,
            AimsAtArmor = hasTarget &&
                entities.TryGetComponent(aim.Target, out Targetable target) && target.Class != TargetClass.Infantry,
            Sunk = feature.IsWreck ? _fallen.SunkOf(entity, seconds) ?? 0 : 0
        };
    }

    private readonly Dictionary<EntityId, (Vector2 Middle, float Yaw, float Meters, float Start)> _slides = [];
    private readonly HashSet<EntityId> _ropeRiders = [];
    private readonly Dictionary<EntityId, ulong> _flaresSeen = [];
    private const float RopeMetersPerTick = 1;

    /// <summary>The length of the ropes below a helicopter. They fall down when the squads begin to leave it.</summary>
    private float RopesOf(EntityRegistry entities, EntityId entity) =>
        _extraction is not null && entities.TryGetComponent(entity, out UnloadOrder order) && order.Ropes && entities.TryGetComponent(entity, out WorldTransform place) &&
        entities.TryGetComponent(entity, out LiftOrder lift) && _extraction.Scenario.Terrain.TrySampleHeight(place.Position.X, place.Position.Z, out float ground)
            ? Math.Clamp(place.Position.Y + RopeSlide.DoorMeters - ground, 0, ((long)_vfxTick.GetValueOrDefault() - (long)lift.Since.Value + 1) * RopeMetersPerTick) : 0;

    /// <summary>Finds the squads that have just left a helicopter on its ropes, and the flares that aircraft release.</summary>
    private void CaptureLifts(EntityRegistry entities, SimulationTick tick, double tickSeconds)
    {
        foreach ((EntityId squad, var slide) in _slides)
            if (!entities.IsAlive(squad) || tick.Value * tickSeconds - slide.Start > RopeSlide.LongestSeconds) _slides.Remove(squad);
        foreach (EntityId squad in _ropeRiders)
        {
            if (!entities.IsAlive(squad) || entities.HasComponent<Passenger>(squad) || _extraction is null || !entities.TryGetComponent(squad, out WorldTransform there)) continue;
            // It stands below the helicopter that it has left.
            EntityId from = default; float nearest = float.MaxValue;
            foreach (EntityId unit in entities.Query<AirLifter, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
                if (Vector3.DistanceSquared(entities.GetComponent<WorldTransform>(unit).Position, there.Position) is var away && away < nearest) (from, nearest) = (unit, away);
            if (!from.IsValid) continue;
            WorldTransform above = entities.GetComponent<WorldTransform>(from);
            _slides[squad] = (new(above.Position.X, above.Position.Z), SquadMovement.YawOf(above.Rotation),
                MathF.Max(0, above.Position.Y + RopeSlide.DoorMeters - there.Position.Y), (float)(tick.Value * tickSeconds));
        }

        _ropeRiders.Clear();
        if (entities.GetComponentCount<UnloadOrder>() > 0 && entities.GetComponentCount<AirLifter>() > 0)
            foreach (EntityId squad in entities.Query<Passenger>())
                if (entities.TryGetComponent(entities.GetComponent<Passenger>(squad).Vehicle, out UnloadOrder order) && order.Ropes) _ropeRiders.Add(squad);

        foreach (EntityId unit in entities.Query<FlareLauncher, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            ulong last = entities.GetComponent<FlareLauncher>(unit).LastUseTick.Value;
            if (last == 0 || _flaresSeen.GetValueOrDefault(unit) == last) continue;
            _flaresSeen[unit] = last;
            WorldTransform place = entities.GetComponent<WorldTransform>(unit);
            if (tick.Value > last + FlareLauncher.BurnTicks || !IsVisibleToViewer(entities, unit)) continue;
            SpawnAt(VfxEffectKind.Flares, place.Position - Vector3.UnitY, tick);
        }
    }

    private static (Vector2 Low, Vector2 High)? WorkOf(EntityRegistry entities, EntityId entity)
    {
        EntityId place = entities.TryGetComponent(entity, out FieldWorkOrder order) && order is { Working: true, Unpaid: false } ? order.Target
            : entities.TryGetComponent(entity, out ClearObstacleOrder clearing) && clearing.Working ? clearing.Target : default;
        if (!place.IsValid || !entities.IsAlive(place) || !entities.TryGetComponent(place, out SpatialPresence presence) || !entities.TryGetComponent(place, out WorldTransform pose)) return null;
        AxisAlignedBounds bounds = presence.CreateEntry(place, pose).Bounds;
        return (new(bounds.Minimum.X, bounds.Minimum.Z), new(bounds.Maximum.X, bounds.Maximum.Z));
    }

    private static bool SteersNow(EntityRegistry entities, EntityId shooter)
    {
        foreach (EntityId projectile in entities.Query<GuidedMissile, ProjectileState>())
            if (entities.GetComponent<ProjectileState>(projectile).Source == shooter && entities.GetComponent<GuidedMissile>(projectile).Loss == MissileLoss.None) return true;
        return false;
    }

    private SquadPost[]? FindPosts(EntityRegistry entities, EntityId entity)
    {
        if (_extraction is null || !entities.TryGetComponent(entity, out Garrison garrison) || !entities.TryGetComponent(entity, out WorldTransform place) ||
            !_extraction.Scenario.Services.Garrisons.TryDescribe(entities, garrison.Place, out Stronghold home)) return null;
        if (!_posts.TryGetValue((garrison.Place, garrison.Slot), out SquadPost[]? posts))
        {
            HouseWindows? windows = null; float scale = 1;
            if (garrison.Place.IsHouse)
            {
                SettlementObject house = _extraction.Scenario.Battlefield.Settlement.Objects[garrison.Place.House];
                (windows, scale) = (HouseWindows.Of(SettlementCatalog.Models[house.Model].Name), house.ScalePermille * .001f);
            }
            if (_posts.Count >= MaximumKnownPosts) _posts.Clear();
            _posts.Add((garrison.Place, garrison.Slot), posts = SquadPosts.Of(windows, scale, home,
                // Attackers begin on the ground floor.
                garrison.Slot < home.Capacity ? garrison.Slot : home.Storeys - 1, place.Position));
        }
        bool aims = entities.TryGetComponent(entity, out WeaponState weapon) && weapon.Target.IsValid && IsVisibleToViewer(entities, weapon.Target) ||
            TryReadGroundAim(entities, entity, out _, out _);
        return SquadPosts.Choose(posts, place.Position, aims ? SquadMovement.YawOf(place.Rotation) + ResolveAimYaw(entities, entity) : null);
    }

    private Vehicles.VehicleInput ResolveVehicle(EntityRegistry entities, EntityId entity, UnitFeaturePresentationMetadata feature)
    {
        if (_extraction is null || !Vehicles.VehicleTraits.TryGet(feature.Unit, out Vehicles.VehicleTraits traits) ||
            !entities.TryGetComponent(entity, out WorldTransform place)) return default;
        _vehicleGround ??= new(_extraction.Scenario.Terrain, GroundMarks, _surroundings);
        bool aims = entities.TryGetComponent(entity, out WeaponState weapon) && weapon.Target.IsValid && IsVisibleToViewer(entities, weapon.Target) ||
            TryReadGroundAim(entities, entity, out _, out _);
        return new(_vehicleGround, traits, Vector3.Abs(place.Scale), feature.AimYawRadians, feature.IsWreck,
            traits.HasSpade && (aims || _mechanicalShots.Contains(entity)) || entities.TryGetComponent(entity, out TroopCarrier carrier) && carrier.RampOpen, aims || _infantryHits.ContainsKey(entity),
            entities.TryGetComponent(entity, out MissileRack rack) ? rack.Ready + Math.Min(.99f, MissileCarrierSystem.LoadedShare(entities, _extraction.Scenario.Services.Weapons, entity, _extraction.Scenario.Simulation.CurrentTick)) : 0);
    }

    private Vehicles.AircraftInput ResolveAircraft(EntityRegistry entities, EntityId entity, UnitFeaturePresentationMetadata feature, out EntityId source)
    {
        source = default;
        if (_extraction is null || !Vehicles.AircraftTraits.TryGet(feature.Unit, out Vehicles.AircraftTraits traits) ||
            !entities.TryGetComponent(entity, out WorldTransform place)) return default;
        _vehicleGround ??= new(_extraction.Scenario.Terrain, _groundMarks, _surroundings);
        if (feature.IsWreck && entities.TryGetComponent(entity, out UnitWreckPresentationIdentity wreck)) source = wreck.SourceEntity;
        // On a pad the engine runs on while the crew takes on fuel. Next to the pads it is off.
        return new(_vehicleGround, traits, Vector3.Abs(place.Scale), feature.IsFalling ? Vehicles.AircraftCondition.Falling
            : feature.IsWreck ? Vehicles.AircraftCondition.Wreck : feature.DamageState == UnitPresentationDamageState.Critical ? Vehicles.AircraftCondition.Shaky : Vehicles.AircraftCondition.Sound,
            feature.IsAirborne, entities.TryGetComponent(entity, out Helicopter helicopter) && helicopter.Step is HelicopterStep.Service or HelicopterStep.Ready or HelicopterStep.Lifting)
        {
            IsLanding = entities.TryGetComponent(entity, out Aircraft aircraft) && aircraft.Step == AircraftStep.Landing,
            Stores = entities.TryGetComponent(entity, out AircraftPayload payload) ? Vehicles.AircraftStores.Of(payload) : entities.TryGetComponent(entity, out AirFighter fighter) ? Vehicles.AircraftStores.OfFighter(fighter) : 0
        };
    }

    private InfantryPosture ResolvePosture(EntityRegistry entities, EntityId entity)
    {
        if (entities.TryGetComponent(entity, out SuppressionState suppression) && suppression.Level != SuppressionLevel.Normal)
            return suppression.Level == SuppressionLevel.Pinned ? InfantryPosture.Pinned : InfantryPosture.Suppressed;
        if (_cover is null || !entities.TryGetComponent(entity, out WorldTransform transform)) return InfantryPosture.Standing;
        // A squad that only walks past a wall stays on its feet.
        bool rests = !entities.TryGetComponent(entity, out GroundMovementState motion) || motion.Velocity.LengthSquared() < .04f;
        InfantryProtection protection = rests ? _cover.ProtectionAt(transform.Position) : _cover.ProtectionAllAround(transform.Position);
        return protection.DamageMultiplier < 1 ? InfantryPosture.Cover : InfantryPosture.Standing;
    }

    private void CaptureWorldAudioEntity(EntityRegistry entities, EntityId entity, Vector3 position,
        in SelectablePresentationMetadata selectable, in UnitFeaturePresentationMetadata unit,
        in BuildingFeaturePresentationMetadata building)
    {
        if (_extraction is null || _worldAudio is null || selectable.Owner != _extraction.Player || !unit.IsSpecified && !building.IsSpecified) return;
        bool working = entities.TryGetComponent(entity, out ResourceExtractor extractor) && extractor.State == ResourceExtractorState.Extracting ||
            entities.TryGetComponent(entity, out ProductionFacility processing) && processing.Status == ProductionStatus.Running ||
            entities.TryGetComponent(entity, out UnitProductionFacility factory) && factory.Status == UnitProductionStatus.Running;
        _worldAudio.ObserveEntity(new(entity, position, unit, building, true, working,
            entities.TryGetComponent(entity, out CargoTransportRuntimeState cargo) ? cargo.Lifecycle : default,
            entities.TryGetComponent(entity, out UnitSupplyState supply) ? supply : null,
            entities.TryGetComponent(entity, out HealthState health) ? health.Fraction : null,
            entities.TryGetComponent(entity, out GroundMovementState movement) ?
                float.IsFinite(movement.Velocity.LengthSquared()) && movement.Velocity.LengthSquared() > .0025f : null,
            entities.TryGetComponent(entity, out Aircraft aircraft) ? aircraft.Step == AircraftStep.Away ? RotorSound.Silent : unit.IsAirborne || aircraft.Step == AircraftStep.TakeOff ? RotorSound.Flying
                : aircraft.Step is AircraftStep.TaxiIn or AircraftStep.TaxiOut or AircraftStep.Landing ? RotorSound.Idle : RotorSound.Silent
                : !entities.TryGetComponent(entity, out Helicopter helicopter) ? null : unit.IsAirborne ? RotorSound.Flying
                : helicopter.Step is HelicopterStep.Service or HelicopterStep.Ready or HelicopterStep.Lifting ? RotorSound.Idle : RotorSound.Silent));
    }

    bool IWorldAudioVisibility.Allows(EntityId entity, Vector3 position) =>
        _extraction is not null && _decalEntities is not null &&
        (IsOwnedAudioEntity(_decalEntities, entity) || IsPositionVisible(position));

    private bool IsOwnedAudioEntity(EntityRegistry entities, EntityId entity) => _extraction is not null &&
        entity.IsValid && entities.TryGetComponent(entity, out ControllableEntity control) && control.Owner == _extraction.Player;

    private void CaptureWorldAudioCombat(in CombatEvent item, in CombatPresentationFacts observed)
    {
        if (_extraction is null) return;
        // Twenty shells a second would fill the sound queue. A few of them sound like the whole burst.
        if (DirectorateContent.WeaponIds.IsFlak(item.Weapon) && item.Tick.Value % 4 != 0) return;
        if (item.Type == CombatEventType.ShotFired)
        {
            if (VfxPresentationCatalog.IsThrown(item.Weapon) || !observed.SourceAudioKnown && !observed.PositionVisible) return;
            _worldAudio?.ObserveCombat(VfxPresentationCatalog.ResolveCombatEvent(item), observed.SourceAudioKnown ? item.Source : default,
                observed.SourceAudioKnown ? observed.SourceTransform.Position : item.Position, item.Tick);
        }
        else if (item.Type == CombatEventType.Impact)
        {
            if (!observed.PositionVisible) return;
            bool knownTarget = observed.TargetAudioKnown;
            TargetClass? targetClass = knownTarget ? observed.TargetClass : null;
            var kind = VfxPresentationCatalog.ResolveCombatEvent(item, targetClass);
            _worldAudio?.ObserveCombat(kind, knownTarget ? item.Target : default, item.Position, item.Tick);
        }
    }

    private void CaptureShotVfx(
        List<CombatEvent> events,
        List<CombatPresentationFacts> facts,
        int eventIndex,
        in CombatEvent combatEvent)
    {
        VfxEffectKind muzzle =
            VfxPresentationCatalog.ResolveCombatEvent(
                combatEvent);
        if (muzzle == VfxEffectKind.None) return;
        CombatPresentationFacts observed = facts[eventIndex];
        WorldTransform sourceTransform = observed.SourceTransform;
        // The shot leaves the barrel of the first soldier, wherever he is.
        Vector3 muzzlePosition = observed.SourceVisible ? _mechanicalHistory.MoveMuzzle(combatEvent.Source, sourceTransform.Position, observed.MuzzlePosition) : observed.MuzzlePosition;

        VfxPresentationDefinition muzzleDefinition =
            VfxPresentationCatalog.Get(
                muzzle);

        // Whoever fires on the move takes the flash and the cartridge along. Only a visible source tells its speed.
        Vector3 speed = observed.SourceVisible ? _mechanicalHistory.Velocity(combatEvent.Source, sourceTransform.Position) : Vector3.Zero;
        _vfxPool.TrySpawn(
            muzzle,
            new RenderTransform(
                muzzlePosition,
                observed.MuzzleRotation,
                muzzleDefinition.BaseScale),
            combatEvent.Tick, sourceVelocity: speed);

        if (observed.SourceVisible && !VfxPresentationCatalog.IsMissile(combatEvent.Weapon) && combatEvent.Weapon != DirectorateContent.WeaponIds.Mortar)
        {
            var casing = VfxPresentationCatalog.Get(VfxEffectKind.EjectedCasing);
            _vfxPool.TrySpawn(casing.Kind, new(muzzlePosition, sourceTransform.Rotation, casing.BaseScale), combatEvent.Tick, sourceVelocity: speed);
        }

        if (VfxPresentationCatalog.IsCannon(combatEvent.Weapon) ||
            combatEvent.Weapon ==
                DirectorateContent.WeaponIds.MobileArtillery ||
            VfxPresentationCatalog.IsMissile(combatEvent.Weapon) || combatEvent.Weapon == DirectorateContent.WeaponIds.Mortar)
        {
            VfxPresentationDefinition dustDefinition =
                VfxPresentationCatalog.Get(
                    VfxEffectKind.PersistentDust);
            Vector3 firingGround = sourceTransform.Position;
            if (_extraction is not null && _extraction.Scenario.Terrain.TrySampleHeight(firingGround.X, firingGround.Z, out float groundHeight))
                firingGround.Y = groundHeight;
            // From high up it stirs up nothing.
            if (sourceTransform.Position.Y - firingGround.Y < MostDustMeters) _vfxPool.TrySpawn(
                VfxEffectKind.PersistentDust,
                new RenderTransform(
                    firingGround,
                    Quaternion.Identity,
                    dustDefinition.BaseScale),
                combatEvent.Tick);
        }

        if (_extraction is null ||
            !_extraction.Scenario.Services.Weapons.TryGet(
                combatEvent.Weapon,
                out WeaponDefinition? weapon) ||
            weapon is null ||
            weapon.DeliveryModel !=
                WeaponDeliveryModel.Hitscan)
        {
            return;
        }

        for (int index = eventIndex + 1;
             index < events.Count;
             index++)
        {
            CombatEvent candidate =
                events[index];

            if (candidate.Type !=
                    CombatEventType.Impact ||
                candidate.Source !=
                    combatEvent.Source ||
                // A shot past something in the air has no target.
                candidate.Target.IsValid && candidate.Target != combatEvent.Target ||
                candidate.Weapon !=
                    combatEvent.Weapon || candidate.Tick != combatEvent.Tick ||
                !facts[index].Visible || !facts[index].PositionVisible)
            {
                continue;
            }

            // Only own bursts count as seen where the ground is not in sight.
            QueueWeaponTracer(combatEvent.Weapon, muzzlePosition, candidate.Position, combatEvent.Tick, isKnown: !IsPositionVisible(candidate.Position));
            break;
        }
    }

    private const float AirburstMeters = 12, MostDustMeters = 15;

    /// <summary>A bomb of half a ton throws up more than the shell of a gun.</summary>
    private static float ExplosionScale(WeaponId weapon) => weapon == DirectorateContent.WeaponIds.Bomb ? 1.9f : weapon == DirectorateContent.WeaponIds.AircraftRocket ? 1.35f : 1;

    private bool IsAirburst(in CombatEvent item) => DirectorateContent.WeaponIds.IsFlak(item.Weapon) && _extraction is not null &&
        _extraction.Scenario.Terrain.TrySampleHeight(item.Position.X, item.Position.Z, out float below) &&
        item.Position.Y > below + AirburstMeters;

    private void CaptureImpactVfx(
        in CombatEvent combatEvent, in CombatPresentationFacts observed)
    {
        if (IsAirburst(combatEvent))
        {
            // One puff for every few shells keeps the sky readable.
            if (combatEvent.Tick.Value % 3 == 0)
                _vfxPool.TrySpawn(VfxEffectKind.ExplosionAirburst, new(combatEvent.Position, Quaternion.Identity,
                    VfxPresentationCatalog.Get(VfxEffectKind.ExplosionAirburst).BaseScale), combatEvent.Tick, isKnown: observed.PositionVisible);
            return;
        }

        // A miss in the air hits nothing.
        if (!combatEvent.Target.IsValid && _extraction is not null &&
            _extraction.Scenario.Terrain.TrySampleHeight(combatEvent.Position.X, combatEvent.Position.Z, out float ground) &&
            combatEvent.Position.Y > ground + AirMovement.MinimumClearanceMeters * .5f) return;

        VfxEffectKind impact = ImpactSurfaces.Effect(observed.ImpactSurface);

        QueueImpactDecal(combatEvent, observed);
        SpawnAt(
            impact,
            combatEvent.Position,
            combatEvent.Tick);

        VfxEffectKind? explosion =
            VfxPresentationCatalog.ResolveImpactExplosion(
                combatEvent.Weapon);

        if (explosion.HasValue)
        {
            SpawnAt(
                explosion.Value,
                combatEvent.Position,
                combatEvent.Tick,
                ExplosionScale(combatEvent.Weapon));
        }
    }

    private ImpactSurface ResolveImpactSurface(EntityRegistry entities, EntityId target, Vector3 position, TargetClass? knownClass, PresentationSight? sight = null)
    {
        if (IsVisibleToViewer(entities, target, sight))
        {
            string? material = entities.TryGetComponent(target, out WorldPresentationIdentity world) &&
                WorldPresentationCatalog.TryGet(world.Visual, out var model) ? model.MaterialAssetId : null;
            if (ImpactSurfaces.FromKnownTarget(knownClass, material) is { } known) return known;
        }
        Vector3 normal = Vector3.UnitY;
        if (_impactSettlement?.At(position) is { } settlement)
            return settlement;
        if (_extraction is not null && _extraction.Scenario.Terrain.TrySampleNormal(position.X, position.Z, out var sampled)) normal = sampled;
        return ImpactSurfaces.FromTerrain(_impactTerrain, position, normal);
    }

    /// <summary>The mesh is as thin as a bullet. Tracers of flak have to be seen from the height of the camera.</summary>
    private const float FlakTracerWidth = 64;

    /// <summary>A grenade is as small as a fist. It is drawn a little larger, so that the player sees where it goes.</summary>
    private const float GrenadeScale = .4f, SmallBombScale = .5f;

    private void QueueWeaponTracer(WeaponId weapon, Vector3 start, Vector3 end, SimulationTick tick, bool isKnown = false)
    {
        Vector3 delta = end - start;
        float distance = delta.Length();
        if (!float.IsFinite(distance) || distance <= .001f) return;
        bool flak = DirectorateContent.WeaponIds.IsFlak(weapon), machineGun = flak || weapon == DirectorateContent.WeaponIds.ScoutAutocannon || weapon == DirectorateContent.WeaponIds.InfantryAutocannon ||
            weapon == DirectorateContent.WeaponIds.MachineGun || weapon == DirectorateContent.WeaponIds.PatrolMachineGun || weapon == DirectorateContent.WeaponIds.HeavyMachineGun || weapon == DirectorateContent.WeaponIds.TurretMachineGun || weapon == DirectorateContent.WeaponIds.DoorGuns || weapon == DirectorateContent.WeaponIds.NoseGun || weapon == DirectorateContent.WeaponIds.AircraftCannon || weapon == DirectorateContent.WeaponIds.FighterGun;
        float spacing = MathF.Max(flak ? 16 : machineGun ? 8 : 14, distance / (flak ? 8 : 16));
        float streak = flak ? 7 : machineGun ? 3 : 4.5f;
        // The streams of two fast guns never stop, so their streaks move on from shot to shot.
        float ahead = flak ? spacing * (tick.Value % 4) * .25f : 0;
        Vector3 direction = delta / distance;
        VfxEffectKind kind = VfxPresentationCatalog.ResolveProjectile(weapon);
        for (int i = 0; i < 16 && i * spacing + ahead < distance; i++)
        {
            float offset = i * spacing + ahead;
            QueueBeamVfx(kind, start + direction * offset, start + direction * MathF.Min(distance, offset + streak), tick, flak ? FlakTracerWidth : 1, isKnown);
        }
    }

    private void AdoptExistingWrecks(EntityRegistry entities)
    {
        foreach (EntityId entity in entities.Query<UnitWreckPresentationIdentity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            _seenWrecks.TryAdd(entity, entities.GetComponent<UnitWreckPresentationIdentity>(entity).DestroyedTick);
        foreach (EntityId entity in entities.Query<BuildingWreckPresentationIdentity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            _seenWrecks.TryAdd(entity, entities.GetComponent<BuildingWreckPresentationIdentity>(entity).DestroyedTick);
    }

    // The fight itself stays behind the walls. Grenades and shots flash out of the windows.
    private void CaptureCloseCombatVfx(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        _foughtOver.Clear();
        foreach (EntityId entity in entities.Query<CloseCombat>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!IsVisibleToViewer(entities, entity) || !entities.TryGetComponent(entity, out Garrison garrison)) continue;
            _foughtOver.Add(garrison.Place);
            CloseCombat fight = entities.GetComponent<CloseCombat>(entity);
            uint chance = Hash((uint)entity.Index, (uint)context.Tick.Value);
            bool grenade = _closeCombats.Add(garrison.Place) || fight.Attacks && chance % 90 == 0;
            if (!grenade && chance % 5 != 0) continue;
            SquadPost[] posts = [.. (FindPosts(entities, entity) ?? []).Where(static post => post.Number != 0)];
            if (posts.Length == 0) continue;
            SquadPost post = posts[Hash(chance, 7) % (uint)posts.Length];
            Vector3 window = post.Feet + new Vector3(post.Out.X, 0, post.Out.Y) * WindowDepth + Vector3.UnitY * RifleHeight;
            VfxEffectKind kind = grenade ? VfxEffectKind.ExplosionSmall : VfxEffectKind.MuzzleInfantry;
            VfxPresentationDefinition definition = VfxPresentationCatalog.Get(kind);
            _vfxPool.TrySpawn(kind, new(window, Quaternion.CreateFromAxisAngle(Vector3.UnitY, post.Look), definition.BaseScale), context.Tick);
            _worldAudio?.ObserveCombat(kind, entity, window, context.Tick);
        }
        _closeCombats.IntersectWith(_foughtOver);

        static uint Hash(uint a, uint b)
        {
            uint mixed = (a * 0x9E3779B1u) ^ (b * 0x85EBCA77u);
            mixed = (mixed ^ (mixed >> 15)) * 0x2C1B3C6Du;
            return mixed ^ (mixed >> 13);
        }
    }

    private void CaptureNewWreckVfx(
        SimulationContext context)
    {
        EntityRegistry entities =
            context.Entities;

        foreach (EntityId entity in
                 entities.Query<
                     UnitWreckPresentationIdentity,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            // It burns and bursts where it comes down.
            if (entities.HasComponent<FallingWreck>(entity)) continue;
            if (!_seenWrecks.TryAdd(
                    entity, context.Tick.Value) ||
                !IsVisibleToViewer(
                    entities,
                    entity))
            {
                continue;
            }

            UnitWreckPresentationIdentity wreck =
                entities.GetComponent<UnitWreckPresentationIdentity>(
                    entity);
            WorldTransform transform =
                entities.GetComponent<WorldTransform>(
                    entity);

            bool infantry = UnitRoles.IsInfantry(wreck.UnitId);

            if (infantry)
            {
                SpawnAt(
                    VfxEffectKind.DestructionDebris,
                    transform.Position,
                    context.Tick);
                SpawnAt(
                    VfxEffectKind.PersistentDust,
                    transform.Position,
                    context.Tick);
                continue;
            }

            if (IsPositionVisible(transform.Position))
            {
                _worldAudio?.ObserveCombat(VfxEffectKind.ExplosionVehicle, entity, transform.Position, context.Tick);
                MarkGround(GroundMarkKind.Burnt, transform.Position, 6.5f, .9f);
            }

            SpawnAt(
                VfxEffectKind.ExplosionVehicle,
                transform.Position,
                context.Tick);
            SpawnAt(
                VfxEffectKind.DestructionVehicleBurst,
                transform.Position,
                context.Tick);
            SpawnAt(
                VfxEffectKind.DestructionDebris,
                transform.Position,
                context.Tick);
            SpawnAt(
                VfxEffectKind.DestructionSparkEmission,
                transform.Position,
                context.Tick);
            SpawnAt(
                VfxEffectKind.DestructionDustCloud,
                transform.Position,
                context.Tick);
        }

        foreach (EntityId entity in
                 entities.Query<
                     BuildingWreckPresentationIdentity,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            if (!_seenWrecks.TryAdd(
                    entity, context.Tick.Value) ||
                !IsVisibleToViewer(
                    entities,
                    entity))
            {
                continue;
            }

            WorldTransform transform =
                entities.GetComponent<WorldTransform>(
                    entity);

            float size = MathF.Max(MathF.Abs(transform.Scale.X), MathF.Abs(transform.Scale.Z));
            if (IsPositionVisible(transform.Position))
            {
                // A small depot must not sound like a vehicle factory.
                _worldAudio?.ObserveCombat(size < 15 ? VfxEffectKind.ExplosionVehicle : VfxEffectKind.ExplosionBuilding, entity, transform.Position, context.Tick);
                MarkGround(GroundMarkKind.Burnt, transform.Position,
                    MathF.Max(6, size * .85f), .9f);
            }
            StartCollapse(entity, entities.GetComponent<BuildingWreckPresentationIdentity>(entity).BuildingId, transform, context.Tick);

            float effectScale = Math.Clamp(size / 16, 1, ParticleEffectDefinitions.MaximumScale);
            SpawnAt(
                VfxEffectKind.ExplosionBuilding,
                transform.Position,
                context.Tick, effectScale);
            SpawnAt(
                VfxEffectKind.DestructionBuildingBurst,
                transform.Position,
                context.Tick, effectScale);
            SpawnAt(
                VfxEffectKind.DestructionDebris,
                transform.Position,
                context.Tick, effectScale);
            SpawnAt(
                VfxEffectKind.DestructionDustCloud,
                transform.Position,
                context.Tick, effectScale);
            SpawnAt(
                VfxEffectKind.DestructionSparkEmission,
                transform.Position,
                context.Tick);
        }
    }

    private void StartCollapse(EntityId wreck, BuildingId building, in WorldTransform transform, SimulationTick tick)
    {
        if (_collapses.Count == BuildingCollapse.MaximumActive) return;
        // A wreck without a building that was just visible comes from a save or from terrain that is seen again.
        // The last list still shows the building as the viewer saw it.
        foreach (ref readonly InstanceCore core in _instances.Last.Cores)
        {
            BuildingFeaturePresentationMetadata feature = core.Features.Building;
            if (feature.Building != building || !feature.IsSpecified || feature.IsDestroyed || feature.IsConstruction ||
                Vector3.DistanceSquared(core.Transform.Position, transform.Position) > .01f) continue;
            RenderInstance standing = core.ToInstance(_instances.Last.ClockSeconds);
            // Indices are never reused within a session, so interpolation cannot mix two collapses.
            _collapses.Add(new(standing, wreck, tick.Value, _collapseIdentity++));
            return;
        }
    }

    private void AdvanceCollapses(EntityRegistry entities, SimulationTick tick)
    {
        for (int i = _collapses.Count - 1; i >= 0; i--)
        {
            ActiveCollapse collapse = _collapses[i];
            float duration = BuildingCollapse.DurationSeconds(collapse.Standing.Transform);
            ulong age = tick.Value - collapse.Start, ticks = (ulong)MathF.Ceiling(duration * 20);
            // Sight that returns later shows the wreck, not the rest of the fall.
            if (!entities.IsAlive(collapse.Wreck) || !IsVisibleToViewer(entities, collapse.Wreck))
            {
                _collapses.RemoveAt(i);
                continue;
            }
            int bursts = BuildingCollapse.DustBursts(collapse.Standing.Transform);
            ulong step = Math.Max(1, ticks / (ulong)bursts);
            // Bursts of ticks without a picture of their own come now.
            for (int burst = 0; burst < bursts && (ulong)burst * step <= age; burst++)
                if (_dustTick is not { } last || collapse.Start + (ulong)burst * step > last)
                    SpawnAt(VfxEffectKind.DestructionDustCloud, BuildingCollapse.DustPoint(collapse.Standing.Transform, burst), tick);
            // The end can lie in a tick without a picture, so its bursts come first.
            if (age >= ticks) _collapses.RemoveAt(i);
        }
        _dustTick = tick.Value;
    }

    private static RenderInstance CaptureCollapse(in ActiveCollapse collapse, SimulationTick tick, TimeSpan tickDuration)
    {
        RenderInstance standing = collapse.Standing;
        float progress = (float)((tick.Value - collapse.Start) * tickDuration.TotalSeconds) / BuildingCollapse.DurationSeconds(standing.Transform);
        uint identity = 0xD800_0000u + collapse.Identity % 0x0100_0000u;
        return standing with
        {
            Entity = new EntityId(identity, 1),
            Transform = BuildingCollapse.Evaluate(standing.BuildingFeature.Building, standing.Transform, progress),
            DebugIdentity = identity,
            Selectable = SelectablePresentationMetadata.None,
            BuildingFeature = standing.BuildingFeature with { IsCollapsing = true },
            MechanicalPose = default
        };
    }

    private readonly record struct ActiveCollapse(RenderInstance Standing, EntityId Wreck, ulong Start, uint Identity);
    private uint _collapseIdentity;
    private ulong? _dustTick;
    private readonly Dictionary<EntityId, (Vector3 Position, ulong Tick)> _projectileTrailPositions = new();
    private readonly HashSet<EntityId> _visibleTrailProjectiles = new();
    private readonly List<EntityId> _retiredTrailProjectiles = new();

    private void QueueProjectileVfx(
        SimulationContext context)
    {
        EntityRegistry entities =
            context.Entities;
        _visibleTrailProjectiles.Clear();
        foreach (EntityId entity in
                 entities.Query<
                     ProjectileState,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            ProjectileState projectile =
                entities.GetComponent<ProjectileState>(
                    entity);
            WorldTransform transform =
                entities.GetComponent<WorldTransform>(
                    entity);

            if (!IsPositionVisible(
                    transform.Position))
            {
                continue;
            }

            VfxEffectKind kind =
                VfxPresentationCatalog.ResolveProjectile(
                    projectile.Weapon);
            VfxPresentationDefinition definition =
                VfxPresentationCatalog.Get(
                    kind);
            Quaternion rotation =
                CreateDirectionRotation(
                    projectile.Velocity);
            QueueProjectileTrail(entity, VfxPresentationCatalog.IsMissile(projectile.Weapon) ? VfxEffectKind.MissileTrail :
                kind is VfxEffectKind.ProjectileArtilleryShell or VfxEffectKind.ProjectileGenericExplosive ? VfxEffectKind.ProjectileSmokeTrail : null, transform.Position, context.Tick);

            QueueVfx(
                new QueuedVfxInstance(
                    kind,
                    new RenderTransform(
                        transform.Position,
                        rotation,
                        definition.BaseScale), ((ulong)entity.Generation << 32) | entity.Index, entity.Generation, true));
        }

        foreach (EntityId entity in
                 entities.Query<
                     IndirectFireProjectileState,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            IndirectFireProjectileState projectile =
                entities.GetComponent<IndirectFireProjectileState>(
                    entity);
            WorldTransform transform =
                entities.GetComponent<WorldTransform>(
                    entity);

            if (!IsPositionVisible(
                    transform.Position))
            {
                continue;
            }

            VfxEffectKind kind =
                VfxPresentationCatalog.ResolveProjectile(
                    projectile.Weapon);
            VfxPresentationDefinition definition =
                VfxPresentationCatalog.Get(
                    kind);
            Vector3 direction =
                projectile.TargetPosition -
                transform.Position;
            QueueProjectileTrail(entity, VfxPresentationCatalog.IsMissile(projectile.Weapon) ? VfxEffectKind.MissileTrail :
                kind is VfxEffectKind.ProjectileArtilleryShell or VfxEffectKind.ProjectileGenericExplosive ? VfxEffectKind.ProjectileSmokeTrail : null, transform.Position, context.Tick);

            QueueVfx(
                new QueuedVfxInstance(
                    kind,
                    new RenderTransform(
                        transform.Position,
                        CreateDirectionRotation(
                            direction),
                        definition.BaseScale * (VfxPresentationCatalog.IsThrown(projectile.Weapon) ? GrenadeScale : projectile.Weapon == DirectorateContent.WeaponIds.SmallBomb ? SmallBombScale : 1)), ((ulong)entity.Generation << 32) | entity.Index, entity.Generation, true));
        }
        _retiredTrailProjectiles.Clear();
        foreach (EntityId entity in _projectileTrailPositions.Keys)
            if (!_visibleTrailProjectiles.Contains(entity)) _retiredTrailProjectiles.Add(entity);
        foreach (EntityId entity in _retiredTrailProjectiles) _projectileTrailPositions.Remove(entity);
    }

    private void QueueProjectileTrail(EntityId entity, VfxEffectKind? trail, Vector3 position, SimulationTick tick)
    {
        if (trail is not { } kind) return;
        if (_projectileTrailPositions.Count >= MaximumSnapshotEffects && !_projectileTrailPositions.ContainsKey(entity)) return;
        _visibleTrailProjectiles.Add(entity);
        if (_projectileTrailPositions.TryGetValue(entity, out var previous) && previous.Tick + 1 == tick.Value &&
            Vector3.DistanceSquared(previous.Position, position) is > .0001f and <= 4096 && IsPositionVisible(previous.Position))
            QueueBeamVfx(kind, previous.Position, position, tick);
        _projectileTrailPositions[entity] = (position, tick.Value);
    }

    // The drawn cloud takes its place and size from the simulation, so it shows exactly what blocks the sight.
    private void QueueSmokeScreens(EntityRegistry entities, SimulationTick tick)
    {
        foreach (EntityId entity in entities.Query<SmokeCloud>(QueryIterationOrder.StableByEntityIndex))
        {
            SmokeCloud cloud = entities.GetComponent<SmokeCloud>(entity);
            float radius = cloud.RadiusAt(tick);
            if (radius <= 0 || !IsPositionVisible(cloud.Center)) continue;
            Vector3 position = cloud.Center;
            if (_extraction is not null && _extraction.Scenario.Terrain.TrySampleHeight(position.X, position.Z, out float height)) position.Y = height;
            QueueVfx(new QueuedVfxInstance(VfxEffectKind.SmokeScreen, new RenderTransform(position, Quaternion.Identity, new Vector3(radius)),
                ((ulong)entity.Generation << 32) | entity.Index, entity.Generation, true, cloud.CreatedAt.Value));
        }
    }

    private void QueuePooledVfx()
    {
        ReadOnlySpan<VfxPooledEffect> slots =
            _vfxPool.Slots;

        for (int index = 0;
             index < slots.Length;
             index++)
        {
            VfxPooledEffect effect =
                slots[index];

            if (!effect.Active || !effect.IsKnown && (!IsPositionVisible(effect.Transform.Position) ||
                effect.VisibilityStart is { } start && !IsPositionVisible(start) ||
                effect.VisibilityEnd is { } end && !IsPositionVisible(end)))
            {
                continue;
            }

            QueueVfx(
                new QueuedVfxInstance(
                    effect.Kind,
                    effect.Transform, 0x8000_0000_0000_0000UL | (uint)(index + 1), effect.Generation, false, effect.SpawnedAtTick.Value, effect.SourceVelocity));
        }
    }

    // Smoke of something that flies stays behind. A short trail keeps fast aircraft from pulling it apart.
    private static Vector3 TrailOf(EntityRegistry entities, EntityId entity)
    {
        const float LongestMetersPerSecond = 25;
        Vector3 velocity = entities.TryGetComponent(entity, out AirMovementState flight) && flight.IsAirborne ? flight.Velocity
            : entities.TryGetComponent(entity, out FallingWreck falling) ? falling.Velocity : Vector3.Zero;
        float speed = velocity.Length();
        return speed > LongestMetersPerSecond ? velocity * (-LongestMetersPerSecond / speed) : -velocity;
    }

    private void QueuePersistentStateVfx(
        EntityRegistry entities,
        EntityId entity,
        in WorldTransform transform,
        in UnitFeaturePresentationMetadata unit,
        in BuildingFeaturePresentationMetadata building,
        SimulationTick tick,
        Vector3 trail)
    {
        Vector3 anchor =
            transform.Position +
            Vector3.Transform(
                new Vector3(
                    0.0f,
                    MathF.Max(
                        0.6f,
                        MathF.Abs(
                            transform.Scale.Y) *
                        0.35f),
                    0.0f),
                transform.Rotation);

        if (unit.IsSpecified)
        {
            switch (unit.DamageState)
            {
                case UnitPresentationDamageState.Damaged:
                    QueueAt(
                        VfxEffectKind.PersistentLightSmoke,
                        anchor, entity, trail: trail);
                    break;

                case UnitPresentationDamageState.Critical:
                    QueueAt(
                        VfxEffectKind.PersistentHeavySmoke,
                        anchor, entity, trail: trail);
                    QueueAt(
                        VfxEffectKind.PersistentFire,
                        anchor, entity);
                    QueueAt(
                        VfxEffectKind.PersistentSparks,
                        anchor, entity);
                    break;

                case UnitPresentationDamageState.Wreck
                    when !UnitRoles.IsInfantry(unit.Unit):
                    QueueSmoldering(entities, VfxEffectKind.PersistentHeavySmoke, VfxEffectKind.PersistentFire, anchor, entity, tick, trail);
                    break;
            }
        }

        if (building.IsSpecified)
        {
            switch (building.State)
            {
                case BuildingPresentationState.Damaged:
                    QueueAt(
                        VfxEffectKind.PersistentLightSmoke,
                        anchor, entity);
                    break;

                case BuildingPresentationState.Critical:
                    QueueAt(
                        VfxEffectKind.PersistentHeavySmoke,
                        anchor, entity);
                    QueueAt(
                        VfxEffectKind.PersistentFire,
                        anchor, entity);
                    QueueAt(
                        VfxEffectKind.PersistentSparks,
                        anchor, entity);
                    break;

                case BuildingPresentationState.Destroyed:
                    QueueSmoldering(entities, VfxEffectKind.DestructionSmokePlume, VfxEffectKind.DestructionPersistentFire, anchor, entity, tick);
                    break;
            }
        }
    }

    private void QueueSmoldering(EntityRegistry entities, VfxEffectKind smoke, VfxEffectKind fire, Vector3 anchor, EntityId wreck, SimulationTick tick, Vector3 trail = default)
    {
        ulong age = WreckAge(entities, wreck, tick);
        if (age < WreckFireTicks) QueueAt(fire, anchor, wreck, tick.Value - age);
        if (age < WreckHeavySmokeTicks) QueueAt(smoke, anchor, wreck, trail: trail);
        else if (age < WreckLightSmokeTicks) QueueAt(VfxEffectKind.PersistentLightSmoke, anchor, wreck);
    }

    private void QueueLogisticsVfx(
        EntityRegistry entities,
        EntityId entity,
        in WorldTransform transform)
    {
        if (entities.TryGetComponent(
                entity,
                out CargoTransportRuntimeState cargo))
        {
            if (cargo.Lifecycle ==
                CargoTransportLifecycleState.Loading)
            {
                Vector3 position =
                    ResolveSocketWorldPosition(
                        entities,
                        entity,
                        "cargo_load",
                        transform.Position);
                QueueAt(
                    VfxEffectKind.LogisticsLoading,
                    position);
                QueueAt(
                    VfxEffectKind.LogisticsResourceTransfer,
                    position);
            }
            else if (cargo.Lifecycle ==
                     CargoTransportLifecycleState.Unloading)
            {
                Vector3 position =
                    ResolveSocketWorldPosition(
                        entities,
                        entity,
                        "cargo_load",
                        transform.Position);
                QueueAt(
                    VfxEffectKind.LogisticsUnloading,
                    position);
                QueueAt(
                    VfxEffectKind.LogisticsResourceTransfer,
                    position);
            }
        }

        if (!entities.TryGetComponent(
                entity,
                out UnitSupplyState supply))
        {
            return;
        }

        if (_previousSupplyStates.TryGetValue(
                entity,
                out UnitSupplyState previous))
        {
            const double Epsilon =
                0.000_001;

            bool fuelIncreased =
                supply.FuelFraction >
                previous.FuelFraction +
                Epsilon;
            bool ammunitionIncreased =
                supply.AmmunitionFraction >
                previous.AmmunitionFraction +
                Epsilon;

            if (fuelIncreased ||
                ammunitionIncreased)
            {
                Vector3 position =
                    ResolveSocketWorldPosition(
                        entities,
                        entity,
                        "supply_transfer",
                        transform.Position);

                QueueAt(
                    VfxEffectKind.LogisticsSupplyTransfer,
                    position);

                if (fuelIncreased)
                {
                    QueueAt(
                        VfxEffectKind.LogisticsRefuel,
                        position);
                }

                if (ammunitionIncreased)
                {
                    QueueAt(
                        VfxEffectKind.LogisticsRearm,
                        position);
                }
            }
        }

        _previousSupplyStates[entity] =
            supply;
    }

    bool IDecalVisibility.IsGroundVisible(Vector3 position) => IsPositionVisible(position);

    bool IDecalVisibility.TryGetReceiver(EntityId receiver, out RenderTransform transform)
    {
        transform = default;
        if (_decalEntities is null || !_decalEntities.IsAlive(receiver) || !IsVisibleToViewer(_decalEntities, receiver) ||
            !_decalEntities.TryGetComponent(receiver, out VisualIdentity visual) || ((uint)visual.Visibility & (uint)RenderVisibilityMask.World) == 0 ||
            !_decalEntities.TryGetComponent(receiver, out WorldTransform pose) ||
            _decalEntities.TryGetComponent(receiver, out HealthState health) && health.Fraction <= 0) return false;
        transform = new(pose.Position, pose.Rotation, pose.Scale);
        return true;
    }

    /// <summary>Leaves a lasting trace. Callers have already checked that the viewer sees the event.</summary>
    private void MarkGround(GroundMarkKind kind, Vector3 position, float radius, float strength)
    {
        if (ReferenceEquals(GroundMarks, _groundMarks))
            _groundMarks.Add(new(kind, position, Vector3.UnitY, MathF.Min(radius, GroundMark.MaximumRadiusMeters), strength));
    }

    internal void QueueImpactDecal(EntityRegistry entities, in CombatEvent impact, TargetClass? targetClass)
        => QueueImpactDecal(impact, CaptureCombatFacts(entities, impact, null) with { TargetClass = targetClass });

    private void QueueImpactDecal(in CombatEvent impact, in CombatPresentationFacts observed)
    {
        if (!observed.PositionVisible) return;
        if (BattleTraces.ImpactOf(impact) is { } mark)
        {
            MarkGround(mark.Kind, impact.Position, mark.Radius, mark.Strength);
            return;
        }
        if (observed.TargetClass is not (TargetClass.ArmoredVehicle or TargetClass.Structure) ||
            !observed.TargetVisible || observed.TargetTransform is not { } receiver) return;
        Vector3 incoming = Vector3.UnitZ;
        if (observed.SourceVisible)
            incoming = Vector3.Transform(observed.SourceTransform.Position - receiver.Position, Quaternion.Inverse(receiver.Rotation));
        Vector3 normal = MathF.Abs(incoming.X) > MathF.Abs(incoming.Z) ? Vector3.UnitX * (incoming.X >= 0 ? 1 : -1)
            : Vector3.UnitZ * (incoming.Z >= 0 ? 1 : -1);
        Vector3 anchor = normal * .51f;
        Quaternion rotation = normal.X != 0 ? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -normal.X * MathF.PI / 2)
            : Quaternion.CreateFromAxisAngle(Vector3.UnitX, normal.Z * MathF.PI / 2);
        Vector3 world = receiver.Position + Vector3.Transform(anchor * receiver.Scale, receiver.Rotation);
        _decals.TrySpawn(new(DecalKind.Hit, DecalSurface.Receiver, new(world, rotation, new(1.2f, 1, 1.2f)),
            LifetimeTicks: 400, Strength: .35f, Receiver: impact.Target, ReceiverLocalAnchor: anchor), impact.Tick, out _);
    }

    private void QueueVfx(in QueuedVfxInstance effect)
    {
        if (_queuedVfx.Count < MaximumSnapshotEffects) _queuedVfx.Add(effect);
        else _droppedQueuedVfx++;
    }

    private void QueueIndustrialVfx(EntityRegistry entities, EntityId entity, in WorldTransform transform,
        in BuildingFeaturePresentationMetadata building)
    {
        bool working = entities.TryGetComponent(entity, out ProductionFacility production) && production.Status == ProductionStatus.Running ||
            entities.TryGetComponent(entity, out UnitProductionFacility unitProduction) && unitProduction.Status == UnitProductionStatus.Running;
        if (!IndustrialEffectPreset.TryResolve(building, working, out var preset)) return;
        Vector3 position = preset.ResolveAnchor(building, new RenderTransform(transform.Position, transform.Rotation, transform.Scale), _runtimeAssets);
        QueueAt(preset.Effect, position, entity);
    }

    private void QueueAt(
        VfxEffectKind kind,
        Vector3 position,
        EntityId owner = default,
        ulong startedAtTick = 0,
        Vector3 trail = default)
    {
        VfxPresentationDefinition definition =
            VfxPresentationCatalog.Get(
                kind);

        QueueVfx(
            new QueuedVfxInstance(
                kind,
                new RenderTransform(
                    position,
                    Quaternion.Identity,
                    definition.BaseScale), ((ulong)owner.Generation << 32) | owner.Index, owner.Generation, owner.IsValid, startedAtTick, trail));
    }

    private void SpawnAt(
        VfxEffectKind kind,
        Vector3 position,
        SimulationTick tick,
        float scale = 1)
    {
        VfxPresentationDefinition definition =
            VfxPresentationCatalog.Get(
                kind);

        _vfxPool.TrySpawn(
            kind,
            new RenderTransform(
                position,
                Quaternion.Identity,
                definition.BaseScale * scale),
            tick);
    }

    private void QueueBeamVfx(
        VfxEffectKind kind,
        Vector3 start,
        Vector3 end,
        SimulationTick tick, float width = 1, bool isKnown = false)
    {
        Vector3 delta =
            end -
            start;
        float length =
            delta.Length();

        if (!float.IsFinite(
                length) ||
            length <= 0.001f)
        {
            return;
        }

        VfxPresentationDefinition definition =
            VfxPresentationCatalog.Get(
                kind);
        Vector3 scale =
            new(definition.BaseScale.X * width, definition.BaseScale.Y * width, length);

        _vfxPool.TrySpawn(
            kind,
            new RenderTransform(
                (start + end) *
                0.5f,
                CreateDirectionRotation(
                    delta),
                scale),
            tick, start, end, isKnown: isKnown);
    }

    private Vector3 ResolveSocketWorldPosition(
        EntityRegistry entities,
        EntityId entity,
        string socketName,
        Vector3 fallback, PresentationSight? sight = null, bool otherBarrel = false)
    {
        if (socketName == "weapon_muzzle" && entities.TryGetComponent(entity, out CompletedBuilding emplacement) &&
            (emplacement.BuildingId == BuildingIds.WeaponPosition || emplacement.BuildingId == BuildingIds.AirDefencePosition))
            return ResolveEmplacementMuzzle(entities, entity, emplacement.BuildingId, fallback, sight, otherBarrel);

        if (_runtimeAssets is null ||
            !entities.TryGetComponent(
                entity,
                out UnitIdentity unit) ||
            !entities.TryGetComponent(
                entity,
                out WorldTransform transform) ||
            !UnitPresentationCatalog.TryGet(
                unit.UnitId,
                out UnitPresentationDefinition? definition) ||
            !_runtimeAssets.TryGet(
                AssetId.Parse(
                    definition.MeshAssetId),
                out RuntimeAssetRecord? record) ||
            record is null)
        {
            return fallback;
        }

        for (int index = 0;
             index < record.Sockets.Count;
             index++)
        {
            AssetSocket socket =
                record.Sockets[index];

            if (!string.Equals(
                    socket.Name,
                    socketName,
                    StringComparison.Ordinal))
            {
                continue;
            }

            Vector3 local =
                new Vector3(
                    socket.X,
                    socket.Y,
                    socket.Z);
            if (socketName == "weapon_muzzle" && definition.HasArticulatedTurret)
            {
                Vector3 gunPivot = definition.TurretPivot;
                if (otherBarrel) local.X = -local.X;
                foreach (var anchor in record.Sockets)
                    if (anchor.Name == "gun_pivot") gunPivot = new(anchor.X, anchor.Y, anchor.Z);
                local = MechanicalMotionSpace.RotateOffset(local - gunPivot, transform.Scale,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitX, -ResolveAimElevation(entities, entity, sight))) + gunPivot;
                local = MechanicalMotionSpace.RotateOffset(local - definition.TurretPivot, transform.Scale,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, ResolveAimYaw(entities, entity, sight))) + definition.TurretPivot;
            }
            if (socketName == "weapon_muzzle" && record.SkinReference is { } skinId)
            {
                var sockets = sight is null ? _infantrySockets : _captureInfantrySockets;
                if (!sockets.TryGetValue(skinId, out var binding))
                {
                    if (sockets.Count >= 8) return fallback;
                    var skinRecord = _runtimeAssets.Get(AssetId.Parse(skinId));
                    var skin = RuntimeSkinData.FromPayload(_runtimeAssets.Read(AssetId.Parse(skinId)).Payload);
                    RuntimeAnimationData? fire = null;
                    // A launcher is not fired from the hip: its muzzle is where the soldier holds it on his shoulder.
                    string shot = skin.Joints[skin.Sockets.Single(socket => socket.Name == socketName).Joint].Name.EndsWith("_launcher", StringComparison.Ordinal) ? "launcher_aim" : "fire";
                    foreach (string clipId in skinRecord.AnimationReferences)
                    {
                        var clip = RuntimeAnimationData.FromPayload(_runtimeAssets.Read(AssetId.Parse(clipId)).Payload);
                        if (clip.Name == shot) { fire = clip; break; }
                    }
                    if (fire is null) throw new InvalidDataException("Infantry skin has no clip for its shot.");
                    binding = (skin, fire, skin.Bind(fire)); sockets.Add(skinId, binding);
                }
                // The shot event starts fire at phase zero in the same completed tick.
                Span<Matrix4x4> palette = stackalloc Matrix4x4[RuntimeSkinData.MaximumJoints];
                binding.Skin.Evaluate(binding.Clip, binding.Nodes, 0, palette);
                local = binding.Skin.SocketPosition(socketName, palette);
            }
            local *= transform.Scale;

            return
                transform.Position +
                Vector3.Transform(
                    local,
                    transform.Rotation);
        }

        return fallback;
    }

    /// <summary>The building mesh carries only its two bearings; the barrel length completes the muzzle.</summary>
    private Vector3 ResolveEmplacementMuzzle(EntityRegistry entities, EntityId entity, BuildingId building, Vector3 fallback,
        PresentationSight? sight = null, bool otherBarrel = false)
    {
        if (_runtimeAssets is null || !entities.TryGetComponent(entity, out WorldTransform transform) ||
            !_runtimeAssets.TryGet(AssetId.Parse(BuildingPresentationCatalog.Get(building).MeshAssetId),
                out RuntimeAssetRecord? record) || record is null) return fallback;
        Vector3 turret = default, gun = default;
        foreach (AssetSocket socket in record.Sockets)
        {
            if (socket.Name == "motion_turret") turret = new Vector3(socket.X, socket.Y, socket.Z) * transform.Scale;
            if (socket.Name == "motion_gun") gun = new Vector3(socket.X, socket.Y, socket.Z) * transform.Scale;
        }
        Vector3 barrel = Vector3.Transform(building == BuildingIds.AirDefencePosition
                ? new Vector3(otherBarrel ? -TwinBarrelMeters.X : TwinBarrelMeters.X, 0, TwinBarrelMeters.Y) : new Vector3(0, 0, WeaponPositionBarrelMeters),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, -ResolveAimElevation(entities, entity, sight)));
        Vector3 local = turret + Vector3.Transform(gun - turret + barrel,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, ResolveAimYaw(entities, entity, sight)));
        return transform.Position + Vector3.Transform(local, transform.Rotation);
    }

    private const float WeaponPositionBarrelMeters = 3.0f;

    /// <summary>How far the two barrels of the air-defence position lie beside the middle, and how long they are.</summary>
    private static readonly Vector2 TwinBarrelMeters = new(.29f, 2.85f);

    private bool IsCombatEffectVisible(
        EntityRegistry entities,
        in CombatEvent combatEvent, PresentationSight? sight = null)
    {
        bool positionVisible =
            IsPositionVisible(
                combatEvent.Position, sight);

        // A visible impact proves a hit; visible ground alone does not identify its shooter.
        if (combatEvent.Type == CombatEventType.ShotFired)
            return combatEvent.Source.IsValid && entities.IsAlive(combatEvent.Source) && IsVisibleToViewer(entities, combatEvent.Source, sight);

        if (combatEvent.Type is
            CombatEventType.ProjectileSpawned)
        {
            return
                positionVisible ||
                (combatEvent.Source.IsValid &&
                 entities.IsAlive(
                     combatEvent.Source) &&
                 IsVisibleToViewer(
                     entities,
                     combatEvent.Source, sight));
        }

        if (combatEvent.Type is
            CombatEventType.Impact or
            CombatEventType.DamageApplied or
            CombatEventType.EntityDestroyed)
        {
            return
                positionVisible ||
                (combatEvent.Target.IsValid &&
                 entities.IsAlive(
                     combatEvent.Target) &&
                 IsVisibleToViewer(
                     entities,
                     combatEvent.Target, sight));
        }

        return positionVisible;
    }

    private bool IsPositionVisible(
        Vector3 position, PresentationSight? sight = null)
    {
        if (_intelligence is null ||
            !_viewingFaction.IsSpecified)
        {
            return true;
        }

        return (sight ?? CurrentSight()).Sees(position);
    }

    private static Quaternion CreateDirectionRotation(
        Vector3 direction)
    {
        float lengthSquared =
            direction.LengthSquared();

        if (!float.IsFinite(
                lengthSquared) ||
            lengthSquared <=
            0.000_001f)
        {
            return Quaternion.Identity;
        }

        Vector3 normalized =
            Vector3.Normalize(
                direction);
        float yaw =
            MathF.Atan2(
                normalized.X,
                normalized.Z);
        float pitch =
            -MathF.Asin(
                Math.Clamp(
                    normalized.Y,
                    -1.0f,
                    1.0f));

        return Quaternion.CreateFromYawPitchRoll(
            yaw,
            pitch,
            0.0f);
    }

    private readonly record struct QueuedVfxInstance(
        VfxEffectKind Kind,
        RenderTransform Transform,
        ulong EmitterId = 0,
        uint Generation = 0,
        bool Continuous = false,
        ulong SpawnedAtTick = 0, Vector3 SourceVelocity = default);

    private static void ApplyDebugCaptureState(
        MatchRuntime scenario,
        DebugOverlayCategory categories)
    {
        bool navigation =
            (categories &
             DebugOverlayCategory.Navigation) !=
            0;
        bool logistics =
            (categories &
             DebugOverlayCategory.Logistics) !=
            0;
        bool sensors =
            (categories &
             DebugOverlayCategory.Sensors) !=
            0;
        bool combat =
            (categories &
             DebugOverlayCategory.Combat) !=
            0;
        bool entities =
            (categories &
             DebugOverlayCategory.Entities) !=
            0;

        scenario.Services.GroundMovement.DebugCaptureEnabled =
            navigation;
        scenario.Services.FormationMovement.DebugCaptureEnabled =
            navigation;
        scenario.BattlefieldSupply.DebugCaptureEnabled =
            logistics;
        scenario.Services.BattlefieldIntelligence.TimingEnabled =
            sensors;
        scenario.Services.BattlefieldIntelligence.DebugCaptureEnabled =
            sensors;
        scenario.Artillery.DebugCaptureEnabled =
            combat;
        scenario.Services.TargetAcquisition.DebugCaptureEnabled =
            combat;
        scenario.Services.TacticalCombat.DebugCaptureEnabled =
            combat;
        scenario.Readiness.DebugCaptureEnabled =
            combat;
        scenario.Services.CombatDebugSnapshots.DebugCaptureEnabled =
            combat;
        scenario.Opponents.DebugCaptureEnabled =
            entities;
    }

    /// <summary>A crossing that the viewer cannot see now, as it was seen last. It cannot be selected.</summary>
    private RenderInstance CaptureRememberedCrossing(
        EntityRegistry entities, EntityId entity, InfrastructureFeaturePresentationMetadata remembered)
    {
        WorldTransform transform = entities.GetComponent<WorldTransform>(entity);
        VisualIdentity visual = entities.GetComponent<VisualIdentity>(entity);
        var drawn = new RenderTransform(transform.Position, transform.Rotation, transform.Scale);
        if (_crossingLayout is not null && entities.TryGetComponent(entity, out InfrastructurePresentationIdentity identity) &&
            _crossingLayout.Crossings.TryGetValue(identity.Key, out var aligned))
            drawn = aligned;
        return new RenderInstance(entity, drawn, new RenderMeshHandle(visual.VisualId), RenderMaterialHandle.Default,
            (RenderVisibilityMask)(uint)visual.Visibility, entity.Index, InfrastructureFeature: remembered);
    }

    private bool IsVisibleToViewer(
        EntityRegistry entities,
        EntityId entity, PresentationSight? sight = null)
    {
        // Mines that nobody has found look like open ground, even while they are laid.
        if (_viewingFaction.IsSpecified && Minefield.IsHiddenFrom(entities, entity, new PlayerId(_viewingFaction.Value))) return false;
        // Whoever rides in a vehicle is not on the battlefield.
        if (entities.HasComponent<Passenger>(entity)) return false;

        if (_intelligence is null ||
            !_viewingFaction.IsSpecified)
        {
            return true;
        }

        if (!entities.TryGetComponent(
                entity,
                out IntelligenceSignature signature))
        {
            // Construction sites have an owner but no signature yet. A foreign one is only
            // known where the viewer currently sees the ground.
            return !entities.TryGetComponent(entity, out ControllableEntity control) ||
                !control.Owner.IsSpecified || control.Owner.Value == _viewingFaction.Value ||
                entities.TryGetComponent(entity, out WorldTransform site) && IsPositionVisible(site.Position, sight);
        }

        if (signature.Faction == _viewingFaction)
        {
            return true;
        }

        return (sight ?? CurrentSight()).Identifies(entity);
    }

    private void LookWith(FactionIntelligenceSnapshot? snapshot)
    {
        if (snapshot is not null) _frameSight.Update(snapshot, _intelligenceWorldBounds.HasValue);
        _sight = snapshot is null ? null : _frameSight;
    }

    private PresentationSight CurrentSight()
    {
        if (_sight is not null) return _sight;
        // Nothing was prepared yet.
        LookWith(CaptureIntelligence());
        return _sight!;
    }

    private FactionIntelligenceSnapshot? CaptureIntelligence()
    {
        if (_intelligence is null ||
            !_viewingFaction.IsSpecified)
        {
            return null;
        }

        return _intelligenceWorldBounds is AxisAlignedBounds bounds
            ? _intelligence.Capture(
                _viewingFaction,
                bounds)
            : _intelligence.Capture(
                _viewingFaction);
    }

    private static Dictionary<
        string,
        StrategicInfrastructureOperationalState> CaptureCrossingStates(
        EntityRegistry entities,
        BattlefieldRuntime runtime)
    {
        var states =
            new Dictionary<
                string,
                StrategicInfrastructureOperationalState>(
                    StringComparer.Ordinal);

        foreach (KeyValuePair<string, EntityId> pair in
                 runtime.CrossingEntities)
        {
            if (entities.TryGetComponent(
                    pair.Value,
                    out StrategicInfrastructureState state))
            {
                states[pair.Key] =
                    state.State;
            }
        }

        return states;
    }
}
