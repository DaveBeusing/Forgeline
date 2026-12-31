using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What a ground-attack aircraft carries below its wings. All loads weigh the same.</summary>
public enum AircraftLoad : byte
{
    /// <summary>Four large bombs for buildings and bridges.</summary>
    Bombs = 0,

    /// <summary>Containers that spread small bombs over an area.</summary>
    Clusters = 1,

    /// <summary>Eight rockets for vehicles.</summary>
    Rockets = 2
}

/// <summary>The weapons for the loads. The gun is the normal weapon of the aircraft.</summary>
public readonly record struct AircraftLoads(WeaponId Bombs, WeaponId Clusters, WeaponId Rockets)
{
    public WeaponId Of(AircraftLoad load) => load switch { AircraftLoad.Clusters => Clusters, AircraftLoad.Rockets => Rockets, _ => Bombs };
}

/// <summary>What is left below the wings and in the gun.</summary>
/// <param name="Wanted">What the crew on the ground loads next.</param>
/// <param name="Left">Bombs or rockets that are still aboard.</param>
/// <param name="Rounds">Rounds for the gun.</param>
/// <param name="Salvo">How many there were when the present attack began. Zero before the first one is released.</param>
/// <param name="Next">When the next one can follow.</param>
/// <param name="Loaded">It took its first load aboard.</param>
public readonly record struct AircraftPayload(AircraftLoad Load, AircraftLoad Wanted, int Left, int Rounds, int Salvo, SimulationTick Next, bool Loaded);

public static class AircraftLoadRules
{
    private const float Gravity = 9.81f;

    public static int CountOf(AircraftLoad load) => load switch { AircraftLoad.Clusters => 20, AircraftLoad.Rockets => 8, _ => 4 };

    /// <summary>Distance between two hits when the target is a point, and when the player drew a line.</summary>
    public static float SpacingMeters(AircraftLoad load, bool line) => load switch { AircraftLoad.Clusters => line ? 7 : 4.5f, AircraftLoad.Rockets => line ? 14 : 0, _ => line ? 32 : 14 };

    /// <summary>How long a bomb falls.</summary>
    public static float FallSeconds(float meters) => MathF.Sqrt(2 * MathF.Max(meters, 1) / Gravity);

    /// <summary>The hits lie on a line across the target, in the direction of the flight.</summary>
    internal static Vector3 Aim(Vector3 target, Vector3 direction, AircraftLoad load, bool line, int index, int count) =>
        target + direction * ((index - (count - 1) * 0.5f) * SpacingMeters(load, line));
}

