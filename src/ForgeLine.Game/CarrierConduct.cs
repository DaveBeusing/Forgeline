using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// What a vehicle with side doors does for the squads that get out: they leave on the side away from the enemy, and afterwards it
/// stays as cover, follows them or drives back. The player chooses with the same setting as for the advance of infantry.
/// </summary>
internal sealed class CarrierConduct(HierarchicalNavigationSystem navigation, ITerrainQuery terrain, FactionIntelligenceStore intelligence)
{
    public const float WithdrawMeters = 110;
    // Machine guns reach 220 m.
    private const float ThreatMeters = 300, SquadMeters = 16, ClearanceMeters = 1.2f, CornerMeters = .5f, StraightCosine = .97f, SideLegMeters = 16, ShortestLegMeters = 40, ArrivedMeters = 6;
    private const int KnownTicks = 10 * FixedTickClock.DefaultTicksPerSecond, RetryTicks = 20, GiveUpTicks = 60 * FixedTickClock.DefaultTicksPerSecond;
    private static readonly float[] Turns = [0, 25, -25, 50, -50], SideLegs = [80, -80, 100, -100, 120, -120];

    public static bool Applies(EntityRegistry entities, EntityId unit) => entities.TryGetComponent(unit, out TroopCarrier carrier) && carrier.SideDoors;

    /// <summary>
    /// The middle of the side of the hull that looks away from the enemy. Without a known enemy that is the rear. When the enemy is
    /// behind, the squads gather in front of the vehicle.
    /// </summary>
    public (Vector2 Door, Vector2 Outward) ShelteredDoor(EntityRegistry entities, EntityId vehicle, float gap)
    {
        WorldTransform pose = entities.GetComponent<WorldTransform>(vehicle);
        Vector2 ahead = Vector2.Normalize(Flat(Vector3.Transform(Vector3.UnitZ, pose.Rotation))), right = new(ahead.Y, -ahead.X), at = Flat(pose.Position);
        Vector2 best = -ahead;
        if (FindThreat(entities, vehicle, out Vector3 threat) && Flat(threat) - at is var toEnemy && toEnemy.LengthSquared() > 1)
            foreach (Vector2 side in (ReadOnlySpan<Vector2>)[right, -right, ahead])
                if (Vector2.Dot(side, toEnemy) < Vector2.Dot(best, toEnemy) - .01f) best = side;
        return (at + best * ((best == -ahead || best == ahead ? pose.Scale.Z : pose.Scale.X) * .5f + gap), best);
    }

    /// <summary>The last squad is out.</summary>
    public void Begin(SimulationContext context, EntityId vehicle)
    {
        EntityRegistry entities = context.Entities;
        if (entities.HasComponent<ShuttleOrder>(vehicle) || entities.HasComponent<QueuedUnitOrders>(vehicle)) return;
        PlayerId owner = entities.GetComponent<ControllableEntity>(vehicle).Owner;
        Vector3 position = entities.GetComponent<WorldTransform>(vehicle).Position;
        AdvanceBehaviour behaviour = CoverAdvanceSystem.BehaviourOf(entities, vehicle);
        if (behaviour == AdvanceBehaviour.Fast)
        {
            EntityId[] squads = [.. Squads(entities, owner).Where(squad => Distance(entities, squad, position) <= SquadMeters)
                .OrderBy(squad => Distance(entities, squad, position)).ThenBy(static squad => squad).Take(entities.GetComponent<TroopCarrier>(vehicle).Capacity)];
            if (squads.Length > 0) VehicleDockingService.Put(entities, vehicle, new ProtectOrder(owner, squads));
        }
        else if (behaviour == AdvanceBehaviour.Careful && FindThreat(entities, vehicle, out Vector3 threat))
            VehicleDockingService.Put(entities, vehicle, new WithdrawOrder(threat, position, position, context.Tick));
    }

    /// <summary>Goes back in one or two legs. It never drives through its own squads: it goes around them, or waits until they are gone.</summary>
    public void Withdraw(SimulationContext context, EntityId vehicle)
    {
        EntityRegistry entities = context.Entities;
        WithdrawOrder order = entities.GetComponent<WithdrawOrder>(vehicle);
        Vector3 position = entities.GetComponent<WorldTransform>(vehicle).Position;
        bool travels = TacticalCommandUtilities.TryGetMovementIntent(context, vehicle, out MovementOrder move);
        if (entities.HasComponent<CombatOrderState>(vehicle) || entities.HasComponent<BoardOrder>(vehicle) || entities.HasComponent<AwaitsPassengers>(vehicle) || entities.HasComponent<UnloadOrder>(vehicle) ||
            travels && move.WorldTarget != order.Place || Vector2.Distance(Flat(position), Flat(order.Start)) >= WithdrawMeters - ArrivedMeters ||
            context.Tick.Value >= order.ChangedAt.Value + GiveUpTicks)
        {
            entities.RemoveComponent<WithdrawOrder>(vehicle);
            return;
        }
        if (travels || order.Place != order.Start && context.Tick.Value < order.ChangedAt.Value + RetryTicks) return;
        if (!TryFindLeg(entities, vehicle, order, position, out Vector3 leg)) return;
        entities.SetComponent(vehicle, order with { Place = leg, ChangedAt = context.Tick });
        VehicleDockingService.Put(entities, vehicle, new MovementOrder(entities.GetComponent<ControllableEntity>(vehicle).Owner, leg, context.Tick, context.Tick, MovementOrderKind.LocalApproach));
    }

