using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>An own team whose missile looks at a target in the air.</summary>
/// <param name="Progress">From 0 to 1. At 1 the missile leaves.</param>
public readonly record struct SeekerView(EntityId Unit, Vector3 Position, EntityId Target, Vector3 Aim, float Progress, bool IsSelected);

/// <summary>How far the seekers of the own teams have locked on. Whoever sits inside a vehicle or a house counts too.</summary>
public sealed record SeekerSnapshot(IReadOnlyList<SeekerView> Locks)
{
    private const int Segments = 24;
    private const float RadiusMeters = 4.5f, OpenMeters = 5, DashMeters = 6;
    internal static readonly Vector4 LockingColor = new(.95f, .8f, .4f, .95f), LockedColor = new(.45f, .92f, .68f, .95f), LineColor = new(.95f, .8f, .4f, .4f);
    public static SeekerSnapshot Empty { get; } = new([]);

    internal static SeekerSnapshot Capture(EntityRegistry entities, WeaponCatalog weapons, PlayerId player, IReadOnlyList<EntityId> selected, SimulationTick tick)
    {
        if (entities.GetComponentCount<SeekerLock>() == 0) return Empty;
        List<SeekerView>? locks = null;
        foreach (EntityId unit in entities.Query<SeekerLock, WeaponState>(QueryIterationOrder.StableByEntityIndex))
        {
            SeekerLock held = entities.GetComponent<SeekerLock>(unit);
            if (!held.Target.IsValid || !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != player ||
                !weapons.TryGet(entities.GetComponent<WeaponState>(unit).WeaponId, out WeaponDefinition? weapon) || weapon!.Seeker is not { } seeker ||
                held.Progress(seeker, tick) is not { } progress || !entities.IsAlive(held.Target) ||
                !entities.TryGetComponent(held.Target, out WorldTransform target) || !entities.TryGetComponent(unit, out WorldTransform place)) continue;
            (locks ??= []).Add(new(unit, place.Position, held.Target, target.Position, progress, selected.Contains(unit) || selected.Contains(TransportRules.Outside(entities, unit))));
        }

        return locks is null ? Empty : new(locks);
    }

    /// <summary>A circle around the target that closes while the seeker locks on. Selected teams get a broken line to it.</summary>
    public void Draw(DebugDraw draw, RenderWorld world, float interpolationAlpha)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(world);
        foreach (SeekerView item in Locks)
        {
            Vector3 aim = world.TryGetInterpolatedInstance(item.Target, interpolationAlpha, out RenderInstance flying) ? flying.Transform.Position : item.Aim;
            bool locked = item.Progress >= 1;
            // The part that is drawn shows the progress, so it does not depend on the color.
            float radius = RadiusMeters + (1 - item.Progress) * OpenMeters;
            int pieces = Math.Max(1, (int)MathF.Ceiling(item.Progress * Segments));
            for (int piece = 0; piece < pieces; piece++) draw.Line(On(piece), On(piece + 1), locked ? LockedColor : LockingColor);
            if (!item.IsSelected) continue;
            Vector3 way = aim - item.Position;
            float length = way.Length() - RadiusMeters;
            if (length <= 0) continue;
            way = Vector3.Normalize(way);
            for (float at = 2; at < length; at += DashMeters * 2) draw.Line(item.Position + way * at, item.Position + way * MathF.Min(length, at + DashMeters), LineColor);

            Vector3 On(int index)
            {
                (float sin, float cos) = MathF.SinCos(index / (float)Segments * MathF.Tau);
                return aim + new Vector3(sin, 0, cos) * radius;
            }
        }
    }
}
