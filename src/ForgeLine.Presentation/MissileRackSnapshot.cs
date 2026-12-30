using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>An own vehicle with a missile rack.</summary>
/// <param name="Loaded">How much of the next missile is loaded, or 0 when it does not load.</param>
/// <param name="Leaves">Whether it looks for a new position on its own.</param>
public readonly record struct MissileRackView(EntityId Vehicle, Vector3 Position, float Height, int Ready, int Size, float Loaded, bool Leaves, bool IsSelected);

/// <summary>What the player sees about the missiles of the own vehicles.</summary>
public sealed record MissileRackSnapshot(IReadOnlyList<MissileRackView> Vehicles)
{
    private static readonly Vector4 Color = new(.45f, .92f, .68f, .95f), EmptyColor = new(.95f, .8f, .4f, .95f);
    public static MissileRackSnapshot Empty { get; } = new([]);

    internal static MissileRackSnapshot Capture(EntityRegistry entities, WeaponCatalog weapons, PlayerId player, IReadOnlyList<EntityId> selected, SimulationTick tick)
    {
        if (entities.GetComponentCount<MissileRack>() == 0) return Empty;
        var vehicles = new List<MissileRackView>();
        foreach (EntityId vehicle in entities.Query<MissileRack, WeaponState>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.TryGetComponent(vehicle, out ControllableEntity control) || control.Owner != player ||
                entities.TryGetComponent(vehicle, out HealthState health) && health.IsDepleted) continue;
            WorldTransform pose = entities.GetComponent<WorldTransform>(vehicle);
            WeaponState weapon = entities.GetComponent<WeaponState>(vehicle);
            int size = weapons.GetRequired(weapon.WeaponId).MagazineSize;
            vehicles.Add(new(vehicle, pose.Position, MathF.Abs(pose.Scale.Y), weapon.MagazineInitialized ? weapon.MagazineShotsRemaining : size, size,
                MissileCarrierSystem.LoadedShare(entities, weapons, vehicle, tick), entities.GetComponent<MissileRack>(vehicle).Moves, selected.Contains(vehicle)));
        }
        return vehicles.Count == 0 ? Empty : new(vehicles);
    }

    /// <summary>A badge above every selected vehicle.</summary>
    public void Draw(DebugDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (MissileRackView item in Vehicles)
            if (item.IsSelected) draw.Label(item.Position + Vector3.UnitY * (item.Height * .5f + 1), MissileRackText.Of(item), item.Ready == 0 ? EmptyColor : Color);
    }
}

/// <summary>What the player reads about a missile rack.</summary>
public static class MissileRackText
{
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.MissileRackText", typeof(MissileRackText).Assembly);

    public static string Of(in MissileRackView rack) => rack.Leaves ? Text("Leaving", rack.Ready, rack.Size)
        : rack.Loaded > 0 ? Text("Loading", rack.Ready, rack.Size, (int)(rack.Loaded * 100)) : Text("Ready", rack.Ready, rack.Size);

    private static string Text(string name, params object[] numbers) =>
        string.Format(CultureInfo.InvariantCulture, Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name, numbers);
}
