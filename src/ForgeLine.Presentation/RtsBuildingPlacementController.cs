using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public readonly record struct BuildingPlacementRequest(
    BuildingId BuildingId,
    Vector3 Position,
    BuildingOrientation Orientation,
    ulong PreviewRequestId,
    SimulationTick PreviewTick);

public sealed class RtsBuildingPlacementController
{
    private const float TargetChangeToleranceSquared = 0.01f;
    private static readonly BuildingDefinitionCatalog BuildingDefinitions = InitialBuildingDefinitions.CreateCatalog();

    private readonly PlayerId _issuer;
    private readonly GameplayBindingRegistry _bindings;
    private readonly string _placementHint;
    private bool _leftWasDown;
    private bool _escapeWasDown;
    private bool _rotateWasDown;
    private readonly Dictionary<PlatformKey, bool> _selectionKeys = new();
    private BuildingPlacementRequest? _pendingRequest;
    private bool _hasPreviewRequest;
    private ulong _previewRequestId;
    private Vector3 _requestedPosition;
    private BuildingId _requestedBuilding;
    private BuildingOrientation _requestedOrientation;
    private SimulationSessionId _session;
    private BuildingId _rememberedBuilding;
    private BuildingOrientation _rememberedOrientation;
    private bool _awaitingResult;
    private bool _repeatAtClick;
    private PlayerCommandCorrelationId _correlation;
    private SimulationTick _minimumPreviewTick;
    private int _width;
    private int _height;
    private float _displayScale;

    public RtsConstructionTemplateController Templates { get; } = new();

    public RtsConveyorConstructionController Conveyor { get; } = new();

    /// <summary>Draws trenches, walls and weapon positions. Active while one of them is selected.</summary>
    public RtsFortificationLineController Line { get; }

    public bool IsDrawingLines => !Templates.IsActive && !Conveyor.IsActive &&
        BuildingDefinitions.TryGet(ActiveBuilding, out BuildingDefinition? definition) && definition.Fortification != FortificationKind.None;

    public GameplayBindingRegistry Bindings => _bindings;
    public bool AwaitingResult => _awaitingResult || Templates.AwaitingResult;
    public string InteractionHint => Templates.IsActive ? Templates.Hint : Conveyor.IsActive ? Conveyor.Hint : _awaitingResult ? "BUILD REQUEST PENDING" :
        IsDrawingLines ? "HOLD LEFT AND DRAG A LINE / Q LEFT / E RIGHT / ESC CANCEL" : IsActive ? _placementHint : string.Empty;

    public RtsBuildingPlacementController(PlayerId issuer, GameplayBindingRegistry? bindings = null)
    {
        if (!issuer.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(issuer));
        }

