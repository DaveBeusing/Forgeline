using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public readonly record struct AutomaticResupplyDecisionMetrics(
    int EvaluatedUnits,
    int LowSupplyUnits,
    int ActiveResupplyOrders,
    int OrdersIssuedThisTick,
    int ProviderUnavailableThisTick,
    ulong TotalOrdersIssued,
    ulong TotalProviderUnavailable);

public sealed class AutomaticResupplyDecisionSystem : ISimulationSystem
{
    private readonly InventoryStore _inventories;
    private readonly ResupplyOrderIndex _orders = new();
    private readonly List<ResupplyCandidate> _candidates = new();
    private readonly List<EntityId> _rescueProviders = new();
    private readonly List<ProviderPlace> _providerPlaces = new();
    private ulong _totalOrdersIssued;
    private ulong _totalProviderUnavailable;

    private const float MaximumOwnTripMeters = 800;
    private readonly HashSet<PlayerId> _computerPlayers = [];

    public AutomaticResupplyDecisionSystem(
        InventoryStore inventories)
    {
        _inventories = inventories ??
            throw new ArgumentNullException(nameof(inventories));
    }

    public SimulationPhase Phase =>
        SimulationPhase.AiDecisions;

    public AutomaticResupplyDecisionMetrics Metrics
    {
        get;
        private set;
    }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        RefreshRescueAssignments(context);
        _orders.Rebuild(context.Entities);
        _candidates.Clear();
        GatherProviderPlaces(context.Entities);
        _computerPlayers.Clear();
        foreach (EntityId controller in context.Entities.Query<SkirmishOpponentController>())
            _computerPlayers.Add(context.Entities.GetComponent<SkirmishOpponentController>(controller).Player);

        foreach (EntityId entity in
                 context.Entities.Query<
                     AutomaticResupplyPolicy,
                     ControllableEntity>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            BattlefieldSupplyPriority priority =
                context.Entities.TryGetComponent(
                    entity,
                    out UnitSupplyPriority configuredPriority)
                    ? configuredPriority.Priority
                    : BattlefieldSupplyPriority.Normal;

            _candidates.Add(
                new ResupplyCandidate(
                    entity,
                    priority,
                    DistanceSquaredToNearestProvider(
                        context.Entities,
                        entity)));
        }

        _candidates.Sort(
            static (left, right) =>
            {
                int priority =
                    left.Priority.CompareTo(
                        right.Priority);

                if (priority != 0)
                {
                    return priority;
                }

                // Serving the nearest unit first keeps deliveries short. By entity
                // order, trucks would drive past stranded units to distant ones.
                int distance =
                    left.ProviderDistanceSquared.CompareTo(
                        right.ProviderDistanceSquared);

                return distance != 0
                    ? distance
                    : left.Entity.CompareTo(
                        right.Entity);
            });

        int lowSupply = 0;
        int activeOrders = 0;
        int issued = 0;
        int unavailable = 0;

        for (int index = 0;
             index < _candidates.Count;
             index++)
        {
            EntityId entity =
                _candidates[index].Entity;

            if (!context.Entities.IsAlive(entity) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out AutomaticResupplyPolicy policy) ||
                !policy.Enabled ||
                !context.Entities.TryGetComponent(
                    entity,
                    out ControllableEntity controllable) ||
                !controllable.IsControllable ||
                // A truck in range serves a squad in a building. It never gives up the building by itself.
                context.Entities.HasComponent<Garrison>(entity) || context.Entities.HasComponent<Passenger>(entity) || context.Entities.HasComponent<BoardOrder>(entity) || context.Entities.HasComponent<ReinforceOrder>(entity) || context.Entities.HasComponent<ClearObstacleOrder>(entity) || context.Entities.HasComponent<RecoverWreckOrder>(entity) || context.Entities.HasComponent<FieldWorkOrder>(entity) || context.Entities.HasComponent<UnloadOrder>(entity) || context.Entities.HasComponent<GarrisonOrder>(entity))
            {
                continue;
            }

