using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed class RtsSelectionController
{
    private const float DragThresholdPixels = 6.0f;
    // A click that slips a little must not turn a unit or draw a line.
    private const float MoveDragThresholdPixels = 14.0f;

    private readonly SelectionFilter _filter;

    private bool _leftWasDown;
    private bool _rightWasDown;
    private bool _selectionGestureActive;
    private bool _dragThresholdCrossed;
    private float _dragThreshold = DragThresholdPixels;
    private Vector2 _selectionStart;
    private Vector2 _selectionCurrent;
    private MovementOrderRequest? _pendingMovementRequest;
    private bool _moveGestureActive;
    private bool _moveDragged;
    private Vector2 _moveStart;
    private Vector3 _moveStartWorld;
    private Vector3 _moveCurrentWorld;
    private SimulationSessionId _sessionId;
    private int _viewportWidth;
    private int _viewportHeight;
    private float _pointerScale;
    private readonly TimeSpan _doubleClickInterval;
    private TimeSpan _clickAge;
    private EntityId _lastClickEntity;
    private UnitId _lastClickUnit;
    private Vector2 _lastClickPosition;
    private RtsCameraState _lastCamera;
    private bool _hasCamera;

    public RtsSelectionController(SelectionFilter filter, TimeSpan? doubleClickInterval = null)
    {
        _filter = filter;
        _doubleClickInterval = doubleClickInterval ?? TimeSpan.FromMilliseconds(350);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_doubleClickInterval, TimeSpan.Zero);

        if (!_filter.Owner.IsSpecified ||
            _filter.Categories == ControllableEntityCategory.None)
        {
            throw new ArgumentOutOfRangeException(nameof(filter));
        }
    }

    // Above the tactical range, symbols take pointer input for the objects they stand for.
    private readonly OverviewSymbols _symbols = new();
    private readonly List<EntityId> _symbolMembers = [];
    private bool _symbolInput;
    private int _hoveredSymbol = -1;

    public SelectionSet Selection { get; } = new();

    public RtsCommandFeedback CommandFeedback { get; } = new();

    public bool PointerMovementTargetValid { get; private set; }

    /// <summary>Ground under the pointer. Only current while <see cref="PointerMovementTargetValid"/> is true.</summary>
    public Vector3 PointerMovementTarget { get; private set; }

    /// <summary>The building under the pointer that the selected infantry would enter on a right click.</summary>
    public StrongholdView? HoveredStronghold { get; private set; }

    /// <summary>What an order to storm that building promises. Nothing while no enemy is known there.</summary>
    public AssaultOutlook? HoveredAssault { get; private set; }

    /// <summary>The own vehicle that the selected infantry would board with a click.</summary>
    public CarrierView? HoveredCarrier { get; private set; }

    /// <summary>The wire or mines that a click would let the selected engineers clear.</summary>
    public ObstacleView? HoveredObstacle { get; private set; }

    /// <summary>Squads with charges are selected and no engineers, so a charge opens wire and mines too.</summary>
    public bool ObstaclesNeedCharge { get; private set; }
    /// <summary>The own field defence under the pointer and what the selected units would do there.</summary>
    public (FieldWorkPlace Place, FieldWorkKind Kind)? HoveredWork { get; private set; }
    /// <summary>The wreck that a click would let the selected engineers take apart.</summary>
    public WreckView? HoveredWreck { get; private set; }
    private (StrongholdSnapshot? Snapshot, StrongholdView? View, ulong Selection) _expected;

    private const float WaitingMeters = 8;
    private StrongholdView? _moveInto;
    private CarrierView? _moveAboard;
    private ObstacleView? _moveClear;
    private (FieldWorkPlace Place, FieldWorkKind Kind)? _moveWork;
    private WreckView? _moveWreck;

    /// <summary>The right button is held and has moved far enough to set a facing.</summary>
    public bool IsMoveDragging => _moveGestureActive && _moveDragged;

    /// <summary>Order that releasing the right button would give now.</summary>
    public (Vector3 Target, MoveShape Shape) DraggedMove(RenderWorld world, bool reverse) =>
        MoveOrderPreview.FromDrag(_moveStartWorld, _moveCurrentWorld, CountMovable(world), reverse);

    public EntityId HoveredEntity { get; private set; } = EntityId.Invalid;

    public bool CanSelectHoveredEntity { get; private set; }

    public EntityId InspectedEntity { get; private set; } = EntityId.Invalid;

    public bool IsDragSelecting =>
        _selectionGestureActive &&
        _dragThresholdCrossed;

    public Vector2 DragStart => _selectionStart;

    public Vector2 DragCurrent => _selectionCurrent;

    private readonly List<EntityId> _invalidSelection = [];
    private PresentationSnapshot? _selectionSnapshot;
    private ulong _checkedSelectionRevision;

    /// <summary>Prunes lost authority/generations once per copied snapshot or selection change, never by camera visibility.</summary>
    public bool ReconcileSelection(RenderWorld world)
    {
        var snapshot = world.CurrentSnapshot;
        if (snapshot is null || snapshot == _selectionSnapshot && Selection.Revision == _checkedSelectionRevision) return false;
        _selectionSnapshot = snapshot;
        _invalidSelection.Clear();
        foreach (var entity in Selection.Entities)
            if (!world.TryGetInterpolatedInstance(entity, 1, out var instance) || !_filter.Allows(instance.Selectable))
                _invalidSelection.Add(entity);
        foreach (var entity in _invalidSelection) Selection.Remove(entity);
        _checkedSelectionRevision = Selection.Revision;
        if (_invalidSelection.Count == 0) return false;
        CancelPointerInteraction();
        return true;
    }

    public void CancelPointerInteraction()
    {
        _lastClickEntity = EntityId.Invalid;
        _selectionGestureActive = false;
        CommandFeedback.Clear();
        PointerMovementTargetValid = false;
        _pendingMovementRequest = null;
        _moveGestureActive = false;
        _leftWasDown = false;
        _rightWasDown = false;
        HoveredEntity = EntityId.Invalid;
            HoveredStronghold = null;
        CanSelectHoveredEntity = false;
    }

    public void Update(
        InputState input,
        RtsCamera camera,
        RenderWorld world,
        ITerrainQuery terrain,
        int viewportWidth,
        int viewportHeight,
        float interpolationAlpha,
        bool pointerCaptured = false,
        float pointerScale = 1.0f,
        TimeSpan elapsed = default,
        bool reverse = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        _clickAge += elapsed;

        SynchronizeSession(world);
        CanSelectHoveredEntity = false;

        bool leftDown =
            input.IsMouseButtonDown(PlatformMouseButton.Left);
        bool rightDown =
            input.IsMouseButtonDown(PlatformMouseButton.Right);

        float normalizedScale = float.IsFinite(pointerScale) ? Math.Clamp(pointerScale, 0.5f, 4.0f) : 1.0f;
        var cameraState = camera.CaptureState();
        if (_viewportWidth != viewportWidth || _viewportHeight != viewportHeight || _pointerScale != normalizedScale ||
            (_hasCamera && (_lastCamera.Target != cameraState.Target || _lastCamera.Distance != cameraState.Distance ||
                _lastCamera.YawRadians != cameraState.YawRadians || _lastCamera.PitchRadians != cameraState.PitchRadians)))
            _lastClickEntity = EntityId.Invalid;
        _lastCamera = cameraState;
        _hasCamera = true;
        bool displayChangedDuringGesture = (_selectionGestureActive || _moveGestureActive) &&
            (_viewportWidth != viewportWidth || _viewportHeight != viewportHeight || _pointerScale != normalizedScale);
        _viewportWidth = viewportWidth;
        _viewportHeight = viewportHeight;
        _pointerScale = normalizedScale;

        if (pointerCaptured || input.FocusLostThisFrame || displayChangedDuringGesture || viewportWidth <= 0 || viewportHeight <= 0)
        {
            _lastClickEntity = EntityId.Invalid;
            _pendingMovementRequest = null;
            PointerMovementTargetValid = false;
            HoveredEntity = EntityId.Invalid;
            HoveredStronghold = null;
            _selectionGestureActive = false;
            _moveGestureActive = false;
            _leftWasDown = leftDown;
            _rightWasDown = rightDown;
            return;
        }

        if (!input.HasPointerPosition)
        {
            _lastClickEntity = EntityId.Invalid;
            _pendingMovementRequest = null;
            PointerMovementTargetValid = false;
            HoveredEntity = EntityId.Invalid;
            HoveredStronghold = null;
            _selectionGestureActive = false;
            _moveGestureActive = false;
            _leftWasDown = leftDown;
            _rightWasDown = rightDown;
            return;
        }

        Vector2 pointer = input.PointerPosition;
        if (!float.IsFinite(pointer.X) || !float.IsFinite(pointer.Y) ||
            pointer.X < 0 || pointer.Y < 0 || pointer.X > viewportWidth || pointer.Y > viewportHeight)
        {
            CancelPointerInteraction();
            _leftWasDown = leftDown;
            _rightWasDown = rightDown;
            return;
        }

        _hoveredSymbol = -1;
        _symbolInput = world.CurrentSnapshot is not null && RtsOverviewDetail.ShowsSymbols(camera);
        if (_symbolInput)
        {
            _symbols.Update(world.CurrentSnapshot!, camera, _filter.Owner, viewportWidth, viewportHeight, normalizedScale);
            _hoveredSymbol = _symbols.Pick(pointer);
        }

        if (_hoveredSymbol >= 0)
        {
            // An anonymous contact has no entity to offer.
            HoveredEntity = _symbols.Symbols[_hoveredSymbol].Representative;
            CanSelectHoveredEntity = world.TryGetInterpolatedInstance(HoveredEntity, interpolationAlpha, out RenderInstance member) &&
                _filter.Allows(member.Selectable);
        }
        else if (!_symbolInput && SelectionPicking.TryPick(
                camera,
                world,
                _filter,
                pointer,
                viewportWidth,
                viewportHeight,
                interpolationAlpha,
                out EntityId hovered,
                requireOwnership: false))
        {
            HoveredEntity = hovered;
            CanSelectHoveredEntity = world.TryGetInterpolatedInstance(hovered, interpolationAlpha, out RenderInstance hoveredInstance) &&
                _filter.Allows(hoveredInstance.Selectable);
        }
        else
        {
            HoveredEntity =
                SelectionPicking.TryPickInspectable(
                    camera,
                    world,
                    pointer,
                    viewportWidth,
                    viewportHeight,
                    interpolationAlpha,
                    out EntityId inspectable)
                    ? inspectable
                    : EntityId.Invalid;
        }

        bool leftPressed = input.TryGetMousePressPosition(PlatformMouseButton.Left, out Vector2 pressPosition);
        if ((leftPressed || leftDown) && !_leftWasDown && _moveGestureActive)
        {
            // A left click during a right drag takes the order back.
            _moveGestureActive = false;
            CommandFeedback.Clear();
        }
        else if ((leftPressed || leftDown) && !_leftWasDown)
        {
            _selectionGestureActive = true;
            _dragThresholdCrossed = false;
            _dragThreshold = DragThresholdPixels * normalizedScale;
            _selectionStart = leftPressed ? pressPosition : pointer;
            _selectionCurrent = pointer;
            UpdateDragThreshold();
        }
        else if (leftDown && _selectionGestureActive)
        {
            _selectionCurrent = pointer;
            UpdateDragThreshold();
        }

        if (!leftDown &&
            (_leftWasDown || input.WasMouseButtonReleased(PlatformMouseButton.Left)) &&
            _selectionGestureActive)
        {
            _selectionCurrent = pointer;
            UpdateDragThreshold();
            CompleteSelection(
                input,
                camera,
                world,
                viewportWidth,
                viewportHeight,
                interpolationAlpha);
            _selectionGestureActive = false;
        }

        PointerMovementTargetValid = TryResolveMovementTarget(
                camera,
                terrain,
                pointer,
                viewportWidth,
                viewportHeight,
                out Vector3 worldTarget);
        PointerMovementTarget = worldTarget;
        HoveredCarrier = PointerMovementTargetValid && HasInfantry(world) ? PickCarrier(world, PointerMovementTarget) : null;
        HoveredObstacle = PointerMovementTargetValid && HoveredCarrier is null ? PickObstacle(world, PointerMovementTarget) : null;
        HoveredWork = PointerMovementTargetValid && HoveredCarrier is null && HoveredObstacle is null ? PickWork(world, PointerMovementTarget) : null;
        HoveredWreck = PointerMovementTargetValid && HoveredCarrier is null && HoveredObstacle is null && HoveredWork is null ? PickWreck(world, PointerMovementTarget) : null;
        HoveredStronghold = PointerMovementTargetValid && HoveredCarrier is null && HoveredObstacle is null && HoveredWork is null && HoveredWreck is null && HasInfantry(world)
            ? world.CurrentSnapshot?.Strongholds.Pick(camera, pointer, viewportWidth, viewportHeight, PointerMovementTarget) : null;
        (StrongholdSnapshot? Snapshot, StrongholdView? View, ulong Selection) asked = HoveredStronghold is null ? default : (world.CurrentSnapshot?.Strongholds, HoveredStronghold, Selection.Revision);
        if (asked != _expected)
        {
            _expected = asked;
            HoveredAssault = asked.View is { Place.IsHouse: true } view ? asked.Snapshot?.ExpectAssault(view, Selection.Entities) : null;
        }
        UpdateMoveGesture(input, camera, world, terrain, pointer, rightDown, viewportWidth, viewportHeight, normalizedScale, reverse);

        _leftWasDown = leftDown;
        _rightWasDown = rightDown;
    }

    // The order is given on release, because only then it is known whether the player drags.
    private void UpdateMoveGesture(InputState input, RtsCamera camera, RenderWorld world, ITerrainQuery terrain,
        Vector2 pointer, bool rightDown, int viewportWidth, int viewportHeight, float scale, bool reverse)
    {
        bool pressed = input.TryGetMousePressPosition(PlatformMouseButton.Right, out Vector2 press);
        if ((pressed || rightDown) && !_rightWasDown && Selection.Count > 0)
        {
            _lastClickEntity = EntityId.Invalid;
            _moveStart = pressed ? press : pointer;
            _moveDragged = false;
            (_moveInto, _moveAboard, _moveClear, _moveWork, _moveWreck) = (null, null, null, null, null);
            _moveGestureActive = TryResolveMovementTarget(camera, terrain, _moveStart, viewportWidth, viewportHeight, out _moveStartWorld);
            _moveCurrentWorld = _moveStartWorld;
            if (_moveGestureActive && HasInfantry(world) && (_moveAboard = PickCarrier(world, _moveStartWorld)) is null &&
                (_moveClear = PickObstacle(world, _moveStartWorld)) is null &&
                (_moveWork = PickWork(world, _moveStartWorld)) is null &&
                (_moveWreck = PickWreck(world, _moveStartWorld)) is null)
                _moveInto = world.CurrentSnapshot?.Strongholds.Pick(camera, _moveStart, viewportWidth, viewportHeight, _moveStartWorld);
            if (!_moveGestureActive && camera.TryScreenPointToWorldOnHorizontalPlane(_moveStart, camera.GroundHeight,
                    viewportWidth, viewportHeight, out Vector3 fallbackTarget))
                CommandFeedback.Show(fallbackTarget, valid: false);
        }
        if (!_moveGestureActive) return;

        float threshold = MoveDragThresholdPixels * scale;
        _moveDragged |= Vector2.DistanceSquared(_moveStart, pointer) >= threshold * threshold;
        if (PointerMovementTargetValid) _moveCurrentWorld = PointerMovementTarget;
        if (rightDown) return;

        _moveGestureActive = false;
        (Vector3 target, MoveShape shape) = _moveDragged
            ? DraggedMove(world, reverse) : (_moveStartWorld, new MoveShape(Reverse: reverse));
        bool patrols = input.IsKeyDown(PlatformKey.LeftControl) || input.IsKeyDown(PlatformKey.RightControl);
        if (_moveAboard is { } vehicle && !_moveDragged && !patrols)
        {
            // Vehicles that come along drive there, unless they are to be boarded themselves.
            target = vehicle.Position;
            shape = shape with { Transport = TransportOrder.Board, Vehicle = vehicle.Vehicle };
        }
        if (_moveClear is { } obstacle && !_moveDragged && !patrols) shape = shape with { Clear = obstacle.Entity };
        if (_moveWork is { } work && !_moveDragged && !patrols) shape = shape with { Work = work.Place.Entity, Camouflage = work.Kind == FieldWorkKind.Camouflage };
        if (_moveWreck is { } wreck && !_moveDragged && !patrols) shape = new() { Recover = wreck.Wreck };
        if (_moveInto is { } house && !_moveDragged && !patrols)
        {
            // Infantry goes inside. Vehicles that come along wait in front of the door.
            Vector2 door = house.Building.Door + house.Building.Outward * WaitingMeters;
            target = new(door.X, target.Y, door.Y);
            shape = shape with { Enter = house.Place, Assault = house.Place.IsHouse && world.CurrentSnapshot?.Strongholds.OccupantsOf(house).Enemies > 0 };
        }
        if (terrain.TrySampleHeight(target.X, target.Z, out float height)) target.Y = height;
        CommandFeedback.Show(target, valid: true);
        _pendingMovementRequest = new MovementOrderRequest(Selection.ToArray(), target,
            input.IsKeyDown(PlatformKey.LeftShift) || input.IsKeyDown(PlatformKey.RightShift), patrols,
            shape == default ? null : shape);
    }

    private static CarrierView? PickCarrier(RenderWorld world, Vector3 ground) =>
        world.CurrentSnapshot?.Transports.Pick(ground) is { Free: > 0 } vehicle ? vehicle : null;

    private (FieldWorkPlace, FieldWorkKind)? PickWork(RenderWorld world, Vector3 ground)
    {
        if (world.CurrentSnapshot?.FieldWork is not { Places.Count: > 0 } known) return null;
        bool engineer = false, builder = false, others = false;
        foreach (EntityId entity in Selection.AsSpan())
        {
            if (!world.TryGetInterpolatedInstance(entity, 1, out RenderInstance instance) || !MoveOrderPreview.IsMovable(instance)) continue;
            bool digs = UnitRoles.Of(instance.UnitFeature.Unit).Has(UnitRole.Engineer);
            engineer |= digs;
            others |= !digs;
            builder |= digs || UnitRoles.Of(instance.UnitFeature.Unit).Has(UnitRole.LineInfantry);
        }
        return builder && known.Pick(ground) is { } place && place.Offer(engineer, builder, engineer && !others) is { } kind ? (place, kind) : null;
    }

    // Engineers clear wire and mines, squads with charges open every obstacle.
    private ObstacleView? PickObstacle(RenderWorld world, Vector3 ground)
    {
        bool engineer = false, charges = false;
        foreach (EntityId entity in Selection.AsSpan())
        {
            if (!world.TryGetInterpolatedInstance(entity, 1, out RenderInstance instance) || !MoveOrderPreview.IsMovable(instance)) continue;
            engineer |= UnitRoles.Of(instance.UnitFeature.Unit).Has(UnitRole.Engineer);
            charges |= UnitRoles.HasCharges(instance.UnitFeature.Unit);
        }
        ObstaclesNeedCharge = charges && !engineer;
        return engineer || charges ? world.CurrentSnapshot?.Obstacles.Pick(ground, charges) : null;
    }

    private WreckView? PickWreck(RenderWorld world, Vector3 ground)
    {
        if (world.CurrentSnapshot?.Wrecks is not { Wrecks.Count: > 0 } known) return null;
        foreach (EntityId entity in Selection.AsSpan())
            if (world.TryGetInterpolatedInstance(entity, 1, out RenderInstance instance) && MoveOrderPreview.IsMovable(instance) &&
                UnitRoles.Of(instance.UnitFeature.Unit).Has(UnitRole.Engineer)) return known.Pick(ground);
        return null;
    }

    private bool HasInfantry(RenderWorld world)
    {
        foreach (EntityId entity in Selection.AsSpan())
            if (world.TryGetInterpolatedInstance(entity, 1, out RenderInstance instance) && MoveOrderPreview.IsMovable(instance) &&
                UnitRoles.IsInfantry(instance.UnitFeature.Unit)) return true;
        return false;
    }

    private int CountMovable(RenderWorld world)
    {
        int count = 0;
        foreach (EntityId entity in Selection.AsSpan())
            if (world.TryGetInterpolatedInstance(entity, 1, out RenderInstance instance) && MoveOrderPreview.IsMovable(instance)) count++;
        return count;
    }

    public bool TryTakeMovementRequest(
        out MovementOrderRequest request)
    {
        if (_pendingMovementRequest is null)
        {
            request = null!;
            return false;
        }

        request = _pendingMovementRequest;
        _pendingMovementRequest = null;
        return true;
    }

    private void UpdateDragThreshold()
    {
        _dragThresholdCrossed |= Vector2.DistanceSquared(_selectionStart, _selectionCurrent) >=
            _dragThreshold * _dragThreshold;
        if (_dragThresholdCrossed) _lastClickEntity = EntityId.Invalid;
    }

    private void SynchronizeSession(
        RenderWorld world)
    {
        SimulationSessionId sessionId =
            world.CurrentSnapshot?.SessionId ??
            SimulationSessionId.None;

        if (!sessionId.IsSpecified ||
            sessionId == _sessionId)
        {
            return;
        }

        _sessionId = sessionId;
        _lastClickEntity = EntityId.Invalid;
        CommandFeedback.Clear();
        Selection.Clear();
        HoveredEntity = EntityId.Invalid;
            HoveredStronghold = null;
        InspectedEntity = EntityId.Invalid;
        _pendingMovementRequest = null;
        _selectionGestureActive = false;
        _moveGestureActive = false;
    }

    private void CompleteSelection(
        InputState input,
        RtsCamera camera,
        RenderWorld world,
        int viewportWidth,
        int viewportHeight,
        float interpolationAlpha)
    {
        bool toggle =
            input.IsKeyDown(PlatformKey.LeftShift) ||
            input.IsKeyDown(PlatformKey.RightShift);

        if (IsDragSelecting)
        {
            EntityId[] entities = _symbolInput ? PickSymbolBox() : SelectionPicking.PickBox(
                camera,
                world,
                _filter,
                _selectionStart,
                _selectionCurrent,
                viewportWidth,
                viewportHeight,
                interpolationAlpha);

            if (toggle)
            {
                Selection.ToggleRange(entities);
            }
            else
            {
                Selection.Replace(entities);
            }

            if (entities.Length > 0)
            {
                InspectedEntity = EntityId.Invalid;
            }

            return;
        }

        if (_hoveredSymbol >= 0 && CanSelectHoveredEntity)
        {
            _lastClickEntity = EntityId.Invalid;
            _symbolMembers.Clear();
            _symbols.AddMembers(_hoveredSymbol, _filter, _symbolMembers);
            ApplySymbolSelection(toggle);
            return;
        }

        EntityId clickedEntity = HoveredEntity;
        if (clickedEntity.IsValid &&
            world.TryGetInterpolatedInstance(
                clickedEntity,
                interpolationAlpha,
                out RenderInstance hoveredInstance))
        {
            if (_filter.Allows(
                    hoveredInstance.Selectable))
            {
                bool unit = hoveredInstance.UnitFeature.IsSpecified && !hoveredInstance.UnitFeature.IsWreck &&
                    (hoveredInstance.Selectable.Category & ControllableEntityCategory.Unit) != 0;
                bool sameTypeDoubleClick = !toggle && unit && _lastClickEntity.IsValid &&
                    _clickAge <= _doubleClickInterval && _lastClickUnit == hoveredInstance.UnitFeature.Unit &&
                    Vector2.DistanceSquared(_lastClickPosition, _selectionCurrent) <= _dragThreshold * _dragThreshold &&
                    world.TryGetInterpolatedInstance(_lastClickEntity, interpolationAlpha, out RenderInstance previous) &&
                    _filter.Allows(previous.Selectable) && (previous.Visibility & RenderVisibilityMask.World) != 0 &&
                    previous.UnitFeature.Unit == _lastClickUnit && !previous.UnitFeature.IsWreck;
                if (sameTypeDoubleClick)
                {
                    SelectionPicking.SelectVisibleUnitType(camera, world, _filter, hoveredInstance.UnitFeature.Unit,
                        viewportWidth, viewportHeight, interpolationAlpha, Selection);
                    _lastClickEntity = EntityId.Invalid;
                    InspectedEntity = EntityId.Invalid;
                    return;
                }
                _lastClickEntity = !toggle && unit ? clickedEntity : EntityId.Invalid;
                _lastClickUnit = hoveredInstance.UnitFeature.Unit;
                _lastClickPosition = _selectionCurrent;
                _clickAge = default;
                if (toggle)
                {
                    Selection.Toggle(clickedEntity);
                }
                else
                {
                    Selection.SetSingle(clickedEntity);
                }

                InspectedEntity = EntityId.Invalid;
                return;
            }

            if (hoveredInstance.WorldFeature.IsInspectable)
            {
                _lastClickEntity = EntityId.Invalid;
                InspectedEntity = clickedEntity;
                if (!toggle)
                {
                    Selection.Clear();
                }

                return;
            }
        }

        _lastClickEntity = EntityId.Invalid;
        if (!toggle)
        {
            Selection.Clear();
            InspectedEntity = EntityId.Invalid;
        }
    }

    private EntityId[] PickSymbolBox()
    {
        Vector2 minimum = Vector2.Min(_selectionStart, _selectionCurrent), maximum = Vector2.Max(_selectionStart, _selectionCurrent);
        _symbolMembers.Clear();
        ReadOnlySpan<OverviewSymbol> symbols = _symbols.Symbols;
        for (int i = 0; i < symbols.Length; i++)
        {
            Vector2 point = symbols[i].Screen;
            if (symbols[i].OnScreen && point.X >= minimum.X && point.X <= maximum.X && point.Y >= minimum.Y && point.Y <= maximum.Y)
                _symbols.AddMembers(i, _filter, _symbolMembers);
        }
        _symbolMembers.Sort();
        return _symbolMembers.ToArray();
    }

    // Shift removes a group only when all of it is selected; otherwise it completes the group.
    private void ApplySymbolSelection(bool toggle)
    {
        _symbolMembers.Sort();
        if (!toggle) Selection.Replace(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_symbolMembers));
        else
        {
            bool complete = true;
            foreach (EntityId entity in _symbolMembers) complete &= Selection.Contains(entity);
            foreach (EntityId entity in _symbolMembers)
                if (complete) Selection.Remove(entity); else Selection.Add(entity);
        }
        InspectedEntity = EntityId.Invalid;
    }

    private static bool TryResolveMovementTarget(
        RtsCamera camera,
        ITerrainQuery terrain,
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
                out Vector3 horizontalTarget) ||
            !terrain.TrySampleHeight(
                horizontalTarget.X,
                horizontalTarget.Z,
                out float terrainHeight))
        {
            worldTarget = default;
            return false;
        }

        worldTarget = new Vector3(
            horizontalTarget.X,
            terrainHeight,
            horizontalTarget.Z);
        return true;
    }
}
