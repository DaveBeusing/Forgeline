using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Wire or mines that the player knows and sees.</summary>
/// <param name="Mines">Mines that are left, or 0 for wire.</param>
public readonly record struct ObstacleView(EntityId Entity, AxisAlignedBounds Bounds, bool IsOwn, bool IsMinefield, int Mines);

/// <summary>An own engineer that clears obstacles.</summary>
/// <param name="Progress">Share of the current segment, or a negative number on the way there.</param>
public readonly record struct ClearingView(EntityId Engineer, Vector3 Position, float Height, float Progress);

/// <summary>What the player sees of wire and mines, and the own engineers that clear them.</summary>
public sealed record ObstacleSnapshot(IReadOnlyList<ObstacleView> Obstacles, IReadOnlyList<ClearingView> Clearing)
{
    private const float PickMeters = 4;
    private static readonly Vector4 OwnColor = new(.95f, .8f, .4f, .8f), ForeignColor = new(.95f, .35f, .28f, .9f), WorkColor = new(.45f, .92f, .68f, .95f);
    public static ObstacleSnapshot Empty { get; } = new([], []);

    /// <param name="entities">The world.</param>
    /// <param name="player">Who looks at it.</param>
    /// <param name="tick">Now, for the progress of the work.</param>
    /// <param name="isVisible">Whether the player sees a segment. Mines that nobody has found are never visible.</param>
    internal static ObstacleSnapshot Capture(EntityRegistry entities, PlayerId player, ulong tick, Func<EntityId, bool> isVisible)
    {
        if (entities.GetComponentCount<Fortification>() == 0 && entities.GetComponentCount<ClearObstacleOrder>() == 0) return Empty;
        List<ObstacleView>? obstacles = null;
        foreach (EntityId entity in entities.Query<Fortification, CompletedBuilding>(QueryIterationOrder.StableByEntityIndex))
        {
            FortificationKind kind = entities.GetComponent<Fortification>(entity).Kind;
            if (kind is not (FortificationKind.Wire or FortificationKind.Minefield) || !isVisible(entity) ||
                !entities.TryGetComponent(entity, out SpatialPresence presence) || !entities.TryGetComponent(entity, out WorldTransform pose)) continue;
            (obstacles ??= []).Add(new(entity, presence.CreateEntry(entity, pose).Bounds, entities.TryGetComponent(entity, out ControllableEntity control) && control.Owner == player,
                kind == FortificationKind.Minefield, entities.TryGetComponent(entity, out Minefield mines) ? mines.Remaining : 0));
        }
        List<ClearingView>? clearing = null;
        foreach (EntityId engineer in entities.Query<ClearObstacleOrder, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            ClearObstacleOrder order = entities.GetComponent<ClearObstacleOrder>(engineer);
            if (order.Issuer != player) continue;
            WorldTransform pose = entities.GetComponent<WorldTransform>(engineer);
            float progress = order.Working ? Math.Clamp((tick - (float)order.StartedAtTick.Value) /
                (entities.HasComponent<Minefield>(order.Target) ? ObstacleClearing.MineTicks : ObstacleClearing.WireTicks), 0, 1) : -1;
            (clearing ??= []).Add(new(engineer, pose.Position, MathF.Abs(pose.Scale.Y), progress));
        }
        return obstacles is null && clearing is null ? Empty : new(obstacles ?? [], clearing ?? []);
    }

    /// <summary>The segment of another player under the pointer.</summary>
    public ObstacleView? Pick(Vector3 ground)
    {
        ObstacleView? found = null;
        float nearest = PickMeters * PickMeters;
        foreach (ObstacleView item in Obstacles)
        {
            if (item.IsOwn) continue;
            Vector3 near = Vector3.Clamp(ground, item.Bounds.Minimum, item.Bounds.Maximum);
            float distance = Vector2.DistanceSquared(new(near.X, near.Z), new(ground.X, ground.Z));
            if (distance < nearest) (nearest, found) = (distance, item);
        }
        return found;
    }

    /// <summary>A frame around every minefield, because the mines are hard to see, and what an engineer would do or does.</summary>
    public void Draw(DebugDraw draw, ObstacleView? hovered)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (ObstacleView item in Obstacles)
        {
            bool offered = hovered?.Entity == item.Entity;
            if (item.IsMinefield || offered) Frame(draw, item.Bounds, item.IsOwn ? OwnColor : ForeignColor);
            if (offered) draw.Label(item.Bounds.Center + Vector3.UnitY * 1.6f, ObstacleText.Offer(item), WorkColor);
        }
        foreach (ClearingView item in Clearing)
            draw.Label(item.Position + Vector3.UnitY * (item.Height * .5f + 1), ObstacleText.Work(item), WorkColor);
    }

    internal static void Frame(DebugDraw draw, in AxisAlignedBounds bounds, Vector4 color)
    {
        float height = bounds.Maximum.Y + .15f;
        Vector3 a = new(bounds.Minimum.X, height, bounds.Minimum.Z), b = new(bounds.Maximum.X, height, bounds.Minimum.Z),
            c = new(bounds.Maximum.X, height, bounds.Maximum.Z), d = new(bounds.Minimum.X, height, bounds.Maximum.Z);
        draw.Line(a, b, color);
        draw.Line(b, c, color);
        draw.Line(c, d, color);
        draw.Line(d, a, color);
    }
}

/// <summary>What the player reads about wire and mines.</summary>
public static class ObstacleText
{
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.ObstacleText", typeof(ObstacleText).Assembly);

    public static string Offer(in ObstacleView view) => Text(view.IsMinefield ? "ClearMines" : "CutWire");
    public static string Work(in ClearingView view) => view.Progress < 0 ? Text("OnTheWay") : Text("Clearing", (int)(view.Progress * 100));
    public static string Remaining(in ObstacleView view) => view.IsMinefield ? Text("Mines", view.Mines, Minefield.MinesPerSegment) : Text("Wire");

    private static string Text(string name, params object[] numbers) =>
        string.Format(CultureInfo.InvariantCulture, Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name, numbers);
}