    private bool TryFindLeg(EntityRegistry entities, EntityId vehicle, in WithdrawOrder order, Vector3 position, out Vector3 leg)
    {
        Vector2 at = Flat(position), away = at - Flat(order.Threat);
        away = away.LengthSquared() > 1 ? Vector2.Normalize(away) : -Vector2.UnitY;
        WorldTransform pose = entities.GetComponent<WorldTransform>(vehicle);
        Vector2 ahead = Vector2.Normalize(Flat(Vector3.Transform(Vector3.UnitZ, pose.Rotation)));
        float half = pose.Scale.X * .5f + ClearanceMeters, corner = new Vector2(pose.Scale.X, pose.Scale.Z).Length() * .5f + CornerMeters, left = WithdrawMeters - Vector2.Distance(at, Flat(order.Start));
        Vector2[] squads = [.. Squads(entities, entities.GetComponent<ControllableEntity>(vehicle).Owner).Where(squad => Distance(entities, squad, position) <= WithdrawMeters + SquadMeters)
            .Select(squad => Flat(entities.GetComponent<WorldTransform>(squad).Position))];
        bool turns = squads.Any(squad => Vector2.Distance(squad, at) < corner);
        foreach (float length in (ReadOnlySpan<float>)[left, Math.Min(left, ShortestLegMeters)])
            foreach (float turn in Turns)
                if (IsFree(Turn(away, turn), length, out leg)) return true;
        // Squads stand in the way. It drives past them first, with as little turning as possible.
        foreach (Vector2 way in SideLegs.Select(turn => Turn(away, turn)).Prepend(ahead).OrderByDescending(way => Vector2.Dot(way, ahead)))
            if (IsFree(way, SideLegMeters, out leg)) return true;
        leg = default;
        return false;

        bool IsFree(Vector2 way, float length, out Vector3 end)
        {
            Vector2 goal = at + way * length;
            end = default;
            // Its corners sweep over a circle while it turns.
            if (turns && Vector2.Dot(way, ahead) < StraightCosine) return false;
            foreach (Vector2 squad in squads)
            {
                float along = Math.Clamp(Vector2.Dot(squad - at, way), 0, length);
                if (Vector2.DistanceSquared(squad, at + way * along) < half * half) return false;
            }
            if (!terrain.TrySampleHeight(goal.X, goal.Y, out float height)) return false;
            end = new(goal.X, height, goal.Y);
            NavigationGrid grid = navigation.World.Grid;
            NavigationCapabilities wheels = entities.GetComponent<NavigationAgent>(vehicle).Capabilities;
            if (!grid.IsOpenLine(position, end, vehicle: true)) return false;
            for (float done = 4; done <= length; done += 4)
            {
                Vector2 point = at + way * done;
                if (!grid.TryWorldToCell(new(point.X, 0, point.Y), out NavigationCellCoordinate cell) || !grid.IsTraversable(cell, wheels)) return false;
            }
            return true;
        }
    }

    private bool FindThreat(EntityRegistry entities, EntityId vehicle, out Vector3 threat)
    {
        Vector3 position = entities.GetComponent<WorldTransform>(vehicle).Position;
        if (entities.TryGetComponent(vehicle, out WeaponState weapon) && entities.TryGetComponent(weapon.Target, out WorldTransform enemy)) { threat = enemy.Position; return true; }
        threat = default;
        float nearest = ThreatMeters;
        foreach (IntelligenceContact contact in intelligence.CaptureContacts(entities.GetComponent<Combatant>(vehicle).Faction))
        {
            float distance = Vector2.Distance(Flat(contact.LastKnownPosition), Flat(position));
            if (contact.IsAir || distance >= nearest || contact.LastSeenTick.Value + KnownTicks < intelligence.CurrentTick.Value) continue;
            (nearest, threat) = (distance, contact.LastKnownPosition);
        }
        return nearest < ThreatMeters;
    }

    private static IEnumerable<EntityId> Squads(EntityRegistry entities, PlayerId owner)
    {
        foreach (EntityId unit in entities.Query<ControllableEntity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<ControllableEntity>(unit).Owner == owner && GarrisonRules.IsInfantry(entities, unit) && !entities.HasComponent<Passenger>(unit) && !entities.HasComponent<Garrison>(unit)) yield return unit;
    }

    private static float Distance(EntityRegistry entities, EntityId unit, Vector3 place) => Vector2.Distance(Flat(entities.GetComponent<WorldTransform>(unit).Position), Flat(place));
    private static Vector2 Turn(Vector2 way, float degrees)
    {
        (float sine, float cosine) = MathF.SinCos(degrees * MathF.PI / 180);
        return new(way.X * cosine - way.Y * sine, way.X * sine + way.Y * cosine);
    }
    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
