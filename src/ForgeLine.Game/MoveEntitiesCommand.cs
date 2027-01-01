using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed class MoveEntitiesCommand : ISimulationCommand
{
    private readonly EntityId[] _targets;
    private readonly bool _preserveCombatIntent;

    public MoveEntitiesCommand(
        PlayerId issuer,
        ReadOnlySpan<EntityId> targets,
        Vector3 worldTarget,
        SimulationTick submittedAtTick,
        FormationTemplate formation = FormationTemplate.Compact,
        bool preserveCombatIntent = false,
        MoveShape? shape = null)
    {
        if (!issuer.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(issuer));
        }

        if (!float.IsFinite(worldTarget.X) ||
            !float.IsFinite(worldTarget.Y) ||
            !float.IsFinite(worldTarget.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(worldTarget));
        }

        if (targets.IsEmpty)
        {
            throw new ArgumentException(
                "A movement command requires at least one target entity.",
                nameof(targets));
        }

        if (!Enum.IsDefined(formation))
        {
            throw new ArgumentOutOfRangeException(nameof(formation));
        }

        if (shape is { IsValid: false })
        {
            throw new ArgumentOutOfRangeException(nameof(shape));
        }

        Issuer = issuer;
        WorldTarget = worldTarget;
        Shape = shape;
        SubmittedAtTick = submittedAtTick;
        Formation = formation;
        _preserveCombatIntent = preserveCombatIntent;
        _targets = targets.ToArray();
    }

    public PlayerId Issuer { get; }

    public Vector3 WorldTarget { get; }

    public SimulationTick SubmittedAtTick { get; }

    public FormationTemplate Formation { get; }

    public MoveShape? Shape { get; }

    public bool PreserveCombatIntent => _preserveCombatIntent;

    public ReadOnlySpan<EntityId> Targets => _targets;

    public int AcceptedTargetCount { get; private set; }

    public int RejectedTargetCount { get; private set; }

    public SimulationTick ExecutedAtTick { get; private set; }

    public EntityId CreatedMovementGroup { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (Shape is { Drone: not DroneOrderKind.None } drone)
        {
            // It leaves all other orders of the team alone.
            AcceptedTargetCount = DroneRules.Order(context, Issuer, _targets, drone.Drone, WorldTarget, drone.DroneTarget ?? EntityId.Invalid);
            RejectedTargetCount = _targets.Length - AcceptedTargetCount;
            ExecutedAtTick = context.Tick;
            return;
        }

        if (Shape is { Flight: not FlightOrderKind.None } flight)
        {
            AcceptedTargetCount = AirFlightRules.Order(context, Issuer, _targets, flight.Flight, flight.FlightTarget ?? EntityId.Invalid, WorldTarget, flight.HeadingRadians);
            RejectedTargetCount = _targets.Length - AcceptedTargetCount;
            ExecutedAtTick = context.Tick;
            return;
        }

        int accepted = 0;
        int rejected = 0;
        var formationTargets = new List<EntityId>(_targets.Length);
        var formationTargetSet = new HashSet<EntityId>();
        var individualTargets = new List<EntityId>();
        var flyingTargets = new List<EntityId>();
        var sailingTargets = new List<EntityId>();
        EntityId[]? company = Shape?.Protect is { } anchor ? ProtectRules.Company(context.Entities, Issuer, anchor, _targets) : null;

        // Helicopters take the squads of the same selection along.
        HashSet<EntityId> lifted = Shape is { } air && AirLiftRules.TaskOf(air.Transport) is not (null or LiftTask.Deliver) ? BoardHelicopters(context) : [];

        // Whoever finds no place, and vehicles that nobody needs, keep their orders.
        HashSet<EntityId>? selfGuided = Shape is { Transport: TransportOrder.Board } board
            ? TransportRules.Board(context, Issuer, _targets, board.Vehicle, SubmittedAtTick)
            : Shape is { Transport: TransportOrder.BringTo } ? ShuttleRules.Order(context, Issuer, [.. _targets.Where(unit => !lifted.Contains(unit) && !AirLiftRules.Applies(context.Entities, unit))], WorldTarget, Formation, SubmittedAtTick)
            : Shape is { Reinforce: true } ? FieldMedicineRules.Reinforce(context, Issuer, _targets, SubmittedAtTick)
            : Shape is { Clear: { } obstacle } ? ObstacleClearing.Order(context, Issuer, _targets, obstacle, SubmittedAtTick)
            : Shape is { Work: { } place } ? FieldWork.Order(context, Issuer, _targets, place, Shape is { Camouflage: true }, SubmittedAtTick)
            : Shape is { Recover: { } wreck } ? WreckRecovery.Order(context, Issuer, _targets, wreck, SubmittedAtTick) : null;
        for (int index = 0; index < _targets.Length; index++)
        {
            EntityId entity = _targets[index];
            if (lifted.Contains(entity)) { accepted++; continue; }
            // Who gets no place in a vehicle walks to the same goal. Empty vehicles stay where they are.
            if (selfGuided is not null && (selfGuided.Contains(entity) || Shape is not { Transport: TransportOrder.BringTo } || context.Entities.HasComponent<TroopCarrier>(entity) && !AirLiftRules.Applies(context.Entities, entity)))
            {
                if (!selfGuided.Contains(entity)) { rejected++; continue; }
                TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, entity);
                ClearCombatIntent(context, entity);
                VehicleDockingService.Cancel(context.Entities, entity);
                MoveShapeState.Clear(context, entity);
                TacticalCommandUtilities.RemoveIfPresent<GarrisonOrder>(context, entity);
                if (Shape is not { Transport: TransportOrder.Board or TransportOrder.BringTo }) TacticalCommandUtilities.RemoveIfPresent<BoardOrder>(context, entity);
                if (Shape is not { Transport: TransportOrder.BringTo }) ShuttleRules.Forget(context, entity);
                if (Shape is not { Reinforce: true }) TacticalCommandUtilities.RemoveIfPresent<ReinforceOrder>(context, entity);
                if (Shape is not { Clear: not null }) TacticalCommandUtilities.RemoveIfPresent<ClearObstacleOrder>(context, entity);
                if (Shape is not { Work: not null }) TacticalCommandUtilities.RemoveIfPresent<FieldWorkOrder>(context, entity);
                if (Shape is not { Recover: not null }) TacticalCommandUtilities.RemoveIfPresent<RecoverWreckOrder>(context, entity);
                if (AirLiftRules.Applies(context.Entities, entity)) AirLiftRules.Await(context, entity, Issuer);
                accepted++;
                continue;
            }

            if (context.Entities.HasComponent<Passenger>(entity) || !context.Entities.TryGetComponent(
                    entity,
                    out ControllableEntity controllable) ||
                !controllable.IsControllable ||
                controllable.Owner != Issuer ||
                controllable.Category ==
                    ControllableEntityCategory.Building ||
                Shape is { Transport: TransportOrder.Land or TransportOrder.Rope or TransportOrder.PickUp } && !AirLiftRules.Applies(context.Entities, entity) ||
                Shape is { Transport: TransportOrder.Deliver } && !AirSupplyRules.CanCarry(context.Entities, entity) ||
                company is not null && !ProtectRules.CanProtect(context.Entities, entity, company) ||
                Shape is { Hunt: true } && !HuntSystem.CanHunt(context.Entities, entity))
            {
                rejected++;
                continue;
            }

            VehicleDockingService.Cancel(context.Entities, entity);
            accepted++;

            if (!_preserveCombatIntent)
            {
                TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, entity);
                ClearCombatIntent(
                    context,
                    entity);
            }

            ClearFormationMembership(context, entity);
            MoveShapeState.Clear(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<GarrisonOrder>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<BoardOrder>(context, entity);
            ShuttleRules.Forget(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<ReinforceOrder>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<ClearObstacleOrder>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<FieldWorkOrder>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<RecoverWreckOrder>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<UnloadOrder>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<WithdrawOrder>(context, entity);
            if (Shape is { Transport: TransportOrder.Unload or TransportOrder.UnloadUnderSmoke } unload && context.Entities.HasComponent<TroopCarrier>(entity))
                context.Entities.AddComponent(entity, new UnloadOrder(unload.Transport == TransportOrder.UnloadUnderSmoke, WorldTarget));
            TacticalCommandUtilities.RemoveIfPresent<ProtectOrder>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<HuntOrder>(context, entity);

            if (Shape is { Hunt: true })
                context.Entities.AddComponent(entity, new HuntOrder(Issuer, WorldTarget, HuntSystem.PostOf(WorldTarget, accepted - 1)));
            DroneRules.Interrupt(context, entity);
            if (Shape is { } lift && AirLiftRules.TaskOf(lift.Transport) is { } task && AirLiftRules.Applies(context.Entities, entity))
            {
                TacticalCommandUtilities.ClearMovementIntent(context, entity);
                TacticalCommandUtilities.RemoveIfPresent<UnloadOrder>(context, entity);
                if (task == LiftTask.Deliver) AirSupplyRules.Begin(context, entity, lift.Load, Issuer, WorldTarget, !context.Entities.GetComponent<AirLifter>(entity).FliesOnce);
                else AirLiftRules.Begin(context, entity, task, Issuer, WorldTarget);
                continue;
            }
            HelicopterRules.Interrupt(context, entity);
            AirfieldRules.Interrupt(context, entity);

            if (company is not null)
            {
                // ProtectSystem picks the place and follows it.
                TacticalCommandUtilities.ClearMovementIntent(context, entity);
                context.Entities.AddComponent(entity, new ProtectOrder(Issuer, company));
            }
            else if (Shape?.Enter is { } building && GarrisonRules.CanEnter(context.Entities, entity))
            {
                // GarrisonSystem knows the door and sends the squad there in this tick.
                TacticalCommandUtilities.ClearMovementIntent(context, entity);
                context.Entities.AddComponent(entity, new GarrisonOrder(building, Issuer, SubmittedAtTick, default, default) { Assault = Shape is { Assault: true } });
            }
            else if (IsMovementCapable(context, entity))
            {
                if (formationTargetSet.Add(entity))
                {
                    formationTargets.Add(entity);
                }
            }
            else if (context.Entities.HasComponent<AirMovement>(entity) && context.Entities.HasComponent<WorldTransform>(entity))
            {
                if (formationTargetSet.Add(entity))
                {
                    flyingTargets.Add(entity);
                }
            }
            else if (context.Entities.HasComponent<ShipMovement>(entity) && context.Entities.HasComponent<WorldTransform>(entity))
            {
                if (formationTargetSet.Add(entity)) sailingTargets.Add(entity);
            }
            else
            {
                individualTargets.Add(entity);
            }
        }

        SetOwnPlaces(context, flyingTargets, static (entities, unit) => entities.GetComponent<AirMovement>(unit) is var movement ? (movement.SeparationMeters, movement.MaximumSpeed) : default);
        SetOwnPlaces(context, sailingTargets, static (entities, unit) => entities.GetComponent<ShipMovement>(unit) is var movement ? (movement.SpacingMeters, movement.MaximumSpeed) : default);

        // The order may shorten a reverse move, so both paths below use the resolved destination.
        Vector3 destination = ApplyShape(context, formationTargets, out float? facing, out bool reversing);

        if (formationTargets.Count >= 2)
        {
            CreatedMovementGroup =
                CreateMovementGroup(context, formationTargets, destination, Issuer, Formation, SubmittedAtTick);
            if (facing is { } heading)
            {
                float width = Shape!.Value.WidthMeters;
                context.Entities.AddComponent(CreatedMovementGroup, new MovementGroupShape(heading, width, reversing));
                MoveShapeState.Measure(context, formationTargets, out float radius, out float bodyRadius);
                Vector3[] places = FormationLayout.Places(
                    [.. formationTargets.Select(unit => context.Entities.GetComponent<WorldTransform>(unit).Position)],
                    Formation, radius, bodyRadius, destination, heading, width);
                for (int index = 0; index < places.Length; index++)
                {
                    context.Entities.AddComponent(formationTargets[index], new FormationPlace(places[index]));
                }
            }
        }
        else
        {
            for (int index = 0; index < formationTargets.Count; index++)
            {
                individualTargets.Add(formationTargets[index]);
            }
        }

        for (int index = 0; index < individualTargets.Count; index++)
        {
            SetIndividualOrder(context, individualTargets[index], destination);
        }

        AcceptedTargetCount = accepted;
        RejectedTargetCount = rejected;
        ExecutedAtTick = context.Tick;
    }

    private HashSet<EntityId> BoardHelicopters(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        EntityId[] helicopters = [.. _targets.Where(unit => AirLiftRules.Applies(entities, unit))];
        EntityId[] squads = [.. _targets.Where(unit => GarrisonRules.IsInfantry(entities, unit) && !entities.HasComponent<Passenger>(unit))];
        if (helicopters.Length == 0 || squads.Length == 0) return [];
        foreach (EntityId helicopter in helicopters) AirLiftRules.LeaveBehind(context, helicopter);
        IReadOnlyList<(EntityId Squad, EntityId Vehicle)> pairs = TransportRules.Assign(entities, Issuer, [.. squads, .. helicopters], null);
        foreach ((EntityId squad, _) in pairs) ForgetOrders(context, squad);
        TransportRules.Board(context, Issuer, pairs, SubmittedAtTick);
        return [.. pairs.Select(static pair => pair.Squad)];
    }

    /// <summary>Makes a squad free for a place in a helicopter.</summary>
    internal static void ForgetOrders(SimulationContext context, EntityId squad)
    {
        TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, squad);
        ClearCombatIntent(context, squad);
        ClearFormationMembership(context, squad);
        VehicleDockingService.Cancel(context.Entities, squad);
        MoveShapeState.Clear(context, squad);
        TacticalCommandUtilities.RemoveIfPresent<GarrisonOrder>(context, squad);
        TacticalCommandUtilities.RemoveIfPresent<ProtectOrder>(context, squad);
        TacticalCommandUtilities.RemoveIfPresent<HuntOrder>(context, squad);
        TacticalCommandUtilities.RemoveIfPresent<ReinforceOrder>(context, squad);
        TacticalCommandUtilities.RemoveIfPresent<ClearObstacleOrder>(context, squad);
        TacticalCommandUtilities.RemoveIfPresent<FieldWorkOrder>(context, squad);
        TacticalCommandUtilities.RemoveIfPresent<RecoverWreckOrder>(context, squad);
        ShuttleRules.Forget(context, squad);
    }

    private Vector3 ApplyShape(
        SimulationContext context,
        List<EntityId> units,
        out float? facing,
        out bool reversing)
    {
        facing = Shape?.HeadingRadians;
        reversing = false;
        if (Shape is not { } shape || units.Count == 0)
        {
            return WorldTarget;
        }

        Vector3 origin = Vector3.Zero;
        Vector3 front = Vector3.Zero;
        int backing = 0;
        foreach (EntityId unit in units)
        {
            Vector3 position = context.Entities.GetComponent<WorldTransform>(unit).Position;
            float heading = context.Entities.GetComponent<GroundMovementState>(unit).HeadingRadians;
            if (shape.Reverse && ReverseMovement.Supports(context.Entities, unit) &&
                ReverseMovement.CanReach(position, heading, WorldTarget))
            {
                context.Entities.AddComponent(unit, new ReverseMovement(heading));
                context.Entities.AddComponent(unit, new ArrivalFacing(facing ?? heading));
                origin += position;
                front += MoveShape.Forward(heading);
                backing++;
            }
            else if (facing is { } requested && !LogisticsNavigationCoordinator.IsLogisticsVehicle(context.Entities, unit))
            {
                context.Entities.AddComponent(unit, new ArrivalFacing(requested));
            }
        }

        if (backing == 0)
        {
            return WorldTarget;
        }

        reversing = true;
        facing ??= MoveShape.Heading(front);
        return ReverseMovement.Limit(origin / backing, WorldTarget);
    }

    // Flying units need no route, and ships find their own. Each one gets its place in the formation, and all keep the speed of the slowest.
    private void SetOwnPlaces(SimulationContext context, List<EntityId> units, Func<EntityRegistry, EntityId, (float Separation, float MaximumSpeed)> measure)
    {
        if (units.Count == 0) return;
        if (units.Count == 1)
        {
            SetIndividualOrder(context, units[0], WorldTarget);
            return;
        }

        var positions = new Vector3[units.Count];
        Vector3 center = Vector3.Zero;
        float separation = 0.0f;
        float pace = float.PositiveInfinity;
        for (int index = 0; index < positions.Length; index++)
        {
            (float apart, float speed) = measure(context.Entities, units[index]);
            positions[index] = context.Entities.GetComponent<WorldTransform>(units[index]).Position;
            center += positions[index] / positions.Length;
            separation = MathF.Max(separation, apart);
            pace = MathF.Min(pace, speed);
        }

        float heading = Shape?.HeadingRadians ?? MoveShape.Heading(WorldTarget - center);
        Vector3[] places = FormationLayout.Places(positions, Formation, separation * 0.5f, separation * 0.5f,
            WorldTarget, heading, Shape?.WidthMeters ?? 0.0f);
        for (int index = 0; index < places.Length; index++)
        {
            SetIndividualOrder(context, units[index], places[index]);
            context.Entities.AddComponent(units[index], new FlightPace(pace));
        }
    }

    internal static EntityId CreateMovementGroup(
        SimulationContext context,
        List<EntityId> formationTargets,
        Vector3 destination,
        PlayerId issuer,
        FormationTemplate formation,
        SimulationTick submittedAt)
    {
        EntityId group = context.Entities.CreateEntity();
        context.Entities.AddComponent(
            group,
            new MovementGroupOrder(
                issuer,
                destination,
                formation,
                submittedAt,
                context.Tick));
        context.Entities.AddComponent(
            group,
            MovementGroupState.Pending(context.Tick));

        for (int index = 0; index < formationTargets.Count; index++)
        {
            EntityId entity = formationTargets[index];

            if (context.Entities.HasComponent<MovementOrder>(entity))
            {
                context.Entities.RemoveComponent<MovementOrder>(entity);
            }

            context.Entities.AddComponent(
                entity,
                new MovementGroupMember(group));
        }

        return group;
    }

    private void SetIndividualOrder(
        SimulationContext context,
        EntityId entity,
        Vector3 destination)
    {
        var order = new MovementOrder(
            Issuer,
            destination,
            SubmittedAtTick,
            context.Tick);

        if (context.Entities.HasComponent<MovementOrder>(entity))
        {
            context.Entities.SetComponent(entity, order);
        }
        else
        {
            context.Entities.AddComponent(entity, order);
        }
    }

    private static bool IsMovementCapable(
        SimulationContext context,
        EntityId entity)
    {
        return context.Entities.HasComponent<WorldTransform>(entity) &&
               context.Entities.HasComponent<GroundMovement>(entity) &&
               context.Entities.HasComponent<GroundMovementState>(entity) &&
               context.Entities.HasComponent<NavigationAgent>(entity);
    }

    internal static void ClearCombatIntent(
        SimulationContext context,
        EntityId entity)
    {
        TacticalCommandUtilities.RemoveIfPresent<CombatOrderState>(
            context,
            entity);
        TacticalCommandUtilities.RemoveIfPresent<TacticalCombatState>(
            context,
            entity);
        TacticalCommandUtilities.RemoveIfPresent<TacticalMovementConstraint>(
            context,
            entity);
        TacticalCommandUtilities.RemoveIfPresent<CombatGroupMember>(
            context,
            entity);
        TacticalCommandUtilities.RemoveIfPresent<AutoTargetState>(
            context,
            entity);
    }

    private static void ClearFormationMembership(
        SimulationContext context,
        EntityId entity)
    {
        if (context.Entities.HasComponent<MovementGroupMember>(entity))
        {
            context.Entities.RemoveComponent<MovementGroupMember>(entity);
        }

        if (context.Entities.HasComponent<FormationMovementConstraint>(entity))
        {
            context.Entities.RemoveComponent<FormationMovementConstraint>(entity);
        }
    }
}