/// <summary>
/// Leads the weapons of ground-attack aircraft. Bombs leave the aircraft so that they fall onto the target with its speed, rockets and
/// the gun fire ahead. On the ground the crew loads what the player chose.
/// </summary>
public sealed class GroundAttackSystem(InventoryStore inventories, WeaponCatalog weapons, ArtilleryWeaponCatalog loads, ArtilleryFireMissionSystem shells,
    ITargetAvailabilityPolicy availability, SpatialGridIndex spatialIndex, ITerrainQuery terrain) : ISimulationSystem
{
    /// <summary>Rockets start from this distance and not closer than the second one.</summary>
    public const float RocketMeters = 340, LeastRocketMeters = 110;

    private const float BesideMeters = 30, AheadRadians = 0.18f, PastMeters = 60;
    private const int LookTicks = 4;

    private readonly List<EntityId> _units = [];
    private readonly SpatialQueryBuffer _near = new(64);

    public SimulationPhase Phase => SimulationPhase.Combat;

    public ulong Released { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<AircraftPayload>() == 0) return;
        _units.Clear();
        foreach (EntityId unit in entities.Query<AircraftPayload, Aircraft>(QueryIterationOrder.StableByEntityIndex))
            if (!entities.GetComponent<HealthState>(unit).IsDepleted) _units.Add(unit);
        foreach (EntityId unit in _units)
        {
            Aircraft aircraft = entities.GetComponent<Aircraft>(unit);
            AircraftPayload before = entities.GetComponent<AircraftPayload>(unit), payload = before;
            if (!entities.TryGetComponent(unit, out WeaponState gun))
            {
                // Outside the map it is served too. The crew counts again when it is back.
                if (payload.Loaded) entities.SetComponent(unit, payload with { Loaded = false });
                continue;
            }

            WeaponState next = gun;
            if (aircraft.IsOnGround || !payload.Loaded) payload = Load(context, unit, aircraft, payload);
            else payload = payload with { Rounds = gun.MagazineInitialized ? gun.MagazineShotsRemaining : payload.Rounds };

            bool flies = aircraft.Step == AircraftStep.Free && entities.GetComponent<AirMovementState>(unit).IsAirborne;
            AirFlight? attack = flies && entities.TryGetComponent(unit, out FlightMember member) && member.Step == FlightMemberStep.Flying && entities.IsAlive(member.Flight) &&
                entities.GetComponent<AirFlight>(member.Flight) is { IsAttack: true } flight ? flight : null;
            if (attack is { } order) payload = Release(context, unit, order, payload);
            else payload = payload with { Salvo = 0 };

            next = next with { MagazineShotsRemaining = payload.Rounds, MagazineInitialized = true };
            if (!flies) next = next with { Target = EntityId.Invalid, FireEnabled = false };
            else if ((context.Tick.Value + unit.Index) % LookTicks == 0) next = Look(entities, unit, attack, next);
            if (next != gun) entities.SetComponent(unit, next);
            if (payload != before) entities.SetComponent(unit, payload);
        }
    }

    /// <summary>Counts what the crew has brought aboard. Another load goes back into the stock first.</summary>
    private AircraftPayload Load(SimulationContext context, EntityId unit, in Aircraft aircraft, AircraftPayload payload)
    {
        EntityRegistry entities = context.Entities;
        AmmunitionState ammunition = entities.GetComponent<AmmunitionState>(unit);
        WeaponDefinition gun = weapons.GetRequired(entities.GetComponent<WeaponState>(unit).WeaponId);
        double weight = loads.GetRequired(entities.GetComponent<AircraftLoads>(unit).Of(payload.Load)).AmmunitionPerShot;
        if (payload.Wanted != payload.Load && aircraft.Step is AircraftStep.Service or AircraftStep.Ready || !payload.Loaded)
        {
            if (payload.Loaded && payload.Left > 0)
            {
                double back = payload.Left * weight;
                inventories.Remove(ammunition.InventoryId, ResourceIds.Ammunition, back);
                if (entities.TryGetComponent(aircraft.Field, out Airfield field) && inventories.Contains(field.InventoryId) &&
                    inventories.GetAddableQuantity(field.InventoryId, ResourceIds.Ammunition, back) is > 0 and var room) inventories.Add(field.InventoryId, ResourceIds.Ammunition, room);
            }

            payload = payload with { Load = payload.Wanted };
            weight = loads.GetRequired(entities.GetComponent<AircraftLoads>(unit).Of(payload.Load)).AmmunitionPerShot;
            if (aircraft.Step == AircraftStep.Ready) entities.SetComponent(unit, aircraft with { Step = AircraftStep.Service, Since = context.Tick });
        }

        double aboard = inventories.GetQuantity(ammunition.InventoryId, ResourceIds.Ammunition) + 1e-6;
        int rounds = Math.Min(gun.MagazineSize, (int)Math.Floor(aboard / gun.AmmunitionPerShot));
        int left = Math.Min(AircraftLoadRules.CountOf(payload.Load), (int)Math.Floor((aboard - rounds * gun.AmmunitionPerShot) / weight));
        return payload with { Left = left, Rounds = rounds, Salvo = 0, Loaded = true };
    }

    /// <summary>Releases everything that hits its place in the line when it leaves the aircraft now.</summary>
    private AircraftPayload Release(SimulationContext context, EntityId unit, in AirFlight flight, AircraftPayload payload)
    {
        EntityRegistry entities = context.Entities;
        if (payload.Left == 0 || context.Tick < payload.Next || IsGone(entities, flight)) return payload;
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position, velocity = entities.GetComponent<AirMovementState>(unit).Velocity with { Y = 0 };
        float speed = velocity.Length();
        if (speed < 1) return payload;
        Vector3 ahead = velocity / speed;
        // On the way there it may fly across the target in another direction.
        if (Vector3.Dot(ahead, new(MathF.Sin(flight.Heading), 0, MathF.Cos(flight.Heading))) < MathF.Cos(AheadRadians * 2)) return payload;

        ArtilleryWeaponDefinition weapon = loads.GetRequired(entities.GetComponent<AircraftLoads>(unit).Of(payload.Load));
        AmmunitionState ammunition = entities.GetComponent<AmmunitionState>(unit);
        bool line = flight.Kind == FlightOrderKind.AttackRun;
        while (payload.Left > 0)
        {
            int count = payload.Salvo > 0 ? payload.Salvo : payload.Left, index = count - payload.Left;
            Vector3 target = Ground(flight.Place), from = position + Rack(payload.Load, index, ahead);
            float fall = AircraftLoadRules.FallSeconds(from.Y - target.Y);
            Vector3 moving = LeadOf(entities, unit, flight), aim, way;
            float seconds;
            if (payload.Load == AircraftLoad.Rockets)
            {
                float distance = Flat(flight.Place - from);
                aim = Ground(AircraftLoadRules.Aim(flight.Place + moving * (distance / weapon.ProjectileSpeedMetersPerSecond), ahead, payload.Load, line, index, count));
                way = (aim - from) with { Y = 0 };
                distance = way.Length();
                if (distance is > RocketMeters or < LeastRocketMeters || Vector3.Dot(way / distance, ahead) < MathF.Cos(AheadRadians)) return payload;
                seconds = Vector3.Distance(aim, from) / weapon.ProjectileSpeedMetersPerSecond;
            }
            else
            {
                aim = AircraftLoadRules.Aim(flight.Place + moving * fall, ahead, payload.Load, line, index, count);
                Vector3 hit = from + velocity * fall;
                way = (aim - hit) with { Y = 0 };
                float left = Vector3.Dot(way, ahead);
                // Half a tick early or late is as close as it gets.
                if (left > speed * 0.5f / FixedTickClock.DefaultTicksPerSecond || left < -PastMeters || (way - ahead * left).Length() > BesideMeters) return payload;
                aim = Ground(hit);
                if (payload.Load == AircraftLoad.Clusters) aim = Ground(aim + new Vector3(ahead.Z, 0, -ahead.X) * ((index * 7 % 5 - 2) * 5));
                seconds = AircraftLoadRules.FallSeconds(from.Y - aim.Y);
            }

            if (!AmmunitionConsumption.TryConsume(inventories, ammunition, weapon.AmmunitionPerShot)) return payload with { Left = 0 };
            shells.Drop(context, unit, weapon, from, aim, seconds, falls: payload.Load != AircraftLoad.Rockets);
            payload = payload with { Left = payload.Left - 1, Salvo = count };
            Released++;
            if (payload.Load == AircraftLoad.Rockets) return payload with { Next = new(context.Tick.Value + (ulong)weapon.FireIntervalTicks) };
        }

        return payload;
    }

    /// <summary>An aircraft that comes after the others keeps its load when nothing is left of the target.</summary>
    private static bool IsGone(EntityRegistry entities, in AirFlight flight) => flight.Target.IsValid &&
        (!entities.IsAlive(flight.Target) || entities.TryGetComponent(flight.Target, out HealthState health) && health.IsDepleted);

    private Vector3 LeadOf(EntityRegistry entities, EntityId unit, in AirFlight flight) =>
        flight.Target.IsValid && entities.TryGetComponent(flight.Target, out GroundMovementState moving) && availability.IsTargetAvailable(unit, flight.Target)
            ? moving.Velocity with { Y = 0 } : default;

    /// <summary>The gun fires at whatever is in front of it, at the target of the flight first.</summary>
    private WeaponState Look(EntityRegistry entities, EntityId unit, in AirFlight? attack, WeaponState state)
    {
        WeaponDefinition gun = weapons.GetRequired(state.WeaponId);
        WorldTransform place = entities.GetComponent<WorldTransform>(unit);
        FactionId faction = entities.GetComponent<Combatant>(unit).Faction;
        FirePolicyState policy = FirePolicyRules.PolicyOf(entities, unit);
        EntityId best = EntityId.Invalid;
        float nearest = float.PositiveInfinity;
        if (attack is { Target.IsValid: true } order && CanHit(order.Target)) best = order.Target;
        else if (policy.Policy != FirePolicy.HoldFire)
        {
            spatialIndex.QueryRadius(place.Position, gun.RangeMeters, _near, new SpatialQueryFilter(), SpatialQueryOrder.StableEntityId);
            foreach (EntityId other in _near.Results)
            {
                if (!CanHit(other) || !policy.Permits(other, FirePolicyRules.ClassOf(entities, other))) continue;
                float distance = Vector3.DistanceSquared(place.Position, entities.GetComponent<WorldTransform>(other).Position);
                if (distance < nearest) (best, nearest) = (other, distance);
            }
        }

        return state with { Target = best, FireEnabled = best.IsValid && state.MagazineShotsRemaining > 0 };

        bool CanHit(EntityId other)
        {
            if (!entities.IsAlive(other) || !entities.TryGetComponent(other, out Combatant enemy) || enemy.Faction == faction || !entities.TryGetComponent(other, out Targetable target) ||
                !gun.Effectiveness.CanEngage(target.Class) || !entities.TryGetComponent(other, out HealthState health) || health.IsDepleted || entities.HasComponent<Passenger>(other) ||
                !entities.TryGetComponent(other, out WorldTransform there)) return false;
            float distance = Vector3.Distance(place.Position, there.Position);
            return distance <= gun.RangeMeters && distance >= gun.MinimumRangeMeters && CombatExecutionSystem.IsAhead(place, there.Position) && availability.IsTargetAvailable(unit, other);
        }
    }

    /// <summary>The place below the wings, from the middle of the aircraft.</summary>
    internal static Vector3 Rack(AircraftLoad load, int index, Vector3 ahead)
    {
        float side = index % 2 == 0 ? 1 : -1, outward = load switch { AircraftLoad.Bombs => index < 2 ? 4.3f : 3.1f, AircraftLoad.Rockets => 4.3f, _ => 3.1f };
        return new Vector3(ahead.Z, 0, -ahead.X) * (side * outward) - Vector3.UnitY * 1.2f;
    }

    private Vector3 Ground(Vector3 place) => place with { Y = terrain.TrySampleHeight(place.X, place.Z, out float height) ? height : place.Y };

    private static float Flat(Vector3 way) => new Vector2(way.X, way.Z).Length();
}

