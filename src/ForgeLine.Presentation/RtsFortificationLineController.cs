using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Draws a line of field defences: press, drag and release. The simulation checks every segment while the player
/// draws. Releasing the button requests the segments that are allowed and that the command core can pay for.
/// </summary>
public sealed class RtsFortificationLineController
{
    private readonly PlayerId _issuer;
    private readonly Queue<BuildingPlacementRequest> _requests = [];
    private FortificationLine? _requested;
    private BuildingId _requestedBuilding;
    private ulong _requestId;
    private Vector3? _start;
    private Vector3 _end;
    private bool _released;
    private bool _leftWasDown;

    internal RtsFortificationLineController(PlayerId issuer) => _issuer = issuer;

    /// <summary>The player holds the button, or has released it and the last check is not back yet.</summary>
    public bool IsDrawing => _start.HasValue;

    /// <summary>The checked segments. Empty until the simulation has checked the current line.</summary>
    public IReadOnlyList<BuildingPlacementPreview> Segments { get; private set; } = [];

    public FortificationRouteImpact Impact { get; private set; }

    public bool Current { get; private set; }

    /// <summary>The newest end of the line, for the grid around the pointer.</summary>
    public Vector3? End => _requested?.Segments[^1];

    internal void Update(InputState input, BuildingDefinition definition, BuildingOrientation orientation, Vector3? pointer,
        PresentationSnapshot? snapshot, PresentationInteractionState interaction)
    {
        bool left = input.IsMouseButtonDown(PlatformMouseButton.Left);
        bool pressed = (left || input.TryGetMousePressPosition(PlatformMouseButton.Left, out _)) && !_leftWasDown;
        _leftWasDown = left;
        if (!_released)
        {
            if (pointer is not { } target)
            {
                // The pointer has left the map. A line that was started waits for it to come back.
                if (!left) Cancel(interaction);
                return;
            }
            _end = target;
            if (pressed) _start = target;
            if (_start.HasValue && !left) _released = true;
        }

        FortificationLine line = FortificationLine.Between(definition, _start ?? _end, _end, orientation);
        if (_requested is null || _requestedBuilding != definition.Id || !SameLine(_requested, line))
        {
            _requestId = interaction.RequestPlacementPreview(_issuer, definition.Id, _start ?? _end, orientation, _end);
            _requested = line;
            _requestedBuilding = definition.Id;
        }
        Observe(snapshot);
        if (!_released || !Current) return;

        int affordable = Affordable(definition.Id, snapshot);
        foreach (BuildingPlacementPreview segment in Segments)
            if (segment.IsValid && affordable-- > 0)
                _requests.Enqueue(new(segment.BuildingId, segment.GroundPosition, segment.Orientation, _requestId, snapshot!.Tick));
        Cancel(interaction);
    }

    internal bool TryTake(out BuildingPlacementRequest request) => _requests.TryDequeue(out request);

    /// <summary>Drops the line that is being drawn. Segments that were already requested are still built.</summary>
    internal void Cancel(PresentationInteractionState interaction)
    {
        _start = null;
        _released = false;
        Reset();
        interaction.ClearPlacementPreview();
    }

    /// <summary>Asks for a new check in the next frame.</summary>
    internal void Reset()
    {
        _requested = null;
        Segments = [];
        Impact = default;
        Current = false;
    }

    internal void ForgetRequests() => _requests.Clear();

    internal void HoldButton(bool down) => _leftWasDown = down;

