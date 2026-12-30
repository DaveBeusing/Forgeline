using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>An own gun that is made for the air, or one that would be built.</summary>
/// <param name="RangeMeters">How far it reaches now. Without power that is less, and without ammunition nothing.</param>
public readonly record struct AirGuard(Vector3 Position, float RangeMeters)
{
    public bool Covers(Vector3 place) => Vector2.DistanceSquared(new(place.X, place.Z), new(Position.X, Position.Z)) <= RangeMeters * RangeMeters;
}

/// <summary>An own building that no gun protects yet.</summary>
/// <param name="CoveredByNew">The position that is about to be built would protect it.</param>
public readonly record struct AirGap(Vector3 Position, float RadiusMeters, bool CoveredByNew);

/// <summary>
/// Shows the reach of a new air-defence position together with the guns that already stand, and which own buildings nobody
/// protects. It knows only what belongs to the player.
/// </summary>
public sealed record AirCover(IReadOnlyList<AirGuard> Planned, float RangeBySightMeters, IReadOnlyList<AirGuard> Guards, IReadOnlyList<AirGap> Gaps)
{
    private const int Segments = 96, GapSegments = 20;
    private static readonly Vector4 PlannedColor = new(.45f, .92f, .68f, .95f), SightColor = new(.98f, .72f, .3f, .6f),
        GuardColor = new(.42f, .78f, .95f, .8f), GapColor = new(1, .36f, .28f, .95f);

    /// <summary>Returns null for all buildings that do not defend against aircraft.</summary>
    internal static AirCover? Capture(EntityRegistry entities, MatchRuntimeServices services, PlayerId player, BuildingId building,
        IReadOnlyList<BuildingPlacementPreview> line)
    {
        if (!services.BuildingDefinitions.TryGet(building, out BuildingDefinition? definition) || definition.Fortification != FortificationKind.AirDefencePosition ||
            !services.Weapons.TryGet(definition.WeaponId, out WeaponDefinition? gun) || gun is null) return null;
        AirGuard[] planned = [.. line.Select(segment => new AirGuard(segment.GroundPosition, gun.RangeMeters))];

        var guards = new List<AirGuard>();
        foreach (EntityId entity in entities.Query<WeaponState, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
        {
            if (entities.GetComponent<ControllableEntity>(entity).Owner != player || !entities.TryGetComponent(entity, out WorldTransform place) ||
                !services.Weapons.TryGet(entities.GetComponent<WeaponState>(entity).WeaponId, out WeaponDefinition? weapon) || weapon?.AirBurst is null ||
                entities.TryGetComponent(entity, out HealthState health) && health.IsDepleted) continue;
            bool empty = entities.TryGetComponent(entity, out UnitSupplyState supply) && supply.AmmunitionFraction <= 0;
            if (!empty) guards.Add(new(place.Position, RadarOperation.RangeOf(entities, entity, weapon, TargetClass.Drone)));
        }

        var gaps = new List<AirGap>();
        foreach (EntityId entity in entities.Query<CompletedBuilding, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (entities.GetComponent<CompletedBuilding>(entity).Owner != player || entities.HasComponent<Fortification>(entity)) continue;
            WorldTransform place = entities.GetComponent<WorldTransform>(entity);
            if (guards.Exists(guard => guard.Covers(place.Position))) continue;
            gaps.Add(new(place.Position, MathF.Max(place.Scale.X, place.Scale.Z) * .5f + 3, planned.Any(guard => guard.Covers(place.Position))));
        }
        return new(planned, gun.RangeMeters * RadarOperation.RangeBySight, guards, gaps);
    }

    public void Draw(DebugDraw draw, ITerrainQuery terrain)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(terrain);
        // Only the outer edge of what stands already, so that several guns look like one area.
        foreach (AirGuard guard in Guards) Ring(draw, terrain, guard.Position, guard.RangeMeters, GuardColor, Segments, Guards);
        foreach (AirGuard guard in Planned) Ring(draw, terrain, guard.Position, guard.RangeMeters, PlannedColor, Segments, Planned);
        foreach (AirGap gap in Gaps)
        {
            Vector4 color = gap.CoveredByNew ? PlannedColor : GapColor;
            Ring(draw, terrain, gap.Position, gap.RadiusMeters, color, GapSegments);
            if (!gap.CoveredByNew) draw.Label(gap.Position + Vector3.UnitY * 9, FieldWorkText.NoAirCover, color);
        }
        if (Planned.Count == 0) return;
        AirGuard first = Planned[0];
        Ring(draw, terrain, first.Position, RangeBySightMeters, SightColor, Segments);
        Label(first.RangeMeters, FieldWorkText.AirRange(first.RangeMeters), PlannedColor);
        Label(RangeBySightMeters, FieldWorkText.AirRangeBySight(RangeBySightMeters), SightColor);

        // To the south, where the camera shows the most of a circle.
        void Label(float radius, string text, Vector4 color) => draw.Label(OnGround(terrain, first.Position - Vector3.UnitZ * radius) + Vector3.UnitY * 2, text, color);
    }

    /// <summary>Leaves out the pieces that lie inside another circle of the same kind.</summary>
    private static void Ring(DebugDraw draw, ITerrainQuery terrain, Vector3 center, float radius, Vector4 color, int segments, IReadOnlyList<AirGuard>? others = null)
    {
        Vector3 previous = Point(0);
        for (int index = 1; index <= segments; index++)
        {
            Vector3 next = Point(index), middle = (previous + next) * .5f;
            bool inside = false;
            if (others is not null)
                foreach (AirGuard other in others)
                    if (other.Position != center && other.Covers(middle)) { inside = true; break; }
            if (!inside) draw.Line(previous, next, color);
            previous = next;
        }

        Vector3 Point(int index)
        {
            (float sin, float cos) = MathF.SinCos(index / (float)segments * MathF.Tau);
            return OnGround(terrain, center + new Vector3(sin, 0, cos) * radius);
        }
    }

    private static Vector3 OnGround(ITerrainQuery terrain, Vector3 position) =>
        position with { Y = (terrain.TrySampleHeight(position.X, position.Z, out float height) ? height : position.Y) + .5f };
}