            // Cargo propulsion refueling is owned by the docking service.
            // Only an unserviceable truck may request existing mobile battlefield rescue.
            if (context.Entities.HasComponent<CargoTransport>(entity) &&
                !context.Entities.HasComponent<SupplyTruck>(entity) &&
                (!context.Entities.TryGetComponent(entity, out CargoFuelServiceState fuelService) ||
                 fuelService.Phase != CargoFuelServicePhase.AwaitingFuelRescue) &&
                !context.Entities.HasComponent<ResupplyOrder>(entity))
                continue;
            if (context.Entities.TryGetComponent(entity, out CargoFuelServiceState activeFuelService) &&
                activeFuelService.Phase != CargoFuelServicePhase.AwaitingFuelRescue)
                continue;

            bool needsAmmunition =
                !context.Entities.HasComponent<CargoTransport>(entity) &&
                NeedsAmmunition(
                    context.Entities,
                    entity,
                    policy.AmmunitionThreshold);
            bool needsFuel =
                (NeedsFuel(
                     context.Entities,
                     entity,
                     policy.FuelThreshold) ||
                 CargoDeliveryFuelPolicy.RequiresRefueling(
                     context.Entities,
                     _inventories,
                     entity)) &&
                !CargoDeliveryFuelPolicy.ShouldDeferRefueling(
                    context.Entities, _inventories, entity);

            if (!needsAmmunition &&
                !needsFuel)
            {
                ClearResupplyIntentIfPresent(
                    context,
                    entity);
                _orders.Remove(entity);
                MarkResupplyRequested(
                    context,
                    entity,
                    requested: false);
                continue;
            }

            lowSupply++;

            BattlefieldSupplyResource requiredResources =
                BattlefieldSupplyResource.None;

            if (needsFuel)
            {
                requiredResources |=
                    BattlefieldSupplyResource.Fuel;
            }

            if (needsAmmunition)
            {
                requiredResources |=
                    BattlefieldSupplyResource.Ammunition;
            }

            if (context.Entities.TryGetComponent(
                    entity,
                    out ResupplyOrder activeOrder))
            {
                if (CanContinueWithProvider(
                        context,
                        entity,
                        controllable.Owner,
                        activeOrder.Provider,
                        requiredResources))
                {
                    activeOrders++;
                    MarkResupplyRequested(
                        context,
                        entity,
                        requested: true);
                    continue;
                }

                ClearResupplyIntentIfPresent(
                    context,
                    entity);
                _orders.Remove(entity);
            }

