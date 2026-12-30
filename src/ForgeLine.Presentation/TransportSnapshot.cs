using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>An own vehicle that carries squads.</summary>
/// <param name="Inside">Squads that ride in it.</param>
/// <param name="Expected">Squads on their way to it. Their places are taken.</param>
public readonly record struct CarrierView(EntityId Vehicle, Vector3 Position, float Height, int Inside, int Expected, int Capacity, bool IsSelected)
{
    public int Free => Math.Max(0, Capacity - Inside - Expected);
}

/// <summary>The own vehicles with room for squads and who is inside.</summary>
/// <param name="Summary">The places of all selected vehicles together, or nothing without such a vehicle.</param>
public sealed record TransportSnapshot(IReadOnlyList<CarrierView> Carriers, string Summary)
{
    private const float PickMeters = 4;
    private static readonly Vector4 Color = ForgeLineUiPalette.Ready with { W = .95f }, FullColor = ForgeLineUiPalette.Warning with { W = .95f };
    public static TransportSnapshot Empty { get; } = new([], "");

    internal static TransportSnapshot Capture(EntityRegistry entities, PlayerId player, IReadOnlyList<EntityId> selected)
    {
        if (entities.GetComponentCount<TroopCarrier>() == 0) return Empty;
        var carriers = new List<CarrierView>();
        foreach (EntityId vehicle in entities.Query<TroopCarrier, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.TryGetComponent(vehicle, out ControllableEntity control) || control.Owner != player ||
                entities.TryGetComponent(vehicle, out HealthState health) && health.IsDepleted) continue;
            WorldTransform pose = entities.GetComponent<WorldTransform>(vehicle);
            carriers.Add(new(vehicle, pose.Position, MathF.Abs(pose.Scale.Y), 0, 0, entities.GetComponent<TroopCarrier>(vehicle).Capacity, selected.Contains(vehicle)));
        }
        if (carriers.Count == 0) return Empty;
        foreach (EntityId squad in entities.Query<Passenger>()) Count(entities.GetComponent<Passenger>(squad).Vehicle, 1, 0);
        foreach (EntityId squad in entities.Query<BoardOrder>()) Count(entities.GetComponent<BoardOrder>(squad).Vehicle, 0, 1);
        int inside = 0, expected = 0, capacity = 0;
        foreach (CarrierView item in carriers)
            if (item.IsSelected) (inside, expected, capacity) = (inside + item.Inside, expected + item.Expected, capacity + item.Capacity);
        return new(carriers, capacity == 0 ? "" : TransportText.Places(inside, expected, capacity));

        void Count(EntityId vehicle, int riding, int coming)
        {
            int index = carriers.FindIndex(item => item.Vehicle == vehicle);
            if (index >= 0) carriers[index] = carriers[index] with { Inside = carriers[index].Inside + riding, Expected = carriers[index].Expected + coming };
        }
    }

    /// <summary>The vehicle under the pointer.</summary>
    public CarrierView? Pick(Vector3 ground)
    {
        CarrierView? found = null;
        float nearest = PickMeters * PickMeters;
        foreach (CarrierView item in Carriers)
        {
            float distance = Vector2.DistanceSquared(new(item.Position.X, item.Position.Z), new(ground.X, ground.Z));
            if (distance < nearest) (nearest, found) = (distance, item);
        }
        return found;
    }

    /// <summary>A badge above every vehicle that somebody rides in or walks to, and above the one that a click would board.</summary>
    public void Draw(DebugDraw draw, CarrierView? hovered)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (CarrierView item in Carriers)
        {
            bool offered = hovered?.Vehicle == item.Vehicle;
            if (!offered && !item.IsSelected && item.Inside + item.Expected == 0) continue;
            draw.Label(item.Position + Vector3.UnitY * (item.Height * .5f + 1), offered ? TransportText.Offer(item.Capacity - item.Free, item.Capacity)
                : TransportText.Places(item.Inside, item.Expected, item.Capacity), item.Free == 0 ? FullColor : Color);
        }
    }
}

/// <summary>What the player reads about vehicles that carry squads.</summary>
public static class TransportText
{
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.TransportText", typeof(TransportText).Assembly);

    public static string Places(int inside, int expected, int capacity) => expected == 0 ? Text("Inside", inside, capacity) : Text("Expected", inside, capacity, expected);
    public static string Offer(int taken, int capacity) => Text(taken >= capacity ? "Full" : "Board", taken, capacity);

    private static string Text(string name, params object[] numbers) =>
        string.Format(CultureInfo.InvariantCulture, Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name, numbers);
}
