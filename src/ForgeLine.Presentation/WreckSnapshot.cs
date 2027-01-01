using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>A wreck that engineers can take apart.</summary>
/// <param name="Steel">What the wreck gives.</param>
/// <param name="Progress">The finished share.</param>
/// <param name="IsWorked">An own squad works on it now.</param>
public readonly record struct WreckView(EntityId Wreck, AxisAlignedBounds Bounds, double Steel, float Progress, bool IsWorked);

/// <summary>The wrecks with steel that the player sees.</summary>
public sealed record WreckSnapshot(IReadOnlyList<WreckView> Wrecks)
{
    private const float PickMeters = 1;
    private static readonly Vector4 WorkColor = new(.45f, .92f, .68f, .95f);
    public static WreckSnapshot Empty { get; } = new([]);

    /// <summary>Whether somebody works, and there is something to draw without a pointer.</summary>
    public bool HasWork
    {
        get
        {
            foreach (WreckView wreck in Wrecks) if (wreck.IsWorked) return true;
            return false;
        }
    }

    internal static WreckSnapshot Capture(EntityRegistry entities, UnitDefinitionCatalog units, PlayerId player, Func<EntityId, bool> isVisible)
    {
        if (entities.GetComponentCount<UnitWreckPresentationIdentity>() == 0) return Empty;
        HashSet<EntityId>? worked = null;
        foreach (EntityId engineer in entities.Query<RecoverWreckOrder>())
            if (entities.GetComponent<RecoverWreckOrder>(engineer) is { Working: true } order && order.Issuer == player) (worked ??= []).Add(order.Target);
        List<WreckView>? wrecks = null;
        foreach (EntityId wreck in entities.Query<UnitWreckPresentationIdentity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!WreckRecovery.CanRecover(entities, wreck) || !units.TryGet(entities.GetComponent<UnitWreckPresentationIdentity>(wreck).UnitId, out UnitDefinition? unit) ||
                WreckRecovery.SteelOf(unit!) is not (> 0 and var steel) || !isVisible(wreck)) continue;
            (wrecks ??= []).Add(new(wreck, WreckRecovery.BoundsOf(entities.GetComponent<WorldTransform>(wreck)), steel,
                entities.TryGetComponent(wreck, out WreckSalvage done) ? done.Progress : 0, worked?.Contains(wreck) == true));
        }
        return wrecks is null ? Empty : new(wrecks);
    }

    /// <summary>The wreck under the pointer.</summary>
    public WreckView? Pick(Vector3 ground)
    {
        WreckView? found = null;
        float nearest = PickMeters * PickMeters;
        foreach (WreckView item in Wrecks)
        {
            Vector3 near = Vector3.Clamp(ground, item.Bounds.Minimum, item.Bounds.Maximum);
            float distance = Vector2.DistanceSquared(new(near.X, near.Z), new(ground.X, ground.Z));
            if (distance < nearest) (nearest, found) = (distance, item);
        }
        return found;
    }

    public void Draw(DebugDraw draw, WreckView? hovered)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (WreckView item in Wrecks)
            if (item.IsWorked) draw.Label(item.Bounds.Center + Vector3.UnitY * 2.6f, WreckText.Work(item), WorkColor);
        if (hovered is not { } offer) return;
        ObstacleSnapshot.Frame(draw, offer.Bounds, WorkColor);
        draw.Label(offer.Bounds.Center + Vector3.UnitY * 3.4f, WreckText.Offer(offer), WorkColor);
    }
}

/// <summary>What the player reads about the recovery of wrecks.</summary>
public static class WreckText
{
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.WreckText", typeof(WreckText).Assembly);

    public static string Offer(in WreckView wreck) => Text("Offer", wreck.Steel);
    public static string Work(in WreckView wreck) => Text("Work", (int)(wreck.Progress * 100));

    private static string Text(string name, object number) =>
        string.Format(CultureInfo.InvariantCulture, Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name, number);
}
