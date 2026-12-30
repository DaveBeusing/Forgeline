using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>The part of the ground that a weapon covers from where it is set up, or that an observer sees from his post.</summary>
/// <param name="Ready">From 0 when the crew begins to 1 when the weapon can fire.</param>
public readonly record struct WeaponArc(EntityId Unit, Vector3 Position, Vector3 Direction, float Degrees, float RangeMeters, float Ready)
{
    public const int MaximumArcs = 12;
    private const float ProgressRadiusMeters = 6;
    private const int EdgePieces = 8;
    private static readonly Vector4 ReadyColor = new(.36f, .86f, .62f, .85f), WaitingColor = new(.95f, .72f, .3f, .6f);

    internal static WeaponArc[] Capture(SimulationContext context, PresentationExtractionContext extraction, IReadOnlyList<EntityId> selected)
    {
        EntityRegistry entities = context.Entities;
        List<WeaponArc>? arcs = null;
        foreach (EntityId unit in selected)
        {
            if (!entities.IsAlive(unit)) continue;
            // Whoever also sets up a weapon looks where it points. The arc of the weapon says enough.
            if (!entities.HasComponent<WeaponSetupState>(unit) && Observes(context, extraction, unit) is { } view)
            {
                (arcs ??= []).Add(view);
                if (arcs.Count == MaximumArcs) break;
                continue;
            }

            if (!entities.TryGetComponent(unit, out WeaponSetupState state) || state.Status == WeaponSetupStatus.Packed ||
                !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != extraction.Player ||
                !entities.TryGetComponent(unit, out WorldTransform pose)) continue;
            float range = entities.TryGetComponent(unit, out WeaponState weapon) && extraction.Scenario.Services.Weapons.TryGet(weapon.WeaponId, out WeaponDefinition? direct) ? direct!.RangeMeters
                : entities.TryGetComponent(unit, out ArtilleryCapability gun) && extraction.Scenario.Services.ArtilleryWeapons.TryGet(gun.WeaponId, out ArtilleryWeaponDefinition? indirect) ? indirect!.MaximumRangeMeters : 0;
            if (range <= 0) continue;
            float left = state.ReadyAt > context.Tick ? state.ReadyAt.Value - context.Tick.Value : 0;
            (arcs ??= []).Add(new(unit, pose.Position, state.Direction, state.Setup.ArcDegrees, range,
                state.Status == WeaponSetupStatus.Ready ? 1 : Math.Clamp(1 - left / state.Setup.Ticks, 0, .99f)));
            if (arcs.Count == MaximumArcs) break;
        }
        return arcs?.ToArray() ?? [];
    }

    // The far view of an observer looks the same: it also needs time and has a direction.
    private static WeaponArc? Observes(SimulationContext context, PresentationExtractionContext extraction, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        if (!entities.TryGetComponent(unit, out ObservationPost post) || !post.Still ||
            !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != extraction.Player ||
            !entities.TryGetComponent(unit, out WorldTransform pose)) return null;
        float left = post.ReadyAt > context.Tick ? post.ReadyAt.Value - context.Tick.Value : 0;
        return new(unit, pose.Position, post.Direction, post.ArcDegrees, post.RangeMeters * (float)UnitExperienceRules.FactorsOf(entities, unit).Sight,
            left == 0 ? 1 : Math.Clamp(1 - left / post.Ticks, 0, .99f));
    }

    /// <summary>Both edges and the far end on the ground. A short arc at the crew grows until the weapon is ready.</summary>
    public static void Draw(DebugDraw draw, IReadOnlyList<WeaponArc> arcs, ITerrainQuery? terrain)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(arcs);
        foreach (WeaponArc arc in arcs)
        {
            Vector4 color = arc.Ready >= 1 ? ReadyColor : WaitingColor;
            float middle = MathF.Atan2(arc.Direction.X, arc.Direction.Z), half = arc.Degrees * MathF.PI / 360;
            if (arc.Degrees < 360)
                foreach (float edge in (ReadOnlySpan<float>)[middle - half, middle + half])
                    for (int i = 0; i < EdgePieces; i++)
                        draw.Line(arc.Point(edge, arc.Along(i), terrain), arc.Point(edge, arc.Along(i + 1), terrain), color);
            Bow(arc.RangeMeters, middle - half, 2 * half, 24, color);
            Bow(ProgressRadiusMeters, middle - half, 2 * half * arc.Ready, 8, color with { W = 1 });

            void Bow(float radius, float from, float angle, int pieces, Vector4 tint)
            {
                for (int i = 0; i < pieces; i++)
                    draw.Line(arc.Point(from + angle * i / pieces, radius, terrain), arc.Point(from + angle * (i + 1) / pieces, radius, terrain), tint);
            }
        }
    }

    private float Along(int piece) => ProgressRadiusMeters + (RangeMeters - ProgressRadiusMeters) * piece / EdgePieces;

    private Vector3 Point(float angle, float distance, ITerrainQuery? terrain)
    {
        Vector3 point = Position + new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * distance;
        if (terrain is not null && terrain.TrySampleHeight(point.X, point.Z, out float height)) point.Y = height;
        return point + Vector3.UnitY * .4f;
    }
}
