using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>One place that a unit will take up. A blocked place is moved toward the middle by the simulation.</summary>
public readonly record struct MovePreviewSlot(Vector3 Position, float HeadingRadians, Vector2 HalfSize, bool Reachable)
{
    /// <summary>Where a flying unit is now. Units on the ground find their own way, so they show none.</summary>
    public Vector3? From { get; init; }

    /// <summary>How high it will fly above this place.</summary>
    public float HeightMeters { get; init; }

    /// <summary>The circle in which it waits there. Zero for units that hover.</summary>
    public float TurningRadiusMeters { get; init; }
}

/// <summary>
/// Shows where the selected units will stand and face before the order is given. It uses the same slot geometry
/// as the simulation, but only ground and buildings that the player can see.
/// </summary>
public sealed class MoveOrderPreview
{
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();
    private static readonly Vector4 ReachableColor = RtsSelectionVisualStyle.Selected;
    private static readonly Vector4 ReverseColor = RtsSelectionVisualStyle.Queued;
    private static readonly Vector4 BlockedColor = RtsSelectionVisualStyle.Blocked;
    private readonly TerrainWorld _terrain;
    private readonly AxisAlignedBounds _bounds;
    private readonly IReadOnlyList<AxisAlignedBounds> _obstacles;
    private readonly float _cellSize;
    private readonly List<MovePreviewSlot> _slots = [];
    private readonly List<AxisAlignedBounds> _buildings = [];
    private readonly List<(Vector3 Position, float Heading, UnitDefinition Definition)> _units = [];
    private Vector2[] _local = [];

