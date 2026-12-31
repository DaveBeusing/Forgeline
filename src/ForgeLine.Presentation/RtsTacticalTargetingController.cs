using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Intelligence;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum TacticalTargetingMode : byte
{
    None = 0,
    Attack = 1,
    AttackMove = 2,
    Retreat = 3,
    FireMission = 4,
    Rally = 5,
    SuppressArea = 6,
    Unload = 7,
    /// <summary>Picks an own unit that the selection stays with.</summary>
    Protect = 8,
    /// <summary>Picks the place where trucks bring the selected squads.</summary>
    BringTo = 9,
    Hunt = 10,
    /// <summary>A place to watch, or a unit to follow.</summary>
    Drone = 20,
    /// <summary>A place to fly around.</summary>
    DroneCircle = 21,
    /// <summary>A place where transport helicopters land and let squads out.</summary>
    Land = 22,
    /// <summary>A place where squads go down on ropes.</summary>
    Rope = 23,
    /// <summary>A place where transport helicopters fetch squads.</summary>
    PickUp = 24,
    /// <summary>A place to which transport helicopters bring a load.</summary>
    Deliver = 25,
    /// <summary>An enemy or a place that aircraft attack.</summary>
    Strike = 26,
    /// <summary>A place and then the direction in which aircraft attack it.</summary>
    AttackRun = 27,
    /// <summary>A place over which aircraft stay.</summary>
    FlightPatrol = 28,
    /// <summary>An own unit that aircraft accompany.</summary>
    FlightEscort = 29
}

public readonly record struct TacticalTargetingView(
    TacticalTargetingMode Mode,
    int SelectedEntityCount,
    int AvailableAttackTargets,
    int KnownContacts,
    int RequestedRounds)
{
    public bool IsActive =>
        Mode != TacticalTargetingMode.None;

    public bool HasPointerTarget { get; init; }

    public bool PointerTargetValid { get; init; }

    public Vector3 PointerWorldTarget { get; init; }

    /// <summary>The enemy that a click would attack.</summary>
    public EntityId AttackTarget { get; init; }

    /// <summary>The own unit that aircraft would accompany.</summary>
    public EntityId EscortTarget { get; init; }

    /// <summary>The place of an attack along a line, once the player has chosen it.</summary>
    public Vector3? RunStart { get; init; }

    /// <summary>The direction of this attack.</summary>
    public float? RunHeading { get; init; }

    /// <summary>The contact that a fire mission would follow, or else nothing and the rounds go to the place.</summary>
    public Vector3? ContactPosition { get; init; }

    public bool Smoke { get; init; }

    /// <summary>Where the rounds of a fire mission would go.</summary>
    public Vector3 MissionTarget => ContactPosition ?? PointerWorldTarget;
}

public sealed class RtsTacticalTargetingController
{
    // The pointer has to be this far away from the place before it shows a direction.
    private const float LeastRunMeters = 8;
    private EntityId _pointerAttackTarget, _pointerFriend;
    private Vector3? _runStart;
    private Vector3? _pointerContact;
    private RallyPointPlacement? _pendingRally;
    private (int Width, int Height) _rallyViewport;
    public void BeginRally(EntityId factory, SimulationSessionId session)
    {
        Cancel();
        if (!factory.IsValid || !session.IsSpecified) return;
        _entities = [factory]; _sessionId = session; Mode = TacticalTargetingMode.Rally;
        _rallyViewport = default;
    }
    public bool TryTakeRallyPoint(out RallyPointPlacement request)
    { request = _pendingRally ?? default; bool found = _pendingRally.HasValue; _pendingRally = null; return found; }
    private const float TargetPickRadiusPixels = 22.0f;
    private readonly OverviewSymbols _symbols = new();
    private float _displayScale = 1;
    private const int DefaultFireMissionRounds = 3;