    public PlacementContextFeedbackView Context(BuildingId building, PresentationSnapshot? snapshot)
    {
        PlayerConstructionActionReadModel? action = PlacementContextFeedback.FindAction(building, snapshot);
        string title = action?.DisplayName ?? "FIELD DEFENCES";
        SimulationSessionId session = snapshot?.SessionId ?? default;
        SimulationTick tick = snapshot?.Tick ?? default;
        const string hint = "HOLD LEFT AND DRAG A LINE / Q E ROTATE / ESC CANCEL";
        if (!Current)
            return new(PlacementContextState.Pending, title, "PLACEMENT CHECK PENDING", hint, SessionId: session, Tick: tick);

        int valid = Segments.Count(static segment => segment.IsValid);
        if (valid == 0)
            return new(PlacementContextState.Invalid, title, PlayerActionDockHudModel.ResolvePlacementFailureLabel(Segments[0].Failure),
                Segments[0].Failure == BuildingPlacementFailureReason.TroopsRequired ? "MOVE OWN TROOPS TO THIS PLACE FIRST"
                    : Segments[0].Failure == BuildingPlacementFailureReason.TechnologyRequired
                        ? "H TECHNOLOGY / RESEARCH " + (action?.MissingTechnology ?? "THE REQUIRED UNLOCK").ToUpperInvariant() : hint,
                SessionId: session, Tick: tick);

        PlayerActionResourceAmount[] costs = [.. (action?.Costs ?? []).Select(cost => cost with { RequiredQuantity = cost.RequiredQuantity * valid })];
        int affordable = Math.Min(valid, Affordable(building, snapshot));
        string segments = affordable == Segments.Count
            ? $"{affordable} {(affordable == 1 ? "SEGMENT" : "SEGMENTS")}"
            : $"{affordable} OF {Segments.Count} SEGMENTS";
        foreach (PlayerActionResourceAmount cost in costs)
            if (cost.RequiredQuantity > 0) segments += $" / {cost.RequiredQuantity:0} {cost.DisplayName.ToUpperInvariant()}";
        if (affordable < valid)
            return new(PlacementContextState.MissingMaterials, title, $"MATERIALS ONLY FOR {segments}",
                "REPLENISH COMMAND CORE CONSTRUCTION STOCK", costs, session, tick);
        return Impact.HasWarning
            ? new(PlacementContextState.Warning, title, $"{Warning(Impact)} / {segments}", "RELEASE TO BUILD ANYWAY / ESC CANCEL", costs, session, tick)
            : new(PlacementContextState.Valid, title, segments, hint, costs, session, tick);
    }

    /// <summary>What the line would block, in the words of the display.</summary>
    public static string Warning(in FortificationRouteImpact impact)
    {
        var parts = new List<string>(3);
        if (impact.EnclosedUnits > 0) parts.Add($"ENCLOSES {impact.EnclosedUnits} OWN {(impact.EnclosedUnits == 1 ? "UNIT" : "UNITS")}");
        if (impact.EnclosedBuildings > 0)
            parts.Add($"CUTS OFF {impact.EnclosedBuildings} OWN {(impact.EnclosedBuildings == 1 ? "BUILDING" : "BUILDINGS")}");
        if (impact.CutsRoad) parts.Add("BLOCKS A SUPPLY ROAD");
        return string.Join(" / ", parts);
    }

    private void Observe(PresentationSnapshot? snapshot)
    {
        Current = snapshot?.PlacementPreview is { } preview && preview.RequestId == _requestId &&
            preview.CompletedTick == snapshot.Tick && preview.Line is { Count: > 0 };
        // The last checked line stays visible while the next check runs.
        if (!Current) return;
        Segments = snapshot!.PlacementPreview!.Value.Line!;
        Impact = snapshot.PlacementPreview.Value.RouteImpact;
    }

    private static int Affordable(BuildingId building, PresentationSnapshot? snapshot)
    {
        int count = Fortification.MaximumLineSegments;
        if (PlacementContextFeedback.FindAction(building, snapshot) is not { } action) return count;
        foreach (PlayerActionResourceAmount cost in action.Costs)
            if (cost.RequiredQuantity > 0) count = Math.Min(count, (int)Math.Floor(cost.AvailableQuantity / cost.RequiredQuantity));
        return Math.Max(0, count);
    }

    private static bool SameLine(FortificationLine first, FortificationLine second) =>
        first.Orientation == second.Orientation && first.Segments.SequenceEqual(second.Segments);
}
