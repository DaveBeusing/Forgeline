using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum SightPreviewCell : byte { OutOfRange, Blocked, SightOnly, FireOnly, SightAndFire }

/// <summary>One finished preview. It is never changed after it was published, so the render thread can keep it.</summary>
public sealed class SightPreviewSurface
{
    public const int Rays = 96;
    public const int Rings = 32;
    private readonly SightPreviewCell[] _cells;
    private readonly float[] _heights;

    internal SightPreviewSurface(Vector3 source, float reach, SightPreviewCell[] cells, float[] heights)
    {
        Source = source;
        ReachMeters = reach;
        _cells = cells;
        _heights = heights;
    }

    /// <summary>Position of the unit's transform, which is where both rules start.</summary>
    public Vector3 Source { get; }
    public float ReachMeters { get; }
    public ReadOnlySpan<SightPreviewCell> Cells => _cells;
    public SightPreviewCell Cell(int ray, int ring) => _cells[ray * Rings + ring];

    /// <summary>Ground position of a cell corner. Ring 0 is the center.</summary>
    public Vector3 Corner(int ray, int ring)
    {
        ray %= Rays;
        Vector2 point = Offset(ray, ring, ReachMeters);
        return new(Source.X + point.X, _heights[ray * (Rings + 1) + ring], Source.Z + point.Y);
    }

    internal static Vector2 Offset(float ray, float ring, float reach)
    {
        (float sin, float cos) = MathF.SinCos(ray / Rays * MathF.Tau);
        return new Vector2(cos, sin) * (ring / Rings * reach);
    }
}

/// <summary>
/// Shades what a selected unit could see and hit from where it stands, or from the pointer. It asks the same two rules
/// as the simulation, with its own instances over public map data, so it takes nothing from the simulation's trace budget.
/// </summary>
public sealed class SightPreview
{
    /// <summary>Cells per call. A complete preview takes <see cref="SightPreviewSurface.Rays"/> times rings cells.</summary>
    public const int CellsPerUpdate = 512;
    /// <summary>The lowest unit in the game. Ground that is clear for it is clear for every taller one.</summary>
    public const float TargetHeightMeters = .9f;
    private const float RestartDistanceMeters = 2;
    private readonly ITerrainQuery _terrain;
    private readonly VisualOcclusionPolicy _sight;
    private readonly SmokeScreenSet _smoke = new();
    private readonly List<Vector4> _clouds = [];
    private ulong _smokeTick;
    private bool _surroundingsChanged;
    private readonly SolidObstacleSet _solid = new();
    private readonly List<SolidBox> _buildings = [];
    private ulong _solidTick;
    private readonly TerrainLineOfFirePolicy _fire;
    private Job? _job;
    private SelectedSightSnapshot? _profile;