    private EntityId[] _entities = [];
    private bool _smoke;
    private CargoLoad _load;
    private PlayerActionRequest? _pendingRequest;
    private SimulationSessionId _sessionId;
    private ulong _leftPressSequence;
    private bool _escapeWasDown;
    private bool _pointerCaptured;
    private bool _hasPointerTarget;
    private bool _pointerTargetValid;
    private Vector3 _pointerWorldTarget;

    public TacticalTargetingMode Mode { get; private set; }

    public RtsCommandFeedback CommandFeedback { get; } = new();

    public bool IsActive =>
        Mode != TacticalTargetingMode.None;

    /// <summary>The order being aimed is a retreat or unloading behind smoke, or a fire mission with smoke rounds.</summary>
    public bool IsSmoke => IsActive && _smoke;

    /// <summary>What a delivery that is being aimed would bring.</summary>
    public CargoLoad Load => _load;

    public bool PointerCaptured =>
        _pointerCaptured;

    public void Begin(
        in PlayerActionRequest request,
        SimulationSessionId sessionId,
        InputState? initiatingInput = null)
    {
        TacticalTargetingMode mode =
            request.Kind switch
            {
                PlayerActionRequestKind.BeginAttackTargeting =>
                    TacticalTargetingMode.Attack,
                PlayerActionRequestKind.BeginAttackMoveTargeting =>
                    TacticalTargetingMode.AttackMove,
                PlayerActionRequestKind.BeginRetreatTargeting =>
                    TacticalTargetingMode.Retreat,
                PlayerActionRequestKind.BeginFireMissionTargeting =>
                    TacticalTargetingMode.FireMission,
                PlayerActionRequestKind.BeginSuppressAreaTargeting =>
                    TacticalTargetingMode.SuppressArea,
                PlayerActionRequestKind.BeginUnloadTargeting =>
                    TacticalTargetingMode.Unload,
                PlayerActionRequestKind.BeginProtectTargeting =>
                    TacticalTargetingMode.Protect,
                PlayerActionRequestKind.BeginBringTargeting =>
                    TacticalTargetingMode.BringTo,
                PlayerActionRequestKind.BeginHuntTargeting =>
                    TacticalTargetingMode.Hunt,
                PlayerActionRequestKind.BeginDroneTargeting =>
                    request.Drone == DroneOrderKind.Circle ? TacticalTargetingMode.DroneCircle : TacticalTargetingMode.Drone,
                PlayerActionRequestKind.BeginLiftTargeting => request.Lift switch
                {
                    LiftTask.Rope => TacticalTargetingMode.Rope,
                    LiftTask.PickUp => TacticalTargetingMode.PickUp,
                    LiftTask.Deliver => TacticalTargetingMode.Deliver,
                    _ => TacticalTargetingMode.Land
                },
                PlayerActionRequestKind.BeginFlightTargeting => request.Flight switch
                {
                    FlightOrderKind.Strike => TacticalTargetingMode.Strike,
                    FlightOrderKind.AttackRun => TacticalTargetingMode.AttackRun,
                    FlightOrderKind.Patrol => TacticalTargetingMode.FlightPatrol,
                    FlightOrderKind.Escort => TacticalTargetingMode.FlightEscort,
                    _ => TacticalTargetingMode.None
                },
                _ =>
                    TacticalTargetingMode.None
            };

        if (mode == TacticalTargetingMode.None ||
            request.TacticalEntities is not
                { Length: > 0 })
        {
            return;
        }

        _entities =
            request.TacticalEntities.ToArray();
        _sessionId = sessionId;
        Mode = mode;
        _smoke = request.Smoke;
        _load = request.Load;
        _runStart = null;
        _pendingRequest = null;
        CommandFeedback.Clear();
        _leftPressSequence = initiatingInput?.MousePressSequence(PlatformMouseButton.Left) ?? 0;
        _escapeWasDown = initiatingInput?.IsKeyDown(PlatformKey.Escape) == true;
        ResetPreview();
    }