        _issuer = issuer;
        _bindings = bindings ?? GameplayBindingRegistry.Default;
        Line = new(issuer);
        _placementHint = $"GRID 4 M / SHIFT + CLICK REPEAT AFTER ACCEPTANCE / Q LEFT / E RIGHT / ESC CANCEL";
        _selectionKeys.Clear();
        for (int i = (int)GameplayAction.CorePlacement; i <= (int)GameplayAction.SmelterPlacement; i++)
            if (_bindings.Key((GameplayAction)i) is not PlatformKey.Unknown)
                _selectionKeys.TryAdd(_bindings.Key((GameplayAction)i), false);
    }

    public BuildingId ActiveBuilding { get; private set; } = BuildingId.None;

    public BuildingOrientation Orientation { get; private set; } =
        BuildingOrientation.North;

    public BuildingPlacementPreview? Preview { get; private set; }

    public PlacementPreviewFreshness PreviewFreshness { get; private set; } =
        PlacementPreviewFreshness.Unavailable;

    public bool IsActive => ActiveBuilding.IsSpecified || Conveyor.IsActive || Templates.IsActive;
    public Vector3? GridCenter => Templates.IsActive ? Templates.GridCenter : Conveyor.IsActive ? Conveyor.GridCenter :
        IsDrawingLines ? Line.End : IsActive && _hasPreviewRequest ? _requestedPosition : null;

    public void Update(
        InputState input,
        RtsCamera camera,
        ITerrainQuery terrain,
        PresentationSnapshot? snapshot,
        PresentationInteractionState interaction,
        int viewportWidth,
        int viewportHeight,
        bool pointerCaptured = false,
        float displayScale = 1)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(interaction);
        bool control = input.IsKeyDown(PlatformKey.LeftControl) || input.IsKeyDown(PlatformKey.RightControl);
        int template = control && input.WasKeyPressed(_bindings.Key(GameplayAction.StoragePlacement)) ? 1 :
            control && input.WasKeyPressed(_bindings.Key(GameplayAction.SmelterPlacement)) ? 2 : 0;
        if (template != 0 && !AwaitingResult && !pointerCaptured)
        {
            Cancel(interaction);
            Templates.Begin(template);
            foreach (var key in _selectionKeys.Keys) _selectionKeys[key] = input.IsKeyDown(key);
        }
        if (Templates.IsActive)
        {
            Templates.Update(input, camera, terrain, snapshot, interaction, _issuer, viewportWidth, viewportHeight, pointerCaptured, displayScale);
            return;
        }
        if (Conveyor.IsActive)
        {
            Conveyor.Update(input,camera,terrain,snapshot,interaction,_issuer,viewportWidth,viewportHeight,pointerCaptured,displayScale);
            return;
        }
        bool sessionChanged = snapshot?.SessionId is { IsSpecified: true } session && _session.IsSpecified && session != _session;
        if (snapshot?.SessionId is { IsSpecified: true } currentSession) _session = currentSession;
        bool displayChanged = _width != 0 && (_width != viewportWidth || _height != viewportHeight || _displayScale != displayScale);
        _width = viewportWidth; _height = viewportHeight; _displayScale = displayScale;
        if (sessionChanged) Line.ForgetRequests();
        if (sessionChanged || displayChanged || input.FocusLostThisFrame || snapshot?.PlayerExperience?.IsMatchComplete == true)
        {
            Cancel(interaction);
            _leftWasDown = input.IsMouseButtonDown(PlatformMouseButton.Left);
            Line.HoldButton(_leftWasDown);
            _rotateWasDown = input.IsKeyDown(_bindings.Key(GameplayAction.RotatePlacement));
            foreach (var key in _selectionKeys.Keys) _selectionKeys[key] = input.IsKeyDown(key);
            return;
        }

        bool shiftDown =
            input.IsKeyDown(
                PlatformKey.LeftShift) ||
            input.IsKeyDown(
                PlatformKey.RightShift);

        BuildingId previousBuilding =
            ActiveBuilding;
        UpdateBuildingSelection(
            input,
            allowSelection:
                !shiftDown && !_awaitingResult);

        if (previousBuilding != ActiveBuilding)
        {
            ResetPreviewRequest(
                interaction);
        }

        bool rotateDown =
            input.IsKeyDown(
                _bindings.Key(GameplayAction.RotatePlacement));

        bool clockwise = input.WasKeyPressed(PlatformKey.E);
        bool counterclockwise = input.WasKeyPressed(PlatformKey.Q);
        bool legacyClockwise = rotateDown && !_rotateWasDown;
        _rotateWasDown = rotateDown;

        if (!shiftDown && IsActive && !_awaitingResult &&
            (counterclockwise || clockwise || legacyClockwise))
        {
            // A simultaneous opposite edge is neutral, and the compatibility
            // shortcut never applies a second rotation during the same frame.
            int direction = counterclockwise == clockwise
                ? counterclockwise ? 0 : 1
                : counterclockwise ? -1 : 1;
            if (direction != 0)
            {
                Orientation = (BuildingOrientation)(((int)Orientation + direction + 4) % 4);
                _rememberedBuilding = ActiveBuilding;
                _rememberedOrientation = Orientation;
                ResetPreviewRequest(interaction);
            }
        }

        bool escapeDown =
            input.IsKeyDown(
                PlatformKey.Escape);

        if (escapeDown &&
            !_escapeWasDown)
        {
            // The first press drops the line, the next one puts the tool away.
            if (Line.IsDrawing) Line.Cancel(interaction);
            else Cancel(interaction);
        }

        _escapeWasDown = escapeDown;

        bool leftDown =
            input.IsMouseButtonDown(
                PlatformMouseButton.Left);

        if (pointerCaptured)
        {
            _pendingRequest = null;
            Preview = null;
            PreviewFreshness = PlacementPreviewFreshness.Unavailable;
            ResetPreviewRequest(interaction);
            Line.Cancel(interaction);
            Line.HoldButton(leftDown);
            _leftWasDown = leftDown;
            return;
        }

        if (Line.IsDrawing && input.TryGetMousePressPosition(PlatformMouseButton.Right, out _))
        {
            Line.Cancel(interaction);
            Line.HoldButton(leftDown);
            _leftWasDown = leftDown;
            return;
        }

        if (IsActive && input.TryGetMousePressPosition(PlatformMouseButton.Right, out _))
        {
            Cancel(interaction);
            _leftWasDown = leftDown;
            return;
        }

        if (_awaitingResult)
        { _leftWasDown = leftDown; return; }

        if (IsDrawingLines)
        {
            Preview = null;
            PreviewFreshness = PlacementPreviewFreshness.Unavailable;
            Vector3? pointer = input.HasPointerPosition && TryResolveGround(camera, terrain, input.PointerPosition,
                viewportWidth, viewportHeight, out Vector3 ground) ? ground : null;
            Line.Update(input, BuildingDefinitions[ActiveBuilding], Orientation, pointer, snapshot, interaction);
            _leftWasDown = leftDown;
            return;
        }
        Line.HoldButton(leftDown);

        if (!IsActive ||
            !input.HasPointerPosition ||
            !TryResolveWorldTarget(
                camera,
                terrain,
                ActiveBuilding,
                Orientation,
                input.PointerPosition,
                viewportWidth,
                viewportHeight,
                out Vector3 target))
        {
            Preview = null;
            PreviewFreshness =
                PlacementPreviewFreshness.Unavailable;
            ResetPreviewRequest(
                interaction);
            _leftWasDown = leftDown;
            return;
        }

        EnsurePreviewRequest(
            interaction,
            target);

        ApplyPreview(
            snapshot);

        if ((leftDown || input.TryGetMousePressPosition(PlatformMouseButton.Left, out _)) &&
            !_leftWasDown &&
            PreviewFreshness ==
                PlacementPreviewFreshness.Current &&
            Preview is
                BuildingPlacementPreview preview &&
            preview.IsValid)
        {
            _pendingRequest =
                new BuildingPlacementRequest(
                    preview.BuildingId,
                    preview.GroundPosition,
                    preview.Orientation,
                    _previewRequestId,
                    snapshot!.Tick);
            _awaitingResult = true;
            _repeatAtClick = shiftDown;
            _correlation = default;
            Preview = null;
            PreviewFreshness = PlacementPreviewFreshness.Unavailable;
            ResetPreviewRequest(interaction);
        }

        _leftWasDown = leftDown;
    }

    public void Cancel(
        PresentationInteractionState interaction,
        bool clearOrientation = true)
    {
        ArgumentNullException.ThrowIfNull(interaction);

        Templates.Cancel(interaction);
        Line.Cancel(interaction);
        Conveyor.Cancel(interaction);
        ActiveBuilding = BuildingId.None;
        Preview = null;
        PreviewFreshness =
            PlacementPreviewFreshness.Unavailable;
        _pendingRequest = null;
        _awaitingResult = false;
        _correlation = default;
        _repeatAtClick = false;
        if (clearOrientation) { _rememberedBuilding = default; _rememberedOrientation = default; Orientation = default; _minimumPreviewTick = default; }
        ResetPreviewRequest(interaction);
    }

    public void SelectBuilding(
        BuildingId buildingId)
    {
        if (Templates.IsActive) return;
        if (!buildingId.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(buildingId));
        }

        if (buildingId.Value > PaidConstructionTemplates.MenuBase &&
            buildingId.Value <= PaidConstructionTemplates.MenuBase + 2)
        {
            ActiveBuilding = BuildingId.None; Preview = null;
            Templates.Begin((int)(buildingId.Value - PaidConstructionTemplates.MenuBase));
            return;
        }
        if (buildingId.Value>=ConveyorGeometry.MenuBase && buildingId.Value<ConveyorGeometry.MenuBase+ConveyorGeometry.MenuCount)
        {
            ActiveBuilding=BuildingId.None;Preview=null;
            Conveyor.Begin((ConveyorModule)(buildingId.Value-ConveyorGeometry.MenuBase));
            return;
        }
        ActiveBuilding = buildingId;
        Line.Reset();
        Orientation = _rememberedBuilding == buildingId ? _rememberedOrientation : BuildingOrientation.North;
        _rememberedBuilding = buildingId;
        _rememberedOrientation = Orientation;
        Preview = null;
        PreviewFreshness =
            PlacementPreviewFreshness.Unavailable;
        _pendingRequest = null;
        _hasPreviewRequest = false;
        _previewRequestId = 0;
        _requestedBuilding = BuildingId.None;
        _awaitingResult = false;
        _correlation = default;
    }

    public void ObserveSubmission(PlayerCommandSubmissionReceipt? receipt, PresentationInteractionState interaction)
    {
        Templates.ObserveSubmission(receipt);
        Conveyor.ObserveSubmission(receipt,interaction);
        if (!_awaitingResult || _correlation.IsSpecified) return;
        if (receipt is not { Accepted: true, Kind: PlayerCommandKind.Construction } accepted || accepted.SessionId != _session)
        { _awaitingResult = false; ResetPreviewRequest(interaction); return; }
        _correlation = accepted.CorrelationId;
    }

    public void ObserveResult(in PlayerCommandResultReadModel result, PresentationInteractionState interaction)
    {
        Templates.ObserveResult(result);
        Conveyor.ObserveResult(result,interaction);
        if (!_awaitingResult || !_correlation.IsSpecified || result.SessionId != _session ||
            result.Kind != PlayerCommandKind.Construction || result.CorrelationId != _correlation) return;
        _minimumPreviewTick = result.ResolvedAtTick;
        CompleteRequest(result.State == PlayerCommandFeedbackState.Accepted, interaction);
    }

    /// <summary>
    /// No tick answers a request while the match is paused. A request that the command boundary accepted
    /// counts as planned, so that the player can place the next building. Its result is reported after resuming.
    /// </summary>
    public void ContinueWhilePaused(PresentationInteractionState interaction)
    {
        Conveyor.ContinueWhilePaused(interaction);
        if (_awaitingResult && _correlation.IsSpecified) CompleteRequest(accepted: true, interaction);
    }

    private void CompleteRequest(bool accepted, PresentationInteractionState interaction)
    {
        _awaitingResult = false;
        _correlation = default;
        Preview = null;
        PreviewFreshness = PlacementPreviewFreshness.Unavailable;
        ResetPreviewRequest(interaction);
        if (accepted && !_repeatAtClick) Cancel(interaction, clearOrientation: false);
        _repeatAtClick = false;
    }

    public bool TryTakePlacementRequest(
        out BuildingPlacementRequest request)
    {
        if (Templates.TryTakeBuilding(out request) || Line.TryTake(out request)) return true;
        if (_pendingRequest is null)
        {
            request = default;
            return false;
        }

        request =
            _pendingRequest.Value;
        _pendingRequest = null;
        return true;
    }

    public bool TryTakeConveyorRequest(out ConveyorBuildRequest request) =>
        Templates.TryTakeConveyor(out request) || Conveyor.TryTakeRequest(out request);

    private void EnsurePreviewRequest(
        PresentationInteractionState interaction,
        Vector3 target)
    {
        bool changed =
            !_hasPreviewRequest ||
            _requestedBuilding !=
                ActiveBuilding ||
            _requestedOrientation !=
                Orientation ||
            Vector3.DistanceSquared(
                _requestedPosition,
                target) >
                TargetChangeToleranceSquared;

        if (!changed)
        {
            return;
        }

        _previewRequestId =
            interaction.RequestPlacementPreview(
                _issuer,
                ActiveBuilding,
                target,
                Orientation);
        _requestedPosition = target;
        _requestedBuilding =
            ActiveBuilding;
        _requestedOrientation =
            Orientation;
        _hasPreviewRequest = true;
    }

    private void ApplyPreview(
        PresentationSnapshot? snapshot)
    {
        if (snapshot?.PlacementPreview is not
            BuildingPlacementPreviewReadModel readModel)
        {
            Preview = null;
            PreviewFreshness =
                PlacementPreviewFreshness.Unavailable;
            return;
        }

        Preview =
            readModel.Preview;

        PreviewFreshness =
            readModel.RequestId == _previewRequestId && _hasPreviewRequest &&
                readModel.CompletedTick == snapshot.Tick && snapshot.Tick.Value >= _minimumPreviewTick.Value &&
                readModel.Preview.BuildingId == ActiveBuilding && readModel.Preview.Orientation == Orientation &&
                // The authoritative footprint raises Y to its highest terrain sample; X/Z identify the requested site.
                float.IsFinite(readModel.Preview.GroundPosition.Y) &&
                Vector2.DistanceSquared(new(readModel.Preview.GroundPosition.X, readModel.Preview.GroundPosition.Z),
                    new(_requestedPosition.X, _requestedPosition.Z)) <= TargetChangeToleranceSquared
                ? PlacementPreviewFreshness.Current
                : PlacementPreviewFreshness.Stale;
    }

    private void ResetPreviewRequest(
        PresentationInteractionState interaction)
    {
        _hasPreviewRequest = false;
        _previewRequestId = 0;
        Line.Reset();
        interaction.ClearPlacementPreview();
    }

    private void UpdateBuildingSelection(
        InputState input,
        bool allowSelection)
    {
        UpdateSelectionKey(
            input,
            _bindings.Key(GameplayAction.CorePlacement),
            BuildingIds.CommandCore,
            allowSelection);
        UpdateSelectionKey(
            input,
            _bindings.Key(GameplayAction.PowerPlacement),
            BuildingIds.PowerPlant,
            allowSelection);
        UpdateSelectionKey(
            input,
            _bindings.Key(GameplayAction.ExtractorPlacement),
            BuildingIds.Extractor,
            allowSelection);
        UpdateSelectionKey(
            input,
            _bindings.Key(GameplayAction.StoragePlacement),
            BuildingIds.StorageDepot,
            allowSelection);
        UpdateSelectionKey(
            input,
            _bindings.Key(GameplayAction.SmelterPlacement),
            BuildingIds.Smelter,
            allowSelection);
    }

    private void UpdateSelectionKey(
        InputState input,
        PlatformKey key,
        BuildingId buildingId,
        bool allowSelection)
    {
        if (key == PlatformKey.Unknown) return;
        bool down =
            input.IsKeyDown(key);
        bool wasDown =
            _selectionKeys[key];

        if (down &&
            !wasDown &&
            allowSelection)
        {
            SelectBuilding(buildingId);
        }

        _selectionKeys[key] =
            down;
    }

    private static bool TryResolveGround(RtsCamera camera, ITerrainQuery terrain, Vector2 pointer, int width, int height, out Vector3 ground)
    {
        if (!camera.TryScreenPointToWorldOnHorizontalPlane(pointer, camera.GroundHeight, width, height, out ground) ||
            !terrain.TrySampleHeight(ground.X, ground.Z, out float elevation)) return false;
        ground.Y = elevation;
        return true;
    }

    private static bool TryResolveWorldTarget(
        RtsCamera camera,
        ITerrainQuery terrain,
        BuildingId buildingId,
        BuildingOrientation orientation,
        Vector2 pointer,
        int viewportWidth,
        int viewportHeight,
        out Vector3 worldTarget)
    {
        if (!camera.TryScreenPointToWorldOnHorizontalPlane(
                pointer,
                camera.GroundHeight,
                viewportWidth,
                viewportHeight,
                out Vector3 horizontalTarget))
        {
            worldTarget = default;
            return false;
        }

        if (!BuildingDefinitions.TryGet(buildingId, out BuildingDefinition? definition))
        {
            worldTarget = default;
            return false;
        }
        horizontalTarget = ConstructionGrid.SnapBuilding(horizontalTarget, definition.Footprint, orientation);
        if (!terrain.TrySampleHeight(horizontalTarget.X, horizontalTarget.Z, out float terrainHeight))
        {
            worldTarget = default;
            return false;
        }
        worldTarget =
            new Vector3(
                horizontalTarget.X,
                terrainHeight,
                horizontalTarget.Z);
        return true;
    }
}