    public SightPreview(ITerrainQuery terrain, TacticalAreaSet areas)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _sight = new(terrain, areas, _smoke, _solid);
        _fire = new(terrain, solid: _solid);
    }

    public SightPreviewSurface? Surface { get; private set; }
    public bool IsVisible => _profile is not null;

    /// <summary>Takes the smoke that the player sees. Growing or shrinking by less than 2 m keeps the current picture.</summary>
    public void SetSmoke(PresentationSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.Tick.Value == _smokeTick) return;
        _smokeTick = snapshot.Tick.Value;
        int count = 0;
        bool changed = false;
        foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
        {
            if (instance.VfxFeature.Kind != VfxEffectKind.SmokeScreen || count == SmokeScreenSet.MaximumClouds) continue;
            var cloud = new Vector4(instance.Transform.Position, instance.Transform.Scale.X);
            if (count == _clouds.Count) { _clouds.Add(cloud); changed = true; }
            else if (Vector4.DistanceSquared(_clouds[count], cloud) >= 4) { _clouds[count] = cloud; changed = true; }
            count++;
        }
        if (count < _clouds.Count) { _clouds.RemoveRange(count, _clouds.Count - count); changed = true; }
        if (!changed) return;
        _surroundingsChanged = true;
        _job = null;
        _smoke.Clear();
        foreach (Vector4 cloud in _clouds) _smoke.TryAdd(new(cloud.X, cloud.Y, cloud.Z), cloud.W);
    }

    /// <summary>Takes the houses, rocks and finished buildings that the player sees.</summary>
    public void SetObstacles(PresentationSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.Tick.Value == _solidTick) return;
        _solidTick = snapshot.Tick.Value;
        _buildings.Clear();
        bool changed = !ReferenceEquals(_mapObstacles, snapshot.MapObstacles);
        if (changed) _solid.SetFixed(_mapObstacles = snapshot.MapObstacles);
        // Without houses on the map only terrain stops sight and shots.
        if (_mapObstacles.Count > 0)
            foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
            {
                BuildingFeaturePresentationMetadata building = instance.BuildingFeature;
                if (building is { IsSpecified: true, IsCollapsing: false, State: >= BuildingPresentationState.Operational and < BuildingPresentationState.Destroyed } &&
                    building.Building != BuildingIds.Trench)
                    _buildings.Add(SolidObstacles.OfBuilding(instance.Transform.Position, instance.Transform.Rotation, instance.Transform.Scale));
            }
        if (!_solid.SetBuilt(_buildings) && !changed) return;
        _surroundingsChanged = true;
        _job = null;
    }

    private IReadOnlyList<SolidBox> _mapObstacles = [];

    /// <summary>Continues the preview. Returns whether the picture changed.</summary>
    public bool Update(bool held, SelectedSightSnapshot? unit, Vector3? groundTarget)
    {
        if (!held || unit is null)
        {
            bool visible = IsVisible;
            _profile = null; _job = null; Surface = null;
            return visible;
        }
        Vector3 source = groundTarget is { } ground ? ground + Vector3.UnitY * unit.HeightAboveGround : unit.Position;
        float reach = MathF.Max(unit.VisualRangeMeters, unit.WeaponRangeMeters);
        bool changed = _profile is null || _profile.Entity != unit.Entity || _profile.Session != unit.Session ||
            _profile.VisualRangeMeters != unit.VisualRangeMeters || _profile.WeaponRangeMeters != unit.WeaponRangeMeters || _profile.LoweredMeters != unit.LoweredMeters;
        if (changed) { _job = null; Surface = null; }
        changed |= Center != source;
        _profile = unit;
        Center = source;
        if (reach <= 0) return changed;
        if (_job is null && (Surface is null || _surroundingsChanged || Vector3.DistanceSquared(Surface.Source, source) > RestartDistanceMeters * RestartDistanceMeters))
        {
            _job = new(source, unit.VisualRangeMeters, unit.WeaponRangeMeters, reach, unit.LoweredMeters);
            _surroundingsChanged = false;
        }
        if (_job is null) return changed;
        Continue(_job);
        if (_job.Next < SightPreviewSurface.Rays * SightPreviewSurface.Rings) return changed;
        Surface = new(_job.Source, _job.Reach, _job.Cells, _job.Heights);
        _job = null;
        return true;
    }

    /// <summary>Where the preview is wanted now. The surface follows a few frames later.</summary>
    public Vector3 Center { get; private set; }

    /// <summary>Asks the simulation's rules about one ground position.</summary>
    public SightPreviewCell Evaluate(Vector3 source, Vector3 ground, float visualRange, float weaponRange, float lowered = 0)
    {
        Vector3 target = ground + Vector3.UnitY * TargetHeightMeters, delta = target - source;
        bool inSight = delta.X * delta.X + delta.Z * delta.Z <= visualRange * visualRange;
        bool inFire = delta.LengthSquared() <= weaponRange * weaponRange;
        if (!inSight && !inFire) return SightPreviewCell.OutOfRange;
        bool sight = inSight && _sight.Evaluate(source, target, lowered) == VisualTraceResult.Clear;
        bool fire = inFire && _fire.HasLineOfFire(source, target, lowered);
        return sight ? fire ? SightPreviewCell.SightAndFire : SightPreviewCell.SightOnly
            : fire ? SightPreviewCell.FireOnly : SightPreviewCell.Blocked;
    }

    /// <summary>Draws range limits with their names. Artillery fires over terrain, so it only has limits.</summary>
    public void DrawRanges(DebugDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        if (_profile is not { } unit) return;
        Ring(draw, unit.VisualRangeMeters, "SIGHT", SightColor, 18);
        Ring(draw, unit.WeaponRangeMeters, "FIRE", FireColor, 6);
        Ring(draw, unit.ArtilleryMinimumMeters, "ARTILLERY MIN", ArtilleryColor, 30);
        Ring(draw, unit.ArtilleryMaximumMeters, "ARTILLERY MAX", ArtilleryColor, 30);
    }

    public static string Legend(SelectedSightSnapshot unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return unit switch
        {
            { WeaponRangeMeters: > 0, VisualRangeMeters: > 0 } =>
                "GREEN SEE + HIT / BLUE SEE / YELLOW HIT / STRIPES BLOCKED",
            { WeaponRangeMeters: > 0 } => "YELLOW HIT / STRIPES BLOCKED",
            { VisualRangeMeters: > 0 } => "BLUE SEE / STRIPES BLOCKED",
            _ => string.Empty
        };
    }

    internal static readonly Vector4 SightColor = new(.35f, .72f, 1, .95f), FireColor = new(.35f, 1, .45f, .95f), ArtilleryColor = new(1, .72f, .25f, .95f);

    private void Ring(DebugDraw draw, float radius, string name, Vector4 color, int labelSegment)
    {
        const int segments = 72;
        if (radius <= 0) return;
        Vector3 Point(int index)
        {
            (float sin, float cos) = MathF.SinCos(index % segments / (float)segments * MathF.Tau);
            float x = Center.X + cos * radius, z = Center.Z + sin * radius;
            return new(x, (_terrain.TrySampleHeight(x, z, out float height) ? height : Center.Y) + .4f, z);
        }
        Vector3 previous = Point(0);
        for (int index = 1; index <= segments; index++)
        {
            Vector3 next = Point(index);
            draw.Line(previous, next, color);
            previous = next;
        }
        draw.Label(Point(labelSegment) + Vector3.UnitY, string.Create(CultureInfo.InvariantCulture, $"{name} {radius:0} M"), color);
    }

    private void Continue(Job job)
    {
        int end = Math.Min(job.Next + CellsPerUpdate, SightPreviewSurface.Rays * SightPreviewSurface.Rings);
        for (; job.Next < end; job.Next++)
        {
            int ray = job.Next / SightPreviewSurface.Rings, ring = job.Next % SightPreviewSurface.Rings;
            int corner = ray * (SightPreviewSurface.Rings + 1);
            if (ring == 0) job.Heights[corner] = Ground(job, ray, 0).Y;
            job.Heights[corner + ring + 1] = Ground(job, ray, ring + 1).Y;
            job.Cells[job.Next] = Evaluate(job.Source, Ground(job, ray + .5f, ring + .5f), job.Visual, job.Weapon, job.Lowered);
        }
    }

    private Vector3 Ground(Job job, float ray, float ring)
    {
        Vector2 offset = SightPreviewSurface.Offset(ray, ring, job.Reach);
        float x = job.Source.X + offset.X, z = job.Source.Z + offset.Y;
        return new(x, _terrain.TrySampleHeight(x, z, out float height) ? height : job.Source.Y, z);
    }

    private sealed class Job(Vector3 source, float visual, float weapon, float reach, float lowered)
    {
        internal readonly Vector3 Source = source;
        internal readonly float Visual = visual, Weapon = weapon, Reach = reach, Lowered = lowered;
        internal readonly SightPreviewCell[] Cells = new SightPreviewCell[SightPreviewSurface.Rays * SightPreviewSurface.Rings];
        internal readonly float[] Heights = new float[SightPreviewSurface.Rays * (SightPreviewSurface.Rings + 1)];
        internal int Next;
    }
}