    public void Update(
        InputState input,
        RtsCamera camera,
        ITerrainQuery terrain,
        PresentationSnapshot? snapshot,
        int viewportWidth,
        int viewportHeight,
        FormationTemplate formation,
        bool pointerBlocked = false,
        float displayScale = 1)
    {
        _displayScale = displayScale;
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentOutOfRangeException.ThrowIfNegative(viewportWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(viewportHeight);

        SynchronizeSession(
            snapshot?.SessionId ??
            SimulationSessionId.None);
        if (Mode == TacticalTargetingMode.Rally && (snapshot is null || !snapshot.SessionId.IsSpecified)) Cancel();

        if (snapshot?.PlayerExperience?.IsMatchComplete ==
            true)
        {
            Cancel();
        }

        if (Mode == TacticalTargetingMode.Rally && snapshot is { } rallySnapshot)
        {
            if (_rallyViewport != default && _rallyViewport != (viewportWidth, viewportHeight)) Cancel();
            _rallyViewport = (viewportWidth, viewportHeight);
            if (_entities.Length != 1 || !OperationsWorldOverlay.CanFocus(rallySnapshot, _entities[0]) ||
                GlobalProductionSnapshot.Resolve(rallySnapshot)?.Find(_entities[0]) is null ||
                rallySnapshot.PlayerExperience is { Selection.Count: 1 } experience &&
                experience.Selection.PrimaryEntity == _entities[0] &&
                rallySnapshot.PlayerActions?.UnitProduction?.Entity != _entities[0]) Cancel();
        }
        bool currentActions = Mode == TacticalTargetingMode.Rally
            ? snapshot is not null && _entities.Length == 1 && GlobalProductionSnapshot.Resolve(snapshot)?.Find(_entities[0]) is not null
            : snapshot?.PlayerActions is { } captured && captured.SessionId == snapshot.SessionId &&
                captured.Tick == snapshot.Tick && captured.Tactical is not null;
        if (IsActive && Mode != TacticalTargetingMode.Rally && currentActions)
        {
            var selected = snapshot!.PlayerActions!.Tactical!.SelectedEntities;
            if (selected.Count != _entities.Length) Cancel();
            else
                for (int i = 0; i < _entities.Length; i++)
                    if (selected[i] != _entities[i]) { Cancel(); break; }
        }

        _pointerCaptured =
            IsActive;

        if (IsActive &&
            !pointerBlocked &&
            currentActions &&
            input.HasPointerPosition)
        {
            UpdatePreview(
                camera,
                terrain,
                snapshot,
                input.PointerPosition,
                viewportWidth,
                viewportHeight);
        }
        else
        {
            ResetPreview();
        }

        ulong pressSequence = input.MousePressSequence(PlatformMouseButton.Left);
        bool freshPress = pressSequence != _leftPressSequence;
        _leftPressSequence = pressSequence;
        bool escapeDown =
            input.IsKeyDown(
                PlatformKey.Escape);

        if (IsActive &&
            input.FocusLostThisFrame)
        {
            Cancel();
        }

        if (IsActive &&
            (escapeDown && !_escapeWasDown || input.WasKeyPressed(PlatformKey.Escape)))
        {
            Cancel();
        }

        if (IsActive && !pointerBlocked && input.TryGetMousePressPosition(PlatformMouseButton.Right, out _))
        {
            Cancel();
            _pointerCaptured = true;
        }

        if (IsActive &&
            currentActions &&
            !pointerBlocked &&
            freshPress &&
            input.TryGetMousePressPosition(PlatformMouseButton.Left, out Vector2 pressedAt))
        {
            UpdatePreview(camera, terrain, snapshot, pressedAt, viewportWidth, viewportHeight);
            if (_hasPointerTarget)
            {
                CommandFeedback.Show(_pointerWorldTarget, _pointerTargetValid,
                    Mode is TacticalTargetingMode.Attack or TacticalTargetingMode.AttackMove or
                        TacticalTargetingMode.FireMission or TacticalTargetingMode.SuppressArea or TacticalTargetingMode.Strike or TacticalTargetingMode.AttackRun,
                    attackMove: Mode == TacticalTargetingMode.AttackMove);
            }
            TryResolveTarget(
                camera,
                terrain,
                snapshot,
                pressedAt,
                viewportWidth,
                viewportHeight,
                formation);
            if (_pendingRequest is { Kind: PlayerActionRequestKind.SubmitAttack or PlayerActionRequestKind.SubmitAttackMove or PlayerActionRequestKind.SubmitUnload or PlayerActionRequestKind.SubmitBring or PlayerActionRequestKind.SubmitHunt or PlayerActionRequestKind.SubmitLift or PlayerActionRequestKind.SubmitFlight } queued &&
                input.WasMousePressedWithShift(PlatformMouseButton.Left))
                _pendingRequest = queued with { AppendOrders = true };
        }

        _escapeWasDown = escapeDown;
    }

    public bool TryTakeRequest(
        out PlayerActionRequest request)
    {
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

    public TacticalTargetingView CreateView(
        PresentationSnapshot? snapshot) =>
        new(
            Mode,
            _entities.Length,
            snapshot?.PlayerActions?.Tactical?.Targets.Count ??
                0,
            snapshot?.Intelligence?.Contacts.Count ??
                0,
            DefaultFireMissionRounds)
        {
            HasPointerTarget =
                _hasPointerTarget,
            PointerTargetValid =
                _pointerTargetValid,
            PointerWorldTarget =
                _pointerWorldTarget,
            AttackTarget = _pointerAttackTarget,
            EscortTarget = _pointerFriend,
            RunStart = _runStart,
            RunHeading = RunHeading(_pointerWorldTarget),
            ContactPosition = _pointerContact,
            Smoke = IsSmoke
        };

    private float? RunHeading(Vector3 pointer) => _runStart is { } start && _hasPointerTarget && Vector2.Distance(new(start.X, start.Z), new(pointer.X, pointer.Z)) >= LeastRunMeters
        ? MoveShape.Heading(pointer - start) : null;

    public void Cancel()
    {
        _runStart = null;
        _pendingRally = null;
        _pendingRequest = null;
        CommandFeedback.Clear();
        Mode =
            TacticalTargetingMode.None;
        _entities = [];
        _escapeWasDown = false;
        _pointerCaptured = false;
        ResetPreview();
    }

    private void UpdatePreview(
        RtsCamera camera,
        ITerrainQuery terrain,
        PresentationSnapshot? snapshot,
        Vector2 pointer,
        int viewportWidth,
        int viewportHeight)
    {
        _hasPointerTarget =
            TryResolveTerrainTarget(
                camera,
                terrain,
                pointer,
                viewportWidth,
                viewportHeight,
                out _pointerWorldTarget);

        _pointerAttackTarget = _pointerFriend = EntityId.Invalid;
        _pointerContact = null;
        IntelligenceContactKey contact = IntelligenceContactKey.None;
        _pointerTargetValid =
            Mode switch
            {
                TacticalTargetingMode.Attack =>
                    TryPickAttackTarget(
                        camera,
                        snapshot,
                        pointer,
                        viewportWidth,
                        viewportHeight,
                        out _pointerAttackTarget),
                TacticalTargetingMode.Strike => TryPickAttackTarget(camera, snapshot, pointer, viewportWidth, viewportHeight, out _pointerAttackTarget, unarmed: true) || _hasPointerTarget,
                TacticalTargetingMode.AttackRun => _hasPointerTarget && (_runStart is null || RunHeading(_pointerWorldTarget).HasValue),
                TacticalTargetingMode.FlightEscort => TryPickOwnUnit(camera, snapshot, pointer, viewportWidth, viewportHeight, out RenderInstance friend) && (_pointerFriend = friend.Entity).IsValid,
                TacticalTargetingMode.Protect => TryPickOwnUnit(camera, snapshot, pointer, viewportWidth, viewportHeight, out _),
                TacticalTargetingMode.Rally => _hasPointerTarget && pointer.X >= 0 && pointer.Y >= 0 &&
                    pointer.X < viewportWidth && pointer.Y < viewportHeight &&
                    float.IsFinite(_pointerWorldTarget.X) && float.IsFinite(_pointerWorldTarget.Y) && float.IsFinite(_pointerWorldTarget.Z),
                TacticalTargetingMode.AttackMove or
                TacticalTargetingMode.SuppressArea or
                TacticalTargetingMode.Unload or
                TacticalTargetingMode.BringTo or
                TacticalTargetingMode.Hunt or
                TacticalTargetingMode.Drone or
                TacticalTargetingMode.DroneCircle or
                TacticalTargetingMode.Land or
                TacticalTargetingMode.Rope or
                TacticalTargetingMode.PickUp or
                TacticalTargetingMode.Deliver or
                TacticalTargetingMode.FlightPatrol or
                TacticalTargetingMode.Retreat =>
                    _hasPointerTarget,
                TacticalTargetingMode.FireMission =>
                    !_smoke && TryPickContact(
                        camera,
                        snapshot?.Intelligence,
                        pointer,
                        viewportWidth,
                        viewportHeight,
                        out contact) ||
                    _hasPointerTarget,
                _ =>
                    false
            };
        if (contact.IsSpecified)
            foreach (IntelligenceContact known in snapshot!.Intelligence!.Contacts)
                if (known.ContactKey == contact) { _pointerContact = known.LastKnownPosition; break; }
    }

    private void ResetPreview()
    {
        _hasPointerTarget = false;
        _pointerTargetValid = false;
        _pointerWorldTarget = default;
        _pointerAttackTarget = _pointerFriend = EntityId.Invalid;
        _pointerContact = null;
    }

    private void TryResolveTarget(
        RtsCamera camera,
        ITerrainQuery terrain,
        PresentationSnapshot? snapshot,
        Vector2 pointer,
        int viewportWidth,
        int viewportHeight,
        FormationTemplate formation)
    {
        switch (Mode)
        {
            case TacticalTargetingMode.Rally:
                if (_entities.Length == 1 && pointer.X >= 0 && pointer.Y >= 0 && pointer.X < viewportWidth && pointer.Y < viewportHeight &&
                    TryResolveTerrainTarget(camera, terrain, pointer,
                    viewportWidth, viewportHeight, out var rallyTarget) &&
                    float.IsFinite(rallyTarget.X) && float.IsFinite(rallyTarget.Y) && float.IsFinite(rallyTarget.Z))
                {
                    _pendingRally = new(_entities[0], rallyTarget, _sessionId);
                    Complete();
                }
                break;
            case TacticalTargetingMode.Attack:
                if (TryPickAttackTarget(
                        camera,
                        snapshot,
                        pointer,
                        viewportWidth,
                        viewportHeight,
                        out EntityId target))
                {
                    _pendingRequest =
                        PlayerActionRequest.Attack(
                            _entities,
                            target);
                    Complete();
                }

                break;

            case TacticalTargetingMode.AttackMove:
                if (TryResolveTerrainTarget(
                        camera,
                        terrain,
                        pointer,
                        viewportWidth,
                        viewportHeight,
                        out Vector3 attackMoveTarget))
                {
                    _pendingRequest =
                        PlayerActionRequest.AttackMove(
                            _entities,
                            attackMoveTarget,
                            formation);
                    Complete();
                }

                break;

            case TacticalTargetingMode.Retreat:
                if (TryResolveTerrainTarget(
                        camera,
                        terrain,
                        pointer,
                        viewportWidth,
                        viewportHeight,
                        out Vector3 retreatTarget))
                {
                    _pendingRequest =
                        PlayerActionRequest.Retreat(
                            _entities,
                            retreatTarget,
                            formation) with { Smoke = _smoke };
                    Complete();
                }

                break;

            case TacticalTargetingMode.Unload:
                if (TryResolveTerrainTarget(camera, terrain, pointer, viewportWidth, viewportHeight, out Vector3 place))
                {
                    _pendingRequest = PlayerActionRequest.Unload(_entities, place, formation, _smoke);
                    Complete();
                }

                break;

            case TacticalTargetingMode.BringTo:
                if (TryResolveTerrainTarget(camera, terrain, pointer, viewportWidth, viewportHeight, out Vector3 goal))
                {
                    _pendingRequest = PlayerActionRequest.Bring(_entities, goal, formation);
                    Complete();
                }

                break;

            case TacticalTargetingMode.Hunt:
                if (TryResolveTerrainTarget(camera, terrain, pointer, viewportWidth, viewportHeight, out Vector3 middle))
                {
                    _pendingRequest = PlayerActionRequest.Hunt(_entities, middle, formation);
                    Complete();
                }

                break;

            case TacticalTargetingMode.Land or TacticalTargetingMode.Rope or TacticalTargetingMode.PickUp or TacticalTargetingMode.Deliver:
                if (TryResolveTerrainTarget(camera, terrain, pointer, viewportWidth, viewportHeight, out Vector3 landing))
                {
                    _pendingRequest = PlayerActionRequest.SubmitLift(_entities, LiftPreview.TaskOf(Mode)!.Value, landing) with { Load = _load };
                    Complete();
                }

                break;

            // The place, the unit and the direction are those that the preview has just shown.
            case TacticalTargetingMode.AttackRun when _runStart is null:
                if (!_pointerTargetValid) break;
                _runStart = _pointerWorldTarget;
                _pointerTargetValid = false;
                break;

            case TacticalTargetingMode.Strike or TacticalTargetingMode.AttackRun or TacticalTargetingMode.FlightPatrol or TacticalTargetingMode.FlightEscort:
                if (_pointerTargetValid)
                {
                    _pendingRequest = PlayerActionRequest.SubmitFlight(_entities, FlightPreview.KindOf(Mode), _runStart ?? _pointerWorldTarget,
                        Mode == TacticalTargetingMode.FlightEscort ? _pointerFriend : _pointerAttackTarget, RunHeading(_pointerWorldTarget));
                    Complete();
                }

                break;

            case TacticalTargetingMode.SuppressArea:
                if (TryResolveTerrainTarget(camera, terrain, pointer, viewportWidth, viewportHeight, out Vector3 area))
                {
                    _pendingRequest = PlayerActionRequest.SuppressArea(_entities, area);
                    Complete();
                }

                break;

            case TacticalTargetingMode.Protect:
                if (TryPickOwnUnit(camera, snapshot, pointer, viewportWidth, viewportHeight, out RenderInstance friend))
                {
                    _pendingRequest = PlayerActionRequest.Protect(_entities, friend.Entity, friend.Transform.Position);
                    Complete();
                }

                break;

            case TacticalTargetingMode.Drone:
                // An enemy next to an own unit is the more likely choice.
                if (TryPickAttackTarget(camera, snapshot, pointer, viewportWidth, viewportHeight, out EntityId quarry, unarmed: true) ||
                    (quarry = TryPickOwnUnit(camera, snapshot, pointer, viewportWidth, viewportHeight, out RenderInstance escorted) ? escorted.Entity : default).IsValid)
                {
                    _pendingRequest = PlayerActionRequest.SendDrone(_entities, DroneOrderKind.Follow, _pointerWorldTarget, quarry);
                    Complete();
                    break;
                }

                goto case TacticalTargetingMode.DroneCircle;

            case TacticalTargetingMode.DroneCircle:
                if (TryResolveTerrainTarget(camera, terrain, pointer, viewportWidth, viewportHeight, out Vector3 watched))
                {
                    _pendingRequest = PlayerActionRequest.SendDrone(_entities, Mode == TacticalTargetingMode.Drone ? DroneOrderKind.Watch : DroneOrderKind.Circle, watched);
                    Complete();
                }

                break;

            case TacticalTargetingMode.FireMission:
                // Smoke goes to a place, not onto a unit.
                if (!_smoke && TryPickContact(
                        camera,
                        snapshot?.Intelligence,
                        pointer,
                        viewportWidth,
                        viewportHeight,
                        out IntelligenceContactKey contactKey))
                {
                    _pendingRequest =
                        PlayerActionRequest.FireMission(
                            _entities,
                            contactKey,
                            DefaultFireMissionRounds);
                    Complete();
                    break;
                }

                if (TryResolveTerrainTarget(
                        camera,
                        terrain,
                        pointer,
                        viewportWidth,
                        viewportHeight,
                        out Vector3 fireMissionTarget))
                {
                    _pendingRequest =
                        PlayerActionRequest.FireMission(
                            _entities,
                            fireMissionTarget,
                            DefaultFireMissionRounds) with { Smoke = _smoke };
                    Complete();
                }

                break;
        }
    }

    private bool TryPickAttackTarget(
        RtsCamera camera,
        PresentationSnapshot? snapshot,
        Vector2 pointer,
        int viewportWidth,
        int viewportHeight,
        out EntityId target,
        bool unarmed = false)
    {
        target = EntityId.Invalid;

        if (snapshot?.PlayerActions?.Tactical is not
            PlayerTacticalActionReadModel tactical)
        {
            return false;
        }

        // A click on an enemy symbol attacks the suitable member closest to the pointer.
        int symbol = -1;
        if (RtsOverviewDetail.ShowsSymbols(camera) && snapshot.PlayerExperience is { } experience)
        {
            _symbols.Update(snapshot, camera, experience.Player, viewportWidth, viewportHeight, _displayScale);
            symbol = _symbols.Pick(pointer);
            if (symbol >= 0 && !_symbols.Symbols[symbol].Enemy) symbol = -1;
        }

        float maximumDistanceSquared =
            TargetPickRadiusPixels *
            TargetPickRadiusPixels;
        float nearestDistanceSquared =
            symbol >= 0 ? float.PositiveInfinity : maximumDistanceSquared;

        for (int index = 0;
             index < tactical.Targets.Count;
             index++)
        {
            PlayerTacticalTargetReadModel candidate =
                tactical.Targets[index];

            if (!unarmed && candidate.CompatibleUnitCount <= 0 ||
                candidate.State !=
                    IntelligenceState.Identified ||
                symbol >= 0 && !_symbols.Contains(symbol, candidate.Entity))
            {
                continue;
            }

            ScreenProjection projection =
                camera.WorldToScreen(
                    candidate.LastKnownPosition,
                    viewportWidth,
                    viewportHeight);

            if (!projection.IsVisible)
            {
                continue;
            }

            float distanceSquared =
                Vector2.DistanceSquared(
                    pointer,
                    projection.Position);

            if (distanceSquared >
                    nearestDistanceSquared ||
                (distanceSquared ==
                     nearestDistanceSquared &&
                 target.IsValid &&
                 candidate.Entity >= target))
            {
                continue;
            }

            nearestDistanceSquared =
                distanceSquared;
            target =
                candidate.Entity;
        }

        return target.IsValid;
    }

    /// <summary>The own unit closest to the pointer. Members of the selection can be picked too, the others then protect them.</summary>
    private bool TryPickOwnUnit(RtsCamera camera, PresentationSnapshot? snapshot, Vector2 pointer, int viewportWidth, int viewportHeight,
        out RenderInstance unit)
    {
        unit = default;
        if (snapshot?.PlayerExperience is not { } experience) return false;
        int symbol = -1;
        if (RtsOverviewDetail.ShowsSymbols(camera))
        {
            _symbols.Update(snapshot, camera, experience.Player, viewportWidth, viewportHeight, _displayScale);
            symbol = _symbols.Pick(pointer);
            if (symbol >= 0 && _symbols.Symbols[symbol].Enemy) symbol = -1;
        }

        float nearest = symbol >= 0 ? float.PositiveInfinity : TargetPickRadiusPixels * TargetPickRadiusPixels;
        foreach (RenderInstance candidate in snapshot.Instances)
        {
            if (!candidate.Selectable.IsSelectable || candidate.Selectable.Owner != experience.Player || !candidate.UnitFeature.Unit.IsSpecified ||
                _entities.Length == 1 && _entities[0] == candidate.Entity || symbol >= 0 && !_symbols.Contains(symbol, candidate.Entity)) continue;
            ScreenProjection projection = camera.WorldToScreen(candidate.Transform.Position, viewportWidth, viewportHeight);
            float distance = Vector2.DistanceSquared(pointer, projection.Position);
            if (!projection.IsVisible || distance > nearest || distance == nearest && unit.Entity.IsValid && candidate.Entity >= unit.Entity) continue;
            nearest = distance;
            unit = candidate;
        }

        return unit.Entity.IsValid;
    }

    private static bool TryPickContact(
        RtsCamera camera,
        FactionIntelligenceSnapshot? intelligence,
        Vector2 pointer,
        int viewportWidth,
        int viewportHeight,
        out IntelligenceContactKey contactKey)
    {
        contactKey =
            IntelligenceContactKey.None;

        if (intelligence is null)
        {
            return false;
        }

        float maximumDistanceSquared =
            TargetPickRadiusPixels *
            TargetPickRadiusPixels;
        float nearestDistanceSquared =
            maximumDistanceSquared;

        for (int index = 0;
             index < intelligence.Contacts.Count;
             index++)
        {
            IntelligenceContact contact =
                intelligence.Contacts[index];

            if (!contact.ContactKey.IsSpecified ||
                contact.State is not
                    IntelligenceState.Detected and not
                    IntelligenceState.Identified)
            {
                continue;
            }

            ScreenProjection projection =
                camera.WorldToScreen(
                    contact.LastKnownPosition,
                    viewportWidth,
                    viewportHeight);

            if (!projection.IsVisible)
            {
                continue;
            }

            float distanceSquared =
                Vector2.DistanceSquared(
                    pointer,
                    projection.Position);

            if (distanceSquared >
                    nearestDistanceSquared ||
                (distanceSquared ==
                     nearestDistanceSquared &&
                 contactKey.IsSpecified &&
                 contact.ContactKey >= contactKey))
            {
                continue;
            }

            nearestDistanceSquared =
                distanceSquared;
            contactKey =
                contact.ContactKey;
        }

        return contactKey.IsSpecified;
    }

    /// <summary>Ground position under the pointer.</summary>
    public static bool TryResolveTerrainTarget(
        RtsCamera camera,
        ITerrainQuery terrain,
        Vector2 screenPoint,
        int viewportWidth,
        int viewportHeight,
        out Vector3 worldTarget)
    {
        if (!camera.TryScreenPointToWorldOnHorizontalPlane(
                screenPoint,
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

        worldTarget =
            new Vector3(
                horizontalTarget.X,
                terrainHeight,
                horizontalTarget.Z);
        return true;
    }

    private void Complete()
    {
        Mode =
            TacticalTargetingMode.None;
        _entities = [];
        _escapeWasDown = false;
        ResetPreview();
    }

    private void SynchronizeSession(
        SimulationSessionId sessionId)
    {
        if (!sessionId.IsSpecified ||
            sessionId == _sessionId)
        {
            return;
        }

        _sessionId = sessionId;
        _pendingRequest = null;
        Cancel();
    }
}

public readonly record struct RallyPointPlacement(EntityId Factory, Vector3 Target, SimulationSessionId Session);