/// <summary>Chooses what the crew on the airfield hangs below the wings.</summary>
public sealed class SetAircraftLoadCommand : ISimulationCommand
{
    private readonly EntityId[] _units;

    public SetAircraftLoadCommand(PlayerId issuer, ReadOnlySpan<EntityId> units, AircraftLoad load, SimulationTick submittedAtTick)
    {
        TacticalCommandUtilities.ValidateIssuerAndUnits(issuer, units);
        if (!Enum.IsDefined(load)) throw new ArgumentOutOfRangeException(nameof(load));
        (Issuer, Load, SubmittedAtTick, _units) = (issuer, load, submittedAtTick, units.ToArray());
    }

    public PlayerId Issuer { get; }

    public ReadOnlySpan<EntityId> Units => _units;

    public AircraftLoad Load { get; }

    public SimulationTick SubmittedAtTick { get; }

    public SimulationTick ExecutedAtTick { get; private set; } = SimulationTick.Zero;

    public int AcceptedTargetCount { get; private set; }

    public int RejectedTargetCount { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ExecutedAtTick = context.Tick;
        AcceptedTargetCount = RejectedTargetCount = 0;
        foreach (EntityId unit in _units)
        {
            if (!context.Entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != Issuer ||
                !control.IsControllable || !context.Entities.TryGetComponent(unit, out AircraftPayload payload))
            {
                RejectedTargetCount++;
                continue;
            }

            context.Entities.SetComponent(unit, payload with { Wanted = Load });
            AcceptedTargetCount++;
        }
    }
}