            if (BattlefieldResupplyPlanner.TryIssueNearestProviderOrder(
                    context,
                    _inventories,
                    entity,
                    controllable.Owner,
                    context.Tick,
                    requiredResources,
                    _orders,
                    OwnTripMeters(context.Entities, entity, controllable.Owner),
                    out _))
            {
                issued++;
                activeOrders++;
                _totalOrdersIssued++;
                MarkResupplyRequested(
                    context,
                    entity,
                    requested: true);
            }
            else
            {
                unavailable++;
                _totalProviderUnavailable++;
                MarkResupplyRequested(
                    context,
                    entity,
                    requested: false);
            }
        }

        Metrics =
            new AutomaticResupplyDecisionMetrics(
                _candidates.Count,
                lowSupply,
                activeOrders,
                issued,
                unavailable,
                _totalOrdersIssued,
                _totalProviderUnavailable);
    }

    private void RefreshRescueAssignments(SimulationContext context)
    {
        _rescueProviders.Clear();
        foreach (EntityId provider in context.Entities.Query<SupplyRescueAssignment>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            _rescueProviders.Add(provider);
        }

        foreach (EntityId provider in _rescueProviders)
        {
            if (!context.Entities.TryGetComponent(provider, out SupplyRescueAssignment assignment))
            {
                continue;
            }

            if (!context.Entities.IsAlive(assignment.Recipient) ||
                !context.Entities.TryGetComponent(assignment.Recipient, out ResupplyOrder order) ||
                order.Provider != provider)
            {
                SupplyRescueTravel.Release(context, provider, assignment.Recipient);
                continue;
            }

            // Both deliberate and automatic rescue orders use real current stock.
            // The provider need not itself have an automatic resupply policy.
            SupplyRescueTravel.RefreshBudget(context, _inventories, provider);
        }
    }

    private bool CanContinueWithProvider(
        SimulationContext context,
        EntityId recipient,
        PlayerId owner,
        EntityId providerEntity,
        BattlefieldSupplyResource requiredResources)
    {
        if (!providerEntity.IsValid ||
            !context.Entities.IsAlive(providerEntity) ||
            !context.Entities.TryGetComponent(
                providerEntity,
                out SupplyProvider provider) ||
            !provider.Enabled ||
            provider.Owner != owner ||
            AssaultSupplyEscort.Refuses(context, providerEntity, recipient) ||
            !_inventories.Contains(provider.InventoryId))
        {
            return false;
        }

        if (context.Entities.TryGetComponent(
                providerEntity,
                out SupplyDepot depot) &&
            depot.State != SupplyDepotState.Operational)
        {
            return false;
        }

        const double quantityEpsilon = 0.000000001;

        if (requiredResources.HasFlag(
                BattlefieldSupplyResource.Fuel) &&
            _inventories.GetAvailableQuantity(
                provider.InventoryId,
                ResourceIds.Fuel) <= quantityEpsilon)
        {
            return false;
        }

        if (requiredResources.HasFlag(
                BattlefieldSupplyResource.Ammunition) &&
            _inventories.GetAvailableQuantity(
                provider.InventoryId,
                ResourceIds.Ammunition) <= quantityEpsilon)
        {
            return false;
        }

        if (context.Entities.TryGetComponent(
                recipient,
                out WorldTransform recipientTransform) &&
            context.Entities.TryGetComponent(
                providerEntity,
                out WorldTransform providerTransform))
        {
            float deltaX =
                recipientTransform.Position.X -
                providerTransform.Position.X;
            float deltaZ =
                recipientTransform.Position.Z -
                providerTransform.Position.Z;
            float distanceSquared =
                deltaX * deltaX +
                deltaZ * deltaZ;
            float rangeSquared =
                provider.ResupplyRangeMeters *
                provider.ResupplyRangeMeters;

            if (distanceSquared > rangeSquared)
            {
                if (context.Entities.TryGetComponent(
                        providerEntity,
                        out SupplyRescueAssignment assignment) &&
                    assignment.Recipient ==
                        recipient)
                {
                    return TacticalCommandUtilities.TryGetMovementIntent(context, providerEntity, out _) &&
                           BattlefieldResupplyPlanner
                               .CanProviderReachImmobileRecipient(
                                   context,
                                   _inventories,
                                   providerEntity,
                                   recipient,
                                   distanceSquared,
                                   provider.ResupplyRangeMeters) &&
                           SupplyRescueTravel.ValidateRemainingRoute(
                               context,
                               providerEntity,
                               recipient);
                }

                float trip = OwnTripMeters(context.Entities, recipient, owner);
                bool recipientCanMove = distanceSquared <= trip * trip &&
                    BattlefieldResupplyPlanner.CanReachProvider(
                        context, _inventories, recipient, distanceSquared, provider.ResupplyRangeMeters);
                EntityId traveler = recipientCanMove ? recipient : providerEntity;
                WorldTransform destination = recipientCanMove ? providerTransform : recipientTransform;

                if (!recipientCanMove &&
                    (!BattlefieldResupplyPlanner.CanProviderReachImmobileRecipient(
                         context, _inventories, providerEntity, recipient,
                         distanceSquared, provider.ResupplyRangeMeters, _orders) ||
                     !SupplyRescueTravel.ValidateRemainingRoute(context, providerEntity, recipient)))
                {
                    return false;
                }

                if (!TacticalCommandUtilities.TryGetMovementIntent(context, traveler, out MovementOrder intent))
                {
                    return false;
                }

                float targetDeltaX = intent.WorldTarget.X - destination.Position.X;
                float targetDeltaZ = intent.WorldTarget.Z - destination.Position.Z;
                return targetDeltaX * targetDeltaX + targetDeltaZ * targetDeltaZ <= rangeSquared;
            }
        }

        return true;
    }

    /// <summary>A unit of a player leaves its post on its own only for a provider nearby, however far its fuel would reach.
    /// Computer opponents plan with the whole range of their units, and trucks have nothing else to do.</summary>
    private float OwnTripMeters(EntityRegistry entities, EntityId unit, PlayerId owner) =>
        _computerPlayers.Contains(owner) || entities.HasComponent<SupplyTruck>(unit) || entities.HasComponent<CargoTransport>(unit)
            ? float.PositiveInfinity
            : MaximumOwnTripMeters;

    private static void ClearResupplyIntentIfPresent(
        SimulationContext context,
        EntityId entity)
    {
        if (!context.Entities.TryGetComponent(entity, out ResupplyOrder order))
        {
            return;
        }

        SupplyRescueTravel.Release(context, order.Provider, entity);
        TacticalCommandUtilities.RemoveIfPresent<ResupplyOrder>(
            context,
            entity);
        TacticalCommandUtilities.ClearMovementIntent(
            context,
            entity);
    }

    private bool NeedsAmmunition(
        EntityRegistry entities,
        EntityId entity,
        double threshold)
    {
        if (!entities.TryGetComponent(
                entity,
                out AmmunitionState ammunition) ||
            // It has no weapon.
            entities.TryGetComponent(entity, out UnitIdentity unit) && unit.Roles.Has(UnitRole.TroopTruck))
        {
            return false;
        }

        if (!_inventories.Contains(
                ammunition.InventoryId))
        {
            return true;
        }

        double fraction =
            ammunition.Capacity <= 0.0
                ? 0.0
                : _inventories.GetQuantity(
                    ammunition.InventoryId,
                    ResourceIds.Ammunition) /
                  ammunition.Capacity;

        return fraction <= threshold;
    }

    private bool NeedsFuel(
        EntityRegistry entities,
        EntityId entity,
        double threshold)
    {
        if (!entities.TryGetComponent(
                entity,
                out UnitFuelState fuel))
        {
            return false;
        }

        if (!_inventories.Contains(
                fuel.InventoryId))
        {
            return true;
        }

        double fraction =
            fuel.Capacity <= 0.0
                ? 0.0
                : _inventories.GetQuantity(
                    fuel.InventoryId,
                    ResourceIds.Fuel) /
                  fuel.Capacity;

        return fraction <= threshold;
    }

    private readonly record struct ResupplyCandidate(
        EntityId Entity,
        BattlefieldSupplyPriority Priority,
        float ProviderDistanceSquared);

    private readonly record struct ProviderPlace(EntityId Entity, PlayerId Owner, Vector3 Position);

    // The places stand still while the units are put in order, so they are read once and not for each unit.
    private void GatherProviderPlaces(EntityRegistry entities)
    {
        _providerPlaces.Clear();
        foreach (EntityId entity in entities.Query<SupplyProvider, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            SupplyProvider provider = entities.GetComponent<SupplyProvider>(entity);
            if (provider.Enabled)
            {
                _providerPlaces.Add(new ProviderPlace(
                    entity, provider.Owner, entities.GetComponent<WorldTransform>(entity).Position));
            }
        }
    }

    private float DistanceSquaredToNearestProvider(
        EntityRegistry entities,
        EntityId recipient)
    {
        if (!entities.TryGetComponent(recipient, out WorldTransform transform) ||
            !entities.TryGetComponent(recipient, out ControllableEntity controllable))
        {
            return float.PositiveInfinity;
        }

        float nearest = float.PositiveInfinity;

        foreach (ref readonly ProviderPlace place in CollectionsMarshal.AsSpan(_providerPlaces))
        {
            if (place.Entity == recipient || place.Owner != controllable.Owner)
            {
                continue;
            }

            Vector3 offset = place.Position - transform.Position;
            nearest = MathF.Min(nearest, offset.X * offset.X + offset.Z * offset.Z);
        }

        return nearest;
    }

    private static void MarkResupplyRequested(
        SimulationContext context,
        EntityId entity,
        bool requested)
    {
        if (!context.Entities.TryGetComponent(
                entity,
                out TacticalCombatState state))
        {
            if (!requested)
            {
                return;
            }

            context.Entities.AddComponent(
                entity,
                new TacticalCombatState(
                    CombatOrderStatus.Resupplying,
                    EntityId.Invalid,
                    default,
                    HasLastLegitimateTargetPosition: false,
                    MovementPausedForCombat: false,
                    ResupplyRequested: true,
                    context.Tick));
            return;
        }

        context.Entities.SetComponent(
            entity,
            state with
            {
                Status = requested
                    ? CombatOrderStatus.Resupplying
                    : state.Status,
                ResupplyRequested = requested,
                UpdatedAtTick = context.Tick
            });
    }
}
