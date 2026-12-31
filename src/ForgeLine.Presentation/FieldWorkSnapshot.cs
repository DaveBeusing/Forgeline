using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>An own field defence on which somebody could work.</summary>
/// <param name="IsSite">It is not finished yet.</param>
/// <param name="CanCamouflage">It has no nets yet, and nets would suit it.</param>
public readonly record struct FieldWorkPlace(EntityId Entity, AxisAlignedBounds Bounds, bool IsSite, bool IsDamaged, bool CanCamouflage)
{
    /// <summary>What the selected units would do here on a click, or null.</summary>
    /// <param name="engineer">There is an engineer among them.</param>
    /// <param name="builder">There is somebody among them who can build.</param>
    /// <param name="onlyEngineers">Everybody can put up nets. Others would rather go into the position.</param>
    public FieldWorkKind? Offer(bool engineer, bool builder, bool onlyEngineers) =>
        IsSite ? builder ? FieldWorkKind.Build : null
        : IsDamaged && engineer ? FieldWorkKind.Repair
        : CanCamouflage && onlyEngineers ? FieldWorkKind.Camouflage : null;
}

public enum FieldWorkStatus { NeedsBuilder, BuilderComes, Building, Repairing, NoSteel, Camouflaging, NoAmmunition, NoPower }

/// <summary>What happens at one place.</summary>
/// <param name="Progress">The finished share.</param>
public readonly record struct FieldWorkView(Vector3 Position, FieldWorkStatus Status, float Progress);

/// <summary>The own field defences that are built, repaired or camouflaged, and those that could be.</summary>
public sealed record FieldWorkSnapshot(IReadOnlyList<FieldWorkPlace> Places, IReadOnlyList<FieldWorkView> Work)
{
    private const float PickMeters = 1;
    /// <summary>A long line of waiting segments needs only one label for this distance.</summary>
    private const float LabelMeters = 24;
    private static readonly Vector4 WaitingColor = new(.98f, .72f, .3f, .95f), WorkColor = new(.45f, .92f, .68f, .95f);
    public static FieldWorkSnapshot Empty { get; } = new([], []);

    internal static FieldWorkSnapshot Capture(EntityRegistry entities, PlayerId player)
    {
        if (entities.GetComponentCount<Fortification>() == 0) return Empty;
        var crews = new Dictionary<EntityId, FieldWorkOrder>();
        foreach (EntityId unit in entities.Query<FieldWorkOrder>(QueryIterationOrder.StableByEntityIndex))
        {
            FieldWorkOrder order = entities.GetComponent<FieldWorkOrder>(unit);
            if (order.Issuer == player && (!crews.TryGetValue(order.Target, out FieldWorkOrder known) || order.Working && !known.Working)) crews[order.Target] = order;
        }
        List<FieldWorkPlace>? places = null;
        List<FieldWorkView>? work = null;
        foreach (EntityId entity in entities.Query<Fortification, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.TryGetComponent(entity, out ControllableEntity control) || control.Owner != player || !entities.TryGetComponent(entity, out SpatialPresence presence)) continue;
            WorldTransform pose = entities.GetComponent<WorldTransform>(entity);
            bool isSite = entities.TryGetComponent(entity, out ConstructionSite site), damaged = !isSite && FieldWork.CanRepair(entities, entity, player), bare = !isSite && FieldWork.CanCamouflage(entities, entity, player);
            FieldWorkStatus? trouble = isSite ? null : TroubleOf(entities, entity);
            if (trouble is { } reason) (work ??= []).Add(new(pose.Position, reason, 0));
            if (!isSite && !damaged && !bare) continue;
            (places ??= []).Add(new(entity, presence.CreateEntry(entity, pose).Bounds, isSite, damaged, bare));
            bool ordered = crews.TryGetValue(entity, out FieldWorkOrder order);
            FieldWorkView? view = isSite ? new(pose.Position, ordered ? order.Working ? FieldWorkStatus.Building : FieldWorkStatus.BuilderComes : FieldWorkStatus.NeedsBuilder, site.Progress)
                : !ordered || !order.Working ? null
                : order.Kind == FieldWorkKind.Camouflage ? new(pose.Position, FieldWorkStatus.Camouflaging, entities.TryGetComponent(entity, out CamouflageNets nets) ? nets.Progress : 0)
                : new(pose.Position, order.Unpaid ? FieldWorkStatus.NoSteel : FieldWorkStatus.Repairing, entities.TryGetComponent(entity, out HealthState health) ? (float)health.Fraction : 0);
            if (view is { } shown && !(shown.Status <= FieldWorkStatus.BuilderComes && work is not null && IsLabelled(work, shown))) (work ??= []).Add(shown);
        }
        return places is null ? Empty : new(places, work ?? []);
    }

    /// <summary>Why the gun of a position stays silent or does not reach as far as it could.</summary>
    private static FieldWorkStatus? TroubleOf(EntityRegistry entities, EntityId position) =>
        !entities.HasComponent<WeaponState>(position) ? null
        : entities.TryGetComponent(position, out UnitSupplyState supply) && supply.Status == BattlefieldSupplyStatus.Unsupplied ? FieldWorkStatus.NoAmmunition
        : RadarOperation.AimsBySight(entities, position) ? FieldWorkStatus.NoPower : null;

    private static bool IsLabelled(List<FieldWorkView> work, in FieldWorkView view)
    {
        foreach (FieldWorkView other in work)
            if (other.Status == view.Status && Vector3.DistanceSquared(other.Position, view.Position) < LabelMeters * LabelMeters) return true;
        return false;
    }

    /// <summary>The own field defence under the pointer.</summary>
    public FieldWorkPlace? Pick(Vector3 ground)
    {
        FieldWorkPlace? found = null;
        float nearest = PickMeters * PickMeters;
        foreach (FieldWorkPlace item in Places)
        {
            Vector3 near = Vector3.Clamp(ground, item.Bounds.Minimum, item.Bounds.Maximum);
            float distance = Vector2.DistanceSquared(new(near.X, near.Z), new(ground.X, ground.Z));
            if (distance < nearest) (nearest, found) = (distance, item);
        }
        return found;
    }

    public void Draw(DebugDraw draw, (FieldWorkPlace Place, FieldWorkKind Kind)? hovered)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (FieldWorkView item in Work)
            draw.Label(item.Position + Vector3.UnitY * 2.6f, FieldWorkText.Status(item), item.Status is FieldWorkStatus.NeedsBuilder or FieldWorkStatus.NoSteel or FieldWorkStatus.NoAmmunition or FieldWorkStatus.NoPower ? WaitingColor : WorkColor);
        if (hovered is not { } offer) return;
        ObstacleSnapshot.Frame(draw, offer.Place.Bounds, WorkColor);
        draw.Label(offer.Place.Bounds.Center + Vector3.UnitY * 3.4f, FieldWorkText.Offer(offer.Kind), WorkColor);
    }
}

/// <summary>What the player reads about work on field defences.</summary>
public static class FieldWorkText
{
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.FieldWorkText", typeof(FieldWorkText).Assembly);

    public static string Offer(FieldWorkKind kind) => Text("Offer" + kind);
    public static string Status(in FieldWorkView view) => Text(view.Status.ToString(), (int)(view.Progress * 100));

    public static string AirRange(float meters) => Text("AirRange", (int)meters);
    public static string AirRangeBySight(float meters) => Text("AirRangeBySight", (int)meters);
    public static string NoAirCover => Text("NoAirCover");

    private static string Text(string name, params object[] numbers) =>
        string.Format(CultureInfo.InvariantCulture, Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name, numbers);
}
