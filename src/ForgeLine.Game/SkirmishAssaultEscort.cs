using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>
/// Marks a supply truck that travels with one gun or with advancing infantry and serves nobody else.
/// One truck load covers the rest of the route for a gun or the whole route for several squads.
/// </summary>
internal readonly record struct AssaultSupplyEscort(
    EntityId Charge,
    double MaximumRecipientFuelCapacity,
    float RangeMeters)
{
    public bool Accepts(SimulationContext context, EntityId provider, EntityId recipient) =>
        (!Charge.IsValid || recipient == Charge) &&
        context.Entities.TryGetComponent(recipient, out UnitFuelState fuel) &&
        fuel.Capacity <= MaximumRecipientFuelCapacity &&
        context.Entities.TryGetComponent(provider, out WorldTransform from) &&
        context.Entities.TryGetComponent(recipient, out WorldTransform to) &&
        VehicleDockPose.HorizontalDistanceSquared(from.Position, to.Position) <= RangeMeters * RangeMeters;

    public static bool Refuses(SimulationContext context, EntityId provider, EntityId recipient) =>
        context.Entities.TryGetComponent(provider, out AssaultSupplyEscort escort) &&
        !escort.Accepts(context, provider, recipient);
}

public sealed partial class SkirmishOpponentSystem
{
    private const double EscortRecipientFuelCapacity = 20.0;
    private const float EscortServiceRangeMeters = 250.0f;
    private const float EscortStartDistanceMeters = 400.0f;
    private const float EscortFollowDistanceMeters = 24.0f;
    private const float EscortedRangeMeters = 80.0f;
    private const double EscortedFuelThreshold = 0.65;
    private const double EscortedGunFuelThreshold = 0.30;
    private const int EscortMinimumSquads = 2;
    private const int EscortMinimumTrucks = 2;

    // Neither a gun nor infantry can cross the map on one tank filling, and trucks on call are
    // usually busy elsewhere. The gun comes first, because only heavy units can win the match.
    private void MaintainAssaultSupplyEscort(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned)
    {
        EntityId gunEscort = EntityId.Invalid;
        EntityId squadEscort = EntityId.Invalid;
        int trucks = 0;
        foreach (EntityId unit in owned.Units)
        {
            if (!context.Entities.HasComponent<SupplyTruck>(unit)) continue;
            trucks++;
            if (!context.Entities.TryGetComponent(unit, out AssaultSupplyEscort escort)) continue;
            if (escort.Charge.IsValid) gunEscort = unit;
            else squadEscort = unit;
        }

        bool hasGun = TryFindAdvancingGun(context, controller, owned, out EntityId gun);
        if (hasGun && gunEscort.IsValid &&
            context.Entities.GetComponent<AssaultSupplyEscort>(gunEscort).Charge != gun)
        {
            context.Entities.SetComponent(gunEscort,
                new AssaultSupplyEscort(gun, double.PositiveInfinity, EscortServiceRangeMeters));
        }

        MaintainEscort(context, controller, owned, gunEscort, hasGun,
            hasGun ? context.Entities.GetComponent<WorldTransform>(gun).Position : default,
            new AssaultSupplyEscort(gun, double.PositiveInfinity, EscortServiceRangeMeters),
            trucks >= EscortMinimumTrucks);

        bool hasSquads = TryFindAdvancingSquads(context, controller, owned, out Vector3 squads);
        MaintainEscort(context, controller, owned, squadEscort, hasSquads, squads,
            new AssaultSupplyEscort(EntityId.Invalid, EscortRecipientFuelCapacity, EscortServiceRangeMeters),
            trucks >= (hasGun ? EscortMinimumTrucks + 1 : EscortMinimumTrucks));
    }

    private void MaintainEscort(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        EntityId escort,
        bool needed,
        Vector3 destination,
        AssaultSupplyEscort assignment,
        bool fleetSuffices)
    {
        if (escort.IsValid && (!needed || !CanEscort(context, escort, minimumCargoShare: 0.15)))
        {
            context.Entities.RemoveComponent<AssaultSupplyEscort>(escort);
            escort = EntityId.Invalid;
        }

        if (!needed) return;

        if (!escort.IsValid)
        {
            if (!fleetSuffices || !TrySelectAssaultEscort(context, owned, destination, out escort)) return;
            if (context.Entities.TryGetComponent(escort, out SupplyRescueAssignment rescue))
                SupplyRescueTravel.Release(context, escort, rescue.Recipient);
            context.Entities.AddComponent(escort, assignment);
        }

        if (HasNearbyRecipient(context, escort) ||
            HorizontalDistanceSquared(context.Entities.GetComponent<WorldTransform>(escort).Position, destination) <=
                EscortFollowDistanceMeters * EscortFollowDistanceMeters ||
            TacticalCommandUtilities.TryGetMovementIntent(context, escort, out MovementOrder movement) &&
            HorizontalDistanceSquared(movement.WorldTarget, destination) <=
                EscortFollowDistanceMeters * EscortFollowDistanceMeters)
        {
            return;
        }

        new MoveEntitiesCommand(controller.Player, [escort], destination, context.Tick).Execute(context);
    }