public sealed class StopMovementCommand : ISimulationCommand
{
    private readonly EntityId[] _targets;

    public StopMovementCommand(
        PlayerId issuer,
        ReadOnlySpan<EntityId> targets,
        SimulationTick submittedAtTick)
    {
        if (!issuer.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(issuer));
        }

        if (targets.IsEmpty)
        {
            throw new ArgumentException(
                "A stop-movement command requires at least one target entity.",
                nameof(targets));
        }

        Issuer = issuer;
        SubmittedAtTick = submittedAtTick;
        _targets = targets.ToArray();
    }

    public PlayerId Issuer { get; }

    public SimulationTick SubmittedAtTick { get; }

    public ReadOnlySpan<EntityId> Targets => _targets;

    public int AcceptedTargetCount { get; private set; }

    public int RejectedTargetCount { get; private set; }

    public SimulationTick ExecutedAtTick { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        int accepted = 0;
        int rejected = 0;

        for (int index = 0;
             index < _targets.Length;
             index++)
        {
            EntityId entity =
                _targets[index];

            if (!context.Entities.TryGetComponent(
                    entity,
                    out ControllableEntity controllable) ||
                !controllable.IsControllable ||
                controllable.Owner != Issuer ||
                controllable.Category ==
                    ControllableEntityCategory.Building)
            {
                rejected++;
                continue;
            }

            TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<ProtectOrder>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<HuntOrder>(context, entity);
            TacticalCommandUtilities.RemoveIfPresent<WithdrawOrder>(context, entity);
            DroneRules.Interrupt(context, entity);
            HelicopterRules.Interrupt(context, entity);
            AirfieldRules.Interrupt(context, entity);
            TacticalCommandUtilities.ClearMovementIntent(
                context,
                entity);
            VehicleDockingService.Cancel(context.Entities, entity);
            accepted++;
        }

        AcceptedTargetCount = accepted;
        RejectedTargetCount = rejected;
        ExecutedAtTick = context.Tick;
    }
}