    public MoveOrderPreview(TerrainWorld terrain, IReadOnlyList<AxisAlignedBounds> obstacles, float navigationCellSizeMeters)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(navigationCellSizeMeters);
        _terrain = terrain;
        _bounds = terrain.WorldBounds;
        _obstacles = obstacles ?? throw new ArgumentNullException(nameof(obstacles));
        _cellSize = navigationCellSizeMeters;
    }

    /// <summary>Bridges that do not carry heavy vehicles.</summary>
    public IReadOnlyCollection<AxisAlignedBounds> WeakBridges { get; init; } = [];

    /// <summary>A selected vehicle is too heavy for some bridges, and the picture crosses them out.</summary>
    public bool ShowsWeakBridges { get; private set; }

    public IReadOnlyList<MovePreviewSlot> Slots => _slots;
    public bool IsVisible => _slots.Count > 0;

    /// <summary>At least one vehicle will back up.</summary>
    public bool IsReversing { get; private set; }

    /// <summary>One line for the command hint.</summary>
    public string Hint { get; private set; } = string.Empty;

    /// <summary>Returns true while the picture may have changed.</summary>
    public bool Update(ReadOnlySpan<EntityId> selection, RenderWorld world, float interpolationAlpha,
        Vector3? target, MoveShape shape, FormationTemplate formation)
    {
        ArgumentNullException.ThrowIfNull(world);
        bool wasVisible = IsVisible;
        _slots.Clear();
        IsReversing = ShowsWeakBridges = false;
        Hint = string.Empty;
        if (target is not { } destination || world.CurrentSnapshot is null) return wasVisible;
        _units.Clear();
        foreach (EntityId entity in selection)
            if (world.TryGetInterpolatedInstance(entity, interpolationAlpha, out RenderInstance instance) && IsMovable(instance) &&
                Units.TryGet(instance.UnitFeature.Unit, out UnitDefinition? definition))
                _units.Add((instance.Transform.Position, MoveShape.Heading(Vector3.Transform(Vector3.UnitZ, instance.Transform.Rotation)), definition));
        if (_units.Count == 0) return wasVisible;
        ShowsWeakBridges = WeakBridges.Count > 0 && _units.Any(static unit => unit.Definition.MovementClass == NavigationMovementClass.Heavy);

        float? facing = ResolveReverse(ref destination, shape);
        if (facing is null)
        {
            Hint = "REVERSE: AIM BEHIND A COMBAT VEHICLE";
            return true;
        }
        BuildSlots(destination, facing.Value, shape.WidthMeters, formation, world);
        int blocked = _slots.Count(slot => !slot.Reachable);
        Hint = blocked > 0 ? $"{blocked} OF {_slots.Count} PLACES BLOCKED"
            : IsReversing ? "REVERSE: HALF SPEED, 80 M AT MOST"
            : _slots.All(slot => slot.From.HasValue) ? $"RELEASE TO FLY THERE, {_slots.Max(slot => slot.HeightMeters):0} M HIGH"
            : _slots.Count == 1 ? "RELEASE TO MOVE AND FACE THIS WAY"
            : $"RELEASE TO FORM A LINE {shape.WidthMeters:0} M WIDE";
        if (ShowsWeakBridges) Hint += " / CROSSED OUT: BRIDGE TOO WEAK";
        return true;
    }

    /// <summary>Right drag of one unit points it, right drag of a group draws its line. A drag to the right of the screen puts the front away from the camera.</summary>
    public static (Vector3 Target, MoveShape Shape) FromDrag(Vector3 start, Vector3 end, int unitCount, bool reverse)
    {
        Vector3 drag = end - start;
        drag.Y = 0;
        float length = drag.Length();
        if (length < 1) return (start, new MoveShape(Reverse: reverse));
        if (unitCount < 2) return (start, new MoveShape(MoveShape.Heading(drag), Reverse: reverse));
        Vector3 forward = Vector3.Cross(Vector3.UnitY, drag);
        return (Vector3.Lerp(start, end, .5f),
            new MoveShape(MoveShape.Heading(forward), MathF.Min(length, MoveShape.MaximumWidthMeters), reverse));
    }

    public static bool IsMovable(in RenderInstance instance) =>
        instance.UnitFeature is { IsSpecified: true, IsWreck: false } &&
        (instance.Selectable.Category & ControllableEntityCategory.Building) == 0;

    public void Draw(DebugDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        if (ShowsWeakBridges)
            foreach (AxisAlignedBounds bridge in WeakBridges)
            {
                Vector3 a = Ground(new(bridge.Minimum.X, 0, bridge.Minimum.Z)), b = Ground(new(bridge.Maximum.X, 0, bridge.Minimum.Z));
                Vector3 c = Ground(new(bridge.Maximum.X, 0, bridge.Maximum.Z)), d = Ground(new(bridge.Minimum.X, 0, bridge.Maximum.Z));
                foreach ((Vector3 from, Vector3 to) in (ReadOnlySpan<(Vector3, Vector3)>)[(a, b), (b, c), (c, d), (d, a), (a, c), (b, d)]) draw.Line(from, to, BlockedColor);
            }
        foreach (MovePreviewSlot slot in _slots)
        {
            Vector4 color = !slot.Reachable ? BlockedColor : IsReversing ? ReverseColor : ReachableColor;
            Vector3 forward = MoveShape.Forward(slot.HeadingRadians) * slot.HalfSize.Y;
            Vector3 right = new Vector3(forward.Z, 0, -forward.X) / slot.HalfSize.Y * slot.HalfSize.X;
            Vector3 a = Ground(slot.Position + forward - right), b = Ground(slot.Position + forward + right);
            Vector3 c = Ground(slot.Position - forward + right), d = Ground(slot.Position - forward - right);
            draw.Line(a, b, color);
            draw.Line(b, c, color);
            draw.Line(c, d, color);
            draw.Line(d, a, color);
            if (!slot.Reachable)
            {
                draw.Line(a, c, color);
                draw.Line(b, d, color);
                continue;
            }
            // The arrow in front of the outline shows the facing even when units are small on the screen.
            Vector3 tip = Ground(slot.Position + forward * 1.4f + Vector3.Normalize(forward) * 2.5f);
            draw.Line(a, tip, color);
            draw.Line(b, tip, color);
            if (slot.From is not { } from) continue;
            Vector3 above = Ground(slot.Position) + Vector3.UnitY * slot.HeightMeters;
            draw.Line(from, above, color);
            draw.Line(above, Ground(slot.Position), color);
            if (slot.TurningRadiusMeters > 0) draw.Circle(above, slot.TurningRadiusMeters, color, 48);
        }
    }

    // Mirrors MoveEntitiesCommand: vehicles with the target behind them back up, the others drive normally.
    private float? ResolveReverse(ref Vector3 destination, in MoveShape shape)
    {
        if (!shape.Reverse) return shape.HeadingRadians;
        Vector3 origin = Vector3.Zero, front = Vector3.Zero;
        int backing = 0;
        foreach (var unit in _units)
        {
            if (!ReverseMovement.Supports(unit.Definition.MovementClass, unit.Definition.Roles) ||
                !ReverseMovement.CanReach(unit.Position, unit.Heading, destination)) continue;
            origin += unit.Position;
            front += MoveShape.Forward(unit.Heading);
            backing++;
        }
        if (backing == 0) return shape.HeadingRadians;
        IsReversing = true;
        destination = ReverseMovement.Limit(origin / backing, destination);
        return shape.HeadingRadians ?? MoveShape.Heading(front);
    }

    private void BuildSlots(Vector3 destination, float heading, float width, FormationTemplate formation, RenderWorld world)
    {
        if (_local.Length < _units.Count) _local = new Vector2[Math.Max(16, _units.Count * 2)];
        Span<Vector2> local = _local.AsSpan(0, _units.Count);
        float radius = 0, body = 0, slope = 90;
        Vector2 half = default;
        foreach (var unit in _units)
        {
            radius = MathF.Max(radius, unit.Definition.Movement.Radius);
            body = MathF.Max(body, MathF.Max(unit.Definition.Movement.Radius, FormationLayout.BodyRadius(unit.Definition.VisualScale)));
            if (unit.Definition.Flight is null) slope = MathF.Min(slope, NavigationCapabilities.For(unit.Definition.MovementClass).MaximumSlopeDegrees);
            half = Vector2.Max(half, new Vector2(unit.Definition.VisualScale.X, unit.Definition.VisualScale.Z) * .5f);
        }
        if (_units.Count == 1) local[0] = default;
        else if (width > 0) FormationLayout.GenerateDrawnLine(local, FormationLayout.Spacing(radius), FormationLayout.Spacing(body), width);
        else FormationLayout.Generate(local, formation, FormationLayout.Spacing(radius));

        _buildings.Clear();
        foreach (ref readonly InstanceCore instance in world.CurrentSnapshot!.Instances.Cores)
            if ((instance.Selectable.Category & ControllableEntityCategory.Building) != 0 && instance.BuildingFeature.Building.IsSpecified)
                _buildings.Add(BoundsOf(instance.Transform));
        Vector3 forward = MoveShape.Forward(heading);
        for (int index = 0; index < local.Length; index++)
        {
            Vector3 position = FormationLayout.ToWorld(local[index], destination, forward);
            _slots.Add(_units[index] is { Definition.Flight: { } flight } unit
                ? new(position, heading, half, IsInside(position))
                    { From = unit.Position, HeightMeters = HeightOf(unit.Position, flight), TurningRadiusMeters = flight.TurningRadiusMeters }
                : new(position, heading, half, IsOpen(position, slope) && !(ShowsWeakBridges && WeakBridges.Any(bridge => position.X >= bridge.Minimum.X && position.X <= bridge.Maximum.X && position.Z >= bridge.Minimum.Z && position.Z <= bridge.Maximum.Z))));
        }
    }

    private bool IsInside(Vector3 position) =>
        position.X >= _bounds.Minimum.X && position.X < _bounds.Maximum.X && position.Z >= _bounds.Minimum.Z && position.Z < _bounds.Maximum.Z;

    // The picture knows where the unit is. That tells which of the two heights it flies at.
    private float HeightOf(Vector3 position, in AirMovement flight)
    {
        float height = position.Y - Ground(position).Y;
        return height - flight.LowHeightMeters > flight.HighHeightMeters - height ? flight.HighHeightMeters : flight.LowHeightMeters;
    }

    // The same test that the navigation grid makes for the cell of this position.
    private bool IsOpen(Vector3 position, float maximumSlopeDegrees)
    {
        if (!IsInside(position)) return false;
        float x = _bounds.Minimum.X + (MathF.Floor((position.X - _bounds.Minimum.X) / _cellSize) + .5f) * _cellSize;
        float z = _bounds.Minimum.Z + (MathF.Floor((position.Z - _bounds.Minimum.Z) / _cellSize) + .5f) * _cellSize;
        return _terrain.TrySampleNormal(x, z, out Vector3 normal) &&
            MathF.Acos(Math.Clamp(normal.Y, -1, 1)) * (180 / MathF.PI) <= maximumSlopeDegrees &&
            !Overlaps(_obstacles, x, z) && !Overlaps(_buildings, x, z);
    }

    private bool Overlaps(IReadOnlyList<AxisAlignedBounds> obstacles, float x, float z)
    {
        float reach = _cellSize * .5f + new NavigationGridSettings().StaticObstacleClearanceMeters;
        for (int index = 0; index < obstacles.Count; index++)
        {
            AxisAlignedBounds box = obstacles[index];
            if (x + reach >= box.Minimum.X && x - reach <= box.Maximum.X && z + reach >= box.Minimum.Z && z - reach <= box.Maximum.Z)
                return true;
        }
        return false;
    }

    private static AxisAlignedBounds BoundsOf(in RenderTransform transform)
    {
        Vector3 x = Vector3.Abs(Vector3.Transform(Vector3.UnitX * transform.Scale.X * .5f, transform.Rotation));
        Vector3 z = Vector3.Abs(Vector3.Transform(Vector3.UnitZ * transform.Scale.Z * .5f, transform.Rotation));
        Vector3 half = x + z + Vector3.UnitY * MathF.Abs(transform.Scale.Y) * .5f;
        return new(transform.Position - half, transform.Position + half);
    }

    private Vector3 Ground(Vector3 position) =>
        position with { Y = (_terrain.TrySampleHeight(position.X, position.Z, out float height) ? height : position.Y) + .25f };
}