    private static bool TryFindAdvancingGun(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        out EntityId gun)
    {
        gun = EntityId.Invalid;
        if (!owned.DeepOffensiveCommitted) return false;

        float farthest = float.NegativeInfinity;
        foreach ((EntityId unit, UnitId type) in owned.UnitByEntity)
        {
            if (!UnitRoles.Is(type, UnitRole.Artillery) ||
                !context.Entities.TryGetComponent(unit, out WorldTransform transform) ||
                IsNearHome(controller, transform.Position) && !HasDeparted(context, controller, unit))
            {
                continue;
            }

            float distance = HorizontalDistanceSquared(transform.Position, controller.HomePosition);
            if (distance < farthest || distance == farthest && unit.CompareTo(gun) > 0) continue;
            farthest = distance;
            gun = unit;
        }

        return gun.IsValid;
    }

    private static bool IsEscorted(SimulationContext context, OwnedState owned, EntityId squad)
    {
        foreach (EntityId unit in owned.Units)
        {
            if (context.Entities.HasComponent<AssaultSupplyEscort>(unit) &&
                HorizontalDistanceSquared(
                    context.Entities.GetComponent<WorldTransform>(unit).Position,
                    context.Entities.GetComponent<WorldTransform>(squad).Position) <= EscortedRangeMeters * EscortedRangeMeters)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindAdvancingSquads(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        out Vector3 center)
    {
        center = default;
        if (!owned.DeepOffensiveCommitted) return false;

        int best = 0;
        foreach (EntityId leader in owned.CombatUnits)
        {
            if (!IsAdvancingSquad(context, controller, owned, leader)) continue;
            int count = 0;
            Vector3 sum = Vector3.Zero;
            foreach (EntityId member in owned.CombatUnits)
            {
                if (!IsAdvancingSquad(context, controller, owned, member) || !AreWithinGroupRange(context, leader, member)) continue;
                sum += context.Entities.GetComponent<WorldTransform>(member).Position;
                count++;
            }

            if (count <= best) continue;
            best = count;
            center = sum / count;
        }

        return best >= EscortMinimumSquads;
    }

    private static bool IsAdvancingSquad(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        EntityId unit) =>
        owned.UnitByEntity.TryGetValue(unit, out UnitId type) && UnitRoles.Is(type, UnitRole.LineInfantry) &&
        context.Entities.TryGetComponent(unit, out WorldTransform transform) &&
        HorizontalDistanceSquared(transform.Position, controller.HomePosition) >
            EscortStartDistanceMeters * EscortStartDistanceMeters;

    private bool TrySelectAssaultEscort(
        SimulationContext context,
        OwnedState owned,
        Vector3 squads,
        out EntityId selected)
    {
        selected = EntityId.Invalid;
        EntityId scout = ResolveReconReserveScout(context, owned);
        float nearest = float.PositiveInfinity;
        foreach (EntityId unit in owned.Units)
        {
            if (!context.Entities.HasComponent<SupplyTruck>(unit) ||
                context.Entities.HasComponent<ResupplyOrder>(unit) ||
                context.Entities.HasComponent<SupplyLoadingOrder>(unit) ||
                context.Entities.HasComponent<VehicleDockVisit>(unit) ||
                IsProtectingReconScout(context, unit, scout) ||
                !CanEscort(context, unit, minimumCargoShare: 0.5) ||
                context.Entities.HasComponent<AssaultSupplyEscort>(unit) ||
                HasNearbyRecipient(context, unit))
            {
                continue;
            }

            float distance = HorizontalDistanceSquared(
                context.Entities.GetComponent<WorldTransform>(unit).Position, squads);
            if (distance >= nearest) continue;
            nearest = distance;
            selected = unit;
        }

        return selected.IsValid;
    }

    private bool CanEscort(SimulationContext context, EntityId unit, double minimumCargoShare) =>
        context.Entities.TryGetComponent(unit, out SupplyTruck truck) &&
        _inventories.GetAvailableQuantity(truck.InventoryId, ResourceIds.Fuel) >= truck.FuelTarget * minimumCargoShare &&
        (!context.Entities.TryGetComponent(unit, out UnitFuelState propulsion) ||
         _inventories.Contains(propulsion.InventoryId) &&
         _inventories.GetQuantity(propulsion.InventoryId, ResourceIds.Fuel) >= propulsion.Capacity * 0.35);

    private static bool HasNearbyRecipient(SimulationContext context, EntityId provider)
    {
        float range = context.Entities.GetComponent<SupplyProvider>(provider).ResupplyRangeMeters;
        Vector3 position = context.Entities.GetComponent<WorldTransform>(provider).Position;
        foreach (EntityId recipient in context.Entities.Query<ResupplyOrder>())
        {
            if (context.Entities.GetComponent<ResupplyOrder>(recipient).Provider == provider &&
                HorizontalDistanceSquared(context.Entities.GetComponent<WorldTransform>(recipient).Position, position) <= range * range)
            {
                return true;
            }
        }

        return false;
    }
}
