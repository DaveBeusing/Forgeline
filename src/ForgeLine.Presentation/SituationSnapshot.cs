using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>What an own unit is doing, for the arrows on the situation map.</summary>
/// <param name="Seconds">Time to the place at full speed along the planned way, or 0 if it is not known.</param>
public readonly record struct SituationOrder(EntityId Entity, SelectedUnitOrderKind Kind, Vector3 Origin, Vector3 Target, float Seconds);

/// <summary>A place that own artillery or suppressing fire is ordered to hit.</summary>
public readonly record struct SituationFireArea(Vector3 Target, float RadiusMeters, bool Smoke);

/// <summary>Orders and fire of the whole own side. Captured only while the situation map is open.</summary>
public sealed record SituationSnapshot(IReadOnlyList<SituationOrder> Orders, IReadOnlyList<SituationFireArea> FireAreas)
{
    internal static SituationSnapshot Capture(SimulationContext context, PresentationExtractionContext extraction)
    {
        EntityRegistry entities = context.Entities;
        var units = new List<EntityId>();
        foreach (EntityId unit in entities.Query<ControllableEntity, UnitIdentity>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<ControllableEntity>(unit).Owner == extraction.Player) units.Add(unit);

        var orders = new List<SituationOrder>();
        var fire = new List<SituationFireArea>();
        foreach (ref readonly SelectedUnitOrderView order in SelectedUnitOrderSnapshotFactory.Capture(context, extraction, units).Orders)
        {
            if (order.Kind == SelectedUnitOrderKind.Hold) orders.Add(new(order.Entity, order.Kind, order.Origin, order.Origin, 0));
            else if (order.Kind == SelectedUnitOrderKind.SuppressArea && order.HasTarget) Add(new(order.Target, SuppressiveFire.AreaRadiusMeters, false));
            else if (order.Kind != SelectedUnitOrderKind.Idle && order.HasTarget)
                orders.Add(new(order.Entity, order.Kind, order.Origin, order.Target, Seconds(entities, order)));
        }
        foreach (EntityId gun in entities.Query<FireMissionState, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
        {
            FireMissionState mission = entities.GetComponent<FireMissionState>(gun);
            if (entities.GetComponent<ControllableEntity>(gun).Owner != extraction.Player || mission.Status is FireMissionStatus.Complete or FireMissionStatus.Cancelled ||
                !entities.TryGetComponent(gun, out ArtilleryCapability artillery) ||
                !extraction.Scenario.Services.ArtilleryWeapons.TryGet(artillery.WeaponId, out ArtilleryWeaponDefinition? weapon)) continue;
            Add(new(mission.TargetPosition, mission.Smoke ? weapon!.SmokeRadiusMeters : weapon!.AreaRadiusMeters, mission.Smoke));
        }
        return new(orders, fire);

        // A battery fires at one place.
        void Add(SituationFireArea area)
        {
            for (int i = 0; i < fire.Count; i++)
                if (fire[i].Smoke == area.Smoke && Vector3.DistanceSquared(fire[i].Target, area.Target) < 25) return;
            fire.Add(area);
        }
    }

    private static float Seconds(EntityRegistry entities, in SelectedUnitOrderView order)
    {
        float speed = entities.TryGetComponent(order.Entity, out GroundMovement ground) ? ground.MaximumSpeed
            : entities.TryGetComponent(order.Entity, out AirMovement air) ? air.MaximumSpeed : 0;
        if (speed <= 0) return 0;
        EntityId leader = !entities.HasComponent<NavigationRouteState>(order.Entity) && entities.TryGetComponent(order.Entity, out MovementGroupMember member) ? member.Group : order.Entity;
        Vector3 from = order.Origin;
        float meters = 0;
        if (entities.IsAlive(leader) && entities.TryGetComponent(leader, out NavigationRouteState route))
            for (int i = Math.Max(0, route.NextWaypointIndex); i < route.Path.Waypoints.Count; i++)
            {
                meters += Flat(from, route.Path.Waypoints[i]);
                from = route.Path.Waypoints[i];
            }
        return (meters + Flat(from, order.Target)) / speed;
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
