using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Wire, mines or a solid obstacle that the player knows and sees.</summary>
/// <param name="Mines">Mines that are left, or 0 for everything else.</param>
/// <param name="IsSolid">A wall, a tank trap, a weapon position or a bunker. Only a charge opens it.</param>
public readonly record struct ObstacleView(EntityId Entity, AxisAlignedBounds Bounds, bool IsOwn, bool IsMinefield, int Mines, bool IsSolid = false);

/// <summary>An own squad that clears obstacles or sets a charge.</summary>
/// <param name="Progress">Share of the current segment, or a negative number on the way there.</param>
public readonly record struct ClearingView(EntityId Engineer, Vector3 Position, float Height, float Progress, bool SetsCharge = false);

/// <summary>What the player sees of obstacles, and the own squads that open them.</summary>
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
            bool solid = ObstacleClearing.IsSolid(kind), own = entities.TryGetComponent(entity, out ControllableEntity control) && control.Owner == player;
            // Nobody opens an own wall.
            if (!(kind is FortificationKind.Wire or FortificationKind.Minefield || solid && !own) || !isVisible(entity) ||
                !entities.TryGetComponent(entity, out SpatialPresence presence) || !entities.TryGetComponent(entity, out WorldTransform pose)) continue;
            (obstacles ??= []).Add(new(entity, presence.CreateEntry(entity, pose).Bounds, own,
                kind == FortificationKind.Minefield, entities.TryGetComponent(entity, out Minefield mines) ? mines.Remaining : 0, solid));
        }
        List<ClearingView>? clearing = null;
        foreach (EntityId engineer in entities.Query<ClearObstacleOrder, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            ClearObstacleOrder order = entities.GetComponent<ClearObstacleOrder>(engineer);
            if (order.Issuer != player) continue;
            WorldTransform pose = entities.GetComponent<WorldTransform>(engineer);
            float progress = order.Working ? Math.Clamp((tick - (float)order.StartedAtTick.Value) /
                ObstacleClearing.WorkTicks(entities, engineer, order.Target), 0, 1) : -1;
            (clearing ??= []).Add(new(engineer, pose.Position, MathF.Abs(pose.Scale.Y), progress, entities.HasComponent<AssaultKitState>(engineer)));
        }
        return obstacles is null && clearing is null ? Empty : new(obstacles ?? [], clearing ?? []);
    }

    /// <summary>The obstacle of another player under the pointer.</summary>
    /// <param name="ground">Where the pointer meets the ground.</param>
    /// <param name="charges">Whether somebody has a charge for solid obstacles.</param>
    public ObstacleView? Pick(Vector3 ground, bool charges = false)
    {
        ObstacleView? found = null;
        float nearest = PickMeters * PickMeters;
        foreach (ObstacleView item in Obstacles)
        {
            if (item.IsOwn || item.IsSolid && !charges) continue;
            Vector3 near = Vector3.Clamp(ground, item.Bounds.Minimum, item.Bounds.Maximum);
            float distance = Vector2.DistanceSquared(new(near.X, near.Z), new(ground.X, ground.Z));
            if (distance < nearest) (nearest, found) = (distance, item);
        }
        return found;
    }

    /// <summary>A frame around every minefield, because the mines are hard to see, and what an engineer would do or does.</summary>
    public void Draw(DebugDraw draw, ObstacleView? hovered, bool charges = false)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (ObstacleView item in Obstacles)
        {
            bool offered = hovered?.Entity == item.Entity;
            if (item.IsMinefield || offered) Frame(draw, item.Bounds, item.IsOwn ? OwnColor : ForeignColor);
            if (offered) draw.Label(item.Bounds.Center + Vector3.UnitY * 1.6f, ObstacleText.Offer(item, charges), WorkColor);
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

    /// <param name="view">The obstacle.</param>
    /// <param name="charges">Only squads with charges are selected, or it takes one.</param>
    public static string Offer(in ObstacleView view, bool charges = false) => Text(charges || view.IsSolid ? "SetCharge" : view.IsMinefield ? "ClearMines" : "CutWire");
    public static string Work(in ClearingView view) => view.Progress < 0 ? Text(view.SetsCharge ? "OnTheWayWithCharge" : "OnTheWay") : Text(view.SetsCharge ? "SettingCharge" : "Clearing", (int)(view.Progress * 100));
    public static string Remaining(in ObstacleView view) => view.IsMinefield ? Text("Mines", view.Mines, Minefield.MinesPerSegment) : Text(view.IsSolid ? "Solid" : "Wire");

    private static string Text(string name, params object[] numbers) =>
        string.Format(CultureInfo.InvariantCulture, Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name, numbers);
}
