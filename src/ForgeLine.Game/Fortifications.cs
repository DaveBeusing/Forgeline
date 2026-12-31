using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public enum FortificationKind : byte { None = 0, Trench = 1, Wall = 2, WeaponPosition = 3, Wire = 4, TankTrap = 5, Minefield = 6, Bunker = 7, AirDefencePosition = 8 }

/// <summary>Marks a structure of the field defences, from the start of construction on.</summary>
public readonly record struct Fortification(FortificationKind Kind)
{
    /// <summary>Segments of all kinds that one player may own, including those under construction.</summary>
    public const int MaximumPerPlayer = 128;

    /// <summary>Segments in one drawn line.</summary>
    public const int MaximumLineSegments = 16;

    /// <summary>Outside the building areas an own combat unit must stand this close.</summary>
    public const float TroopRadiusMeters = 60;

    /// <summary>Damage that infantry in a trench still takes.</summary>
    public const double TrenchDamageMultiplier = 0.6;

    /// <summary>Weapons only fire at these on an explicit order.</summary>
    public bool IsTargetedOnlyByOrder => !HasGun(Kind);

    /// <summary>Fires on its own and counts like a unit, not like an obstacle.</summary>
    public static bool HasGun(FortificationKind kind) => kind is FortificationKind.WeaponPosition or FortificationKind.AirDefencePosition;

    /// <summary>Lies in the ground or lets everybody through.</summary>
    public static bool IsPassable(FortificationKind kind) => kind is FortificationKind.Trench or FortificationKind.Wire or FortificationKind.Minefield;

    /// <summary>Stands on the border between two cells of the route search.</summary>
    public static bool IsOnBorder(FortificationKind kind) => kind is FortificationKind.Wall or FortificationKind.Wire or FortificationKind.TankTrap or FortificationKind.Minefield;

    public static FortificationKind KindOf(EntityRegistry entities, EntityId entity) =>
        entities.TryGetComponent(entity, out Fortification fortification) ? fortification.Kind : FortificationKind.None;

    public static bool IsPassable(EntityRegistry entities, EntityId entity) => IsPassable(KindOf(entities, entity));

    /// <summary>Too low or too open to stop a shot, to hide somebody or to give cover.</summary>
    public static bool IsLow(EntityRegistry entities, EntityId entity) =>
        KindOf(entities, entity) is var kind && (IsPassable(kind) || kind == FortificationKind.TankTrap);

    public static bool IsTrench(EntityRegistry entities, EntityId entity) =>
        entities.TryGetComponent(entity, out Fortification fortification) && fortification.Kind == FortificationKind.Trench;

    public static int CountOwnedBy(EntityRegistry entities, PlayerId player)
    {
        ArgumentNullException.ThrowIfNull(entities);
        int count = 0;
        foreach (EntityId entity in entities.Query<Fortification, ControllableEntity>())
            if (entities.GetComponent<ControllableEntity>(entity).Owner == player) count++;
        return count;
    }
}

/// <summary>Publishes the completed trenches as cover before orders and damage of the same tick use it.</summary>
public sealed class FieldCoverSystem(CoverMap cover) : ISimulationSystem
{
    private readonly List<BuiltCover> _trenches = [];

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        _trenches.Clear();
        foreach (EntityId entity in entities.Query<Fortification, CompletedBuilding>(QueryIterationOrder.StableByEntityIndex))
            if (Fortification.IsTrench(entities, entity) && entities.TryGetComponent(entity, out WorldTransform transform) &&
                entities.TryGetComponent(entity, out SpatialPresence presence))
                _trenches.Add(new(presence.CreateEntry(entity, transform).Bounds, Fortification.TrenchDamageMultiplier));
        cover.SetBuilt(_trenches);
    }
}
