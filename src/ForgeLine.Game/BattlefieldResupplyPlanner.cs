using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public static class BattlefieldResupplyPlanner
{
    public static bool TryIssueNearestProviderOrder(
        SimulationContext context,
        EntityId recipient,
        PlayerId owner,
        SimulationTick submittedAtTick,
        out EntityId providerEntity) =>
        TryIssueNearestProviderOrder(
            context,
            inventories: null,
            recipient,
            owner,
            submittedAtTick,
            BattlefieldSupplyResource.None,
            out providerEntity);

    public static bool TryIssueNearestProviderOrder(
        SimulationContext context,
        InventoryStore? inventories,
        EntityId recipient,
        PlayerId owner,
        SimulationTick submittedAtTick,
        BattlefieldSupplyResource requiredResources,
        out EntityId providerEntity) =>
        TryIssueNearestProviderOrder(context, inventories, recipient, owner, submittedAtTick, requiredResources, null, float.PositiveInfinity, out providerEntity);

    /// <param name="orders">All orders of this tick, kept up to date by the caller. Without them they are searched for each provider.</param>
    /// <param name="ownTripMeters">How far the recipient may drive to a provider. Further away only a Supply Truck can help.</param>
    internal static bool TryIssueNearestProviderOrder(
        SimulationContext context,
        InventoryStore? inventories,
        EntityId recipient,
        PlayerId owner,
        SimulationTick submittedAtTick,
        BattlefieldSupplyResource requiredResources,
        ResupplyOrderIndex? orders,
        float ownTripMeters,
        out EntityId providerEntity)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (inventories is null)
        {
            if (requiredResources != BattlefieldSupplyResource.None)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(requiredResources));
            }
        }
        else if (requiredResources == BattlefieldSupplyResource.None ||
                 (requiredResources & ~BattlefieldSupplyResource.All) != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(requiredResources));
        }

        providerEntity = EntityId.Invalid;

        if (!owner.IsSpecified ||
            !context.Entities.IsAlive(recipient) ||
            !context.Entities.TryGetComponent(
                recipient,
                out WorldTransform recipientTransform))
        {
            return false;
        }

        bool recipientCanReachProvider = false;
        int friendlyProviders = 0;
        int rejectedProviders = 0;
        ResupplyProviderRejection rejections = ResupplyProviderRejection.None;
        WorldTransform providerTransform = default;
        SupplyProvider selectedProvider = default;
        bool preferMobileProvider =
            ShouldPreferMobileProvider(
                context,
                recipient);
        int bestProviderRank =
            int.MaxValue;
        float bestDistanceSquared =
            float.PositiveInfinity;

        foreach (EntityId candidate in
                 context.Entities.Query<SupplyProvider>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            SupplyProvider provider = context.Entities.GetComponent<SupplyProvider>(candidate);
            if (provider.Owner != owner)
            {
                continue;
            }

            friendlyProviders++;
            ResupplyProviderRejection rejection = EvaluateProvider(
                context, inventories, candidate, recipient, provider, requiredResources, orders);
            if (rejection != ResupplyProviderRejection.None)
            {
                rejections |= rejection;
                rejectedProviders++;
                continue;
            }

            WorldTransform transform = context.Entities.GetComponent<WorldTransform>(candidate);
            float distanceSquared =
                HorizontalDistanceSquared(
                    recipientTransform.Position,
                    transform.Position);

            // Formation membership remains a mission commitment while an
            // individual waypoint is pending or has just completed. Nearby
            // transfers and support of that same formation need no reassignment.
            if (distanceSquared > provider.ResupplyRangeMeters * provider.ResupplyRangeMeters &&
                context.Entities.HasComponent<SupplyTruck>(candidate) &&
                context.Entities.TryGetComponent(candidate, out MovementGroupMember providerMember) &&
                context.Entities.IsAlive(providerMember.Group) &&
                (!context.Entities.TryGetComponent(recipient, out MovementGroupMember recipientMember) ||
                 recipientMember.Group != providerMember.Group))
            {
                rejections |= ResupplyProviderRejection.ProviderBusy;
                rejectedProviders++;
                continue;
            }

            if (distanceSquared > provider.ResupplyRangeMeters * provider.ResupplyRangeMeters &&
                context.Entities.TryGetComponent(candidate, out SupplyLoadingOrder loading) &&
                (loading.WaitReason == VehicleDockBlockReason.None ||
                 VehicleDockingService.HasExclusiveLoadingVisit(context.Entities, candidate)))
            {
                rejections |= ResupplyProviderRejection.ProviderBusy;
                rejectedProviders++;
                continue;
            }
            bool canReachProvider = distanceSquared <= ownTripMeters * ownTripMeters && CanReachProvider(
                context, inventories, recipient, distanceSquared, provider.ResupplyRangeMeters);
            if (!canReachProvider)
            {
                rejection = EvaluateRescueTravel(
                    context, inventories, candidate, recipient,
                    distanceSquared, provider.ResupplyRangeMeters, orders);
                if (rejection != ResupplyProviderRejection.None)
                {
                    rejections |= ResupplyProviderRejection.RecipientTravelUnavailable | rejection;
                    rejectedProviders++;
                    continue;
                }
            }

            int providerRank =
                preferMobileProvider &&
                !context.Entities.HasComponent<SupplyTruck>(
                    candidate)
                    ? 1
                    : 0;

            if (!providerEntity.IsValid ||
                providerRank < bestProviderRank ||
                (providerRank == bestProviderRank &&
                 (distanceSquared < bestDistanceSquared ||
                  (distanceSquared == bestDistanceSquared &&
                   candidate < providerEntity))))
            {
                providerEntity =
                    candidate;
                providerTransform =
                    transform;
                selectedProvider =
                    provider;
                bestProviderRank =
                    providerRank;
                bestDistanceSquared =
                    distanceSquared;
                recipientCanReachProvider = canReachProvider;
            }
        }

        var result = new ResupplyPlanningResult(
            context.Tick, friendlyProviders, rejectedProviders,
            friendlyProviders == 0 ? ResupplyProviderRejection.NoFriendlyProvider : rejections,
            providerEntity);
        if (context.Entities.HasComponent<ResupplyPlanningResult>(recipient))
        {
            context.Entities.SetComponent(recipient, result);
        }
        else
        {
            context.Entities.AddComponent(recipient, result);
        }

        if (!providerEntity.IsValid)
        {
            return false;
        }

        bool alreadyInProviderRange =
            bestDistanceSquared <=
            selectedProvider.ResupplyRangeMeters *
            selectedProvider.ResupplyRangeMeters;
        bool prioritizedMobileDelivery =
            preferMobileProvider &&
            !alreadyInProviderRange &&
            context.Entities.HasComponent<SupplyTruck>(
                providerEntity) &&
            CanPrioritizedMobileProviderTravel(
                context,
                inventories,
                providerEntity,
                recipient,
                bestDistanceSquared,
                selectedProvider.ResupplyRangeMeters,
                orders);

        if (!alreadyInProviderRange)
        {
            ClearFormationMovement(
                context,
                recipient);
        }

        if (prioritizedMobileDelivery)
        {
            recipientCanReachProvider =
                false;
        }

        BattlefieldSupplyResource requestedResources =
            requiredResources == BattlefieldSupplyResource.None
                ? BattlefieldSupplyResource.All
                : requiredResources;
        var resupplyOrder =
            new ResupplyOrder(
                providerEntity,
                submittedAtTick,
                context.Tick)
            {
                RequestedResources = requestedResources
            };

        if (context.Entities.HasComponent<ResupplyOrder>(
                recipient))
        {
            context.Entities.SetComponent(
                recipient,
                resupplyOrder);
        }
        else
        {
            context.Entities.AddComponent(
                recipient,
                resupplyOrder);
        }
        orders?.Set(recipient, providerEntity);

        if (alreadyInProviderRange)
        {
            return true;
        }

        if (recipientCanReachProvider)
        {
            VehicleDockingService.Suspend(context.Entities, recipient);
            Vector3 approachPosition =
                ResolveProviderApproachPosition(
                    recipientTransform.Position,
                    providerTransform.Position,
                    selectedProvider.ResupplyRangeMeters);

            SetMovementOrder(
                context,
                recipient,
                owner,
                approachPosition,
                submittedAtTick);
        }
        else
        {
            VehicleDockingService.Suspend(context.Entities, providerEntity);
            TacticalCommandUtilities.ClearMovementIntent(
                context,
                recipient);
            ClearFormationMovement(
                context,
                providerEntity);

            Vector3 providerApproachPosition =
                ResolveProviderApproachPosition(
                    providerTransform.Position,
                    recipientTransform.Position,
                    selectedProvider.ResupplyRangeMeters);

            MovementOrder movement = SetMovementOrder(
                context,
                providerEntity,
                owner,
                providerApproachPosition,
                submittedAtTick);
            SupplyRescueTravel.Assign(
                context, inventories, providerEntity, recipient, movement);
        }

        return true;
    }

    private static bool ShouldPreferMobileProvider(
        SimulationContext context,
        EntityId recipient)
    {
        if (!context.Entities.HasComponent<Combatant>(
                recipient) ||
            !context.Entities.TryGetComponent(
                recipient,
                out UnitSupplyPriority priority))
        {
            return false;
        }

        return priority.Priority is
            BattlefieldSupplyPriority.Critical or
            BattlefieldSupplyPriority.High;
    }

    internal static bool CanReachProvider(
        SimulationContext context,
        InventoryStore? inventories,
        EntityId recipient,
        float distanceSquared,
        float range)
    {
        if (distanceSquared <= range * range)
        {
            return true;
        }

        if (context.Entities.TryGetComponent(recipient, out SupplyMovementConstraint movement) &&
            !movement.CanMove)
        {
            return false;
        }

        if (inventories is null ||
            !context.Entities.TryGetComponent(recipient, out UnitFuelState fuel) ||
            fuel.ConsumptionPerMeter <= 0.0)
        {
            return true;
        }

        // This is only a direct-distance rejection bound. Navigation must still
        // establish a traversable route; passing it does not certify a detour.
        double requiredFuel = (MathF.Sqrt(distanceSquared) - range * 0.75f) * fuel.ConsumptionPerMeter;
        return inventories.Contains(fuel.InventoryId) &&
            inventories.GetAvailableQuantity(fuel.InventoryId, ResourceIds.Fuel) >= requiredFuel;
    }

    private static ResupplyProviderRejection EvaluateProvider(
        SimulationContext context,
        InventoryStore? inventories,
        EntityId candidate,
        EntityId recipient,
        in SupplyProvider provider,
        BattlefieldSupplyResource requiredResources,
        ResupplyOrderIndex? orders)
    {
        if (candidate == recipient)
        {
            return ResupplyProviderRejection.SelfSupply;
        }

        // A static depot is a docked fuel source for cargo vehicles, not a
        // remote battlefield-transfer shortcut. Immobile cargo uses mobile rescue.
        if (context.Entities.HasComponent<CargoTransport>(recipient) &&
            !context.Entities.HasComponent<SupplyTruck>(recipient) &&
            !context.Entities.HasComponent<SupplyTruck>(candidate))
            return ResupplyProviderRejection.ProviderBusy;

        if (!provider.Enabled)
        {
            return ResupplyProviderRejection.Disabled;
        }

        if (!context.Entities.HasComponent<WorldTransform>(candidate))
        {
            return ResupplyProviderRejection.MissingPosition;
        }

        if (context.Entities.TryGetComponent(candidate, out SupplyDepot depot) &&
            depot.State != SupplyDepotState.Operational)
        {
            return ResupplyProviderRejection.DepotNotOperational;
        }

        if (context.Entities.HasComponent<SupplyTruck>(candidate))
        {
            if (context.Entities.HasComponent<CargoTransportOrder>(candidate) ||
                AssaultSupplyEscort.Refuses(context, candidate, recipient)) return ResupplyProviderRejection.ProviderBusy;
            if (context.Entities.HasComponent<ResupplyOrder>(candidate))
            {
                return ResupplyProviderRejection.ProviderRefueling;
            }

            if (ServesAnother(context.Entities, orders, candidate, recipient)) return ResupplyProviderRejection.ProviderBusy;
        }

        if (inventories is null)
        {
            return ResupplyProviderRejection.None;
        }

        if (!inventories.Contains(provider.InventoryId))
        {
            return ResupplyProviderRejection.MissingInventory;
        }

        const double QuantityEpsilon = 0.000000001;
        ResupplyProviderRejection rejection = ResupplyProviderRejection.None;
        if (requiredResources.HasFlag(BattlefieldSupplyResource.Fuel) &&
            inventories.GetAvailableQuantity(provider.InventoryId, ResourceIds.Fuel) <= QuantityEpsilon)
        {
            rejection |= ResupplyProviderRejection.FuelStockUnavailable;
        }

        if (requiredResources.HasFlag(BattlefieldSupplyResource.Ammunition) &&
            inventories.GetAvailableQuantity(provider.InventoryId, ResourceIds.Ammunition) <= QuantityEpsilon)
        {
            rejection |= ResupplyProviderRejection.AmmunitionStockUnavailable;
        }

        return rejection;
    }

    private static bool CanPrioritizedMobileProviderTravel(
        SimulationContext context,
        InventoryStore? inventories,
        EntityId provider,
        EntityId recipient,
        float distanceSquared,
        float range,
        ResupplyOrderIndex? orders)
    {
        if (!context.Entities.HasComponent<SupplyTruck>(
                provider) ||
            !context.Entities.HasComponent<GroundMovement>(
                provider) ||
            VehicleDockingService.HasExclusiveLoadingVisit(context.Entities, provider) ||
            context.Entities.HasComponent<ResupplyOrder>(
                provider) ||
            SupplyRescueTravel.IsDeferred(
                context,
                inventories,
                provider,
                recipient) ||
            !CanReachProvider(
                context,
                inventories,
                provider,
                distanceSquared,
                range))
        {
            return false;
        }

        return !ServesAnother(context.Entities, orders, provider, recipient);
    }

    internal static bool CanProviderReachImmobileRecipient(
        SimulationContext context,
        InventoryStore? inventories,
        EntityId provider,
        EntityId recipient,
        float distanceSquared,
        float range,
        ResupplyOrderIndex? orders = null) =>
        EvaluateRescueTravel(context, inventories, provider, recipient, distanceSquared, range, orders) ==
        ResupplyProviderRejection.None;

    private static ResupplyProviderRejection EvaluateRescueTravel(
        SimulationContext context,
        InventoryStore? inventories,
        EntityId provider,
        EntityId recipient,
        float distanceSquared,
        float range,
        ResupplyOrderIndex? orders)
    {
        if (!context.Entities.HasComponent<SupplyTruck>(provider) ||
            !context.Entities.HasComponent<GroundMovement>(provider))
        {
            return ResupplyProviderRejection.ProviderNotMobile;
        }

        if (context.Entities.HasComponent<ResupplyOrder>(provider))
        {
            return ResupplyProviderRejection.ProviderRefueling;
        }

        if (SupplyRescueTravel.IsDeferred(context, inventories, provider, recipient))
        {
            return ResupplyProviderRejection.RouteRetryDeferred;
        }

        if (SupplyRescueTravel.HasUnrelatedMovement(context, provider, recipient))
        {
            return ResupplyProviderRejection.ProviderBusy;
        }

        // Propulsion uses UnitFuelState, never the SupplyTruck cargo inventory.
        if (!CanReachProvider(context, inventories, provider, distanceSquared, range))
        {
            return ResupplyProviderRejection.ProviderFuelUnavailable;
        }

        return ServesAnother(context.Entities, orders, provider, recipient)
            ? ResupplyProviderRejection.ProviderBusy : ResupplyProviderRejection.None;
    }

    private static bool ServesAnother(EntityRegistry entities, ResupplyOrderIndex? orders, EntityId provider, EntityId recipient)
    {
        if (orders is not null) return orders.ServesAnother(provider, recipient);
        foreach (EntityId other in entities.Query<ResupplyOrder>())
            if (other != recipient && entities.IsAlive(other) && entities.GetComponent<ResupplyOrder>(other).Provider == provider) return true;
        return false;
    }

    private static MovementOrder SetMovementOrder(
        SimulationContext context,
        EntityId entity,
        PlayerId owner,
        Vector3 destination,
        SimulationTick submittedAtTick)
    {
        var movementOrder =
            new MovementOrder(
                owner,
                destination,
                submittedAtTick,
                context.Tick);

        if (context.Entities.HasComponent<MovementOrder>(entity))
        {
            context.Entities.SetComponent(
                entity,
                movementOrder);
        }
        else
        {
            context.Entities.AddComponent(
                entity,
                movementOrder);
        }

        return movementOrder;
    }

    private static Vector3 ResolveProviderApproachPosition(
        Vector3 recipientPosition,
        Vector3 providerPosition,
        float resupplyRangeMeters)
    {
        Vector3 offset =
            recipientPosition -
            providerPosition;
        offset.Y = 0.0f;

        float distance =
            offset.Length();
        float approachRadius =
            MathF.Max(
                1.0f,
                resupplyRangeMeters * 0.75f);

        if (distance <=
            resupplyRangeMeters)
        {
            return recipientPosition;
        }

        Vector3 direction =
            distance > 0.0001f
                ? offset / distance
                : Vector3.UnitZ;

        return providerPosition +
            direction * approachRadius;
    }

    private static void ClearFormationMovement(
        SimulationContext context,
        EntityId entity)
    {
        TacticalCommandUtilities.RemoveIfPresent<
            MovementGroupMember>(
                context,
                entity);
        TacticalCommandUtilities.RemoveIfPresent<
            FormationMovementConstraint>(
                context,
                entity);
        TacticalCommandUtilities.RemoveIfPresent<
            NavigationPendingPath>(
                context,
                entity);
        TacticalCommandUtilities.RemoveIfPresent<
            NavigationRouteState>(
                context,
                entity);
        TacticalCommandUtilities.RemoveIfPresent<
            NavigationFailureState>(
                context,
                entity);
    }

    private static float HorizontalDistanceSquared(
        Vector3 left,
        Vector3 right)
    {
        float x =
            left.X - right.X;
        float z =
            left.Z - right.Z;
        return x * x + z * z;
    }
}
