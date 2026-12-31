using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const int MaximumHeldSquads = 4, HouseOrdersPerDecision = 2;
    private const int StormingSquads = 3;
    /// <summary>An enemy closer than this would shoot the squad at the door.</summary>
    private const float NearestThreatMeters = 45;
    private const float HouseThreatMeters = 260, HouseWalkMeters = 55, StormWalkMeters = 110, StepOutMeters = 30;
    /// <summary>The first quiet moment is no reason to come out again.</summary>
    private const uint ShortestStayTicks = 10 * FixedTickClock.DefaultTicksPerSecond;
    private const double HouseHealthShare = .35;

    private (GarrisonPlace Place, Stronghold House)[]? _knownHouses;

    /// <summary>Tells which buildings squads can enter. Without it the opponent leaves them alone.</summary>
    public GarrisonSystem? Garrisons { get; init; }

    // Squads that meet the enemy next to a house fight from inside. They stay as long as the fight lasts.
    private void HoldHouses(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        EntityRegistry entities = context.Entities;
        if (Garrisons is null || !configuration.Tools.HasFlag(OpponentTools.HoldHouses)) return;
        var held = new List<EntityId>();
        var squads = new List<EntityId>();
        foreach (EntityId unit in owned.CombatUnits)
        {
            if (!IsRifleSquad(owned, unit)) continue;
            if (entities.HasComponent<Garrison>(unit) || entities.HasComponent<GarrisonOrder>(unit)) held.Add(unit);
            else squads.Add(unit);
        }
        int inside = 0;
        foreach (EntityId unit in held)
        {
            // Without a reason to stay it steps out toward the base and takes orders again.
            if (entities.TryGetComponent(unit, out Garrison stay) && !entities.HasComponent<CloseCombat>(unit) &&
                (!IsFitForHouse(entities, unit, configuration) ||
                 FieldMedicineRules.IsCalm(entities, unit) && context.Tick.Value >= stay.EnteredAtTick.Value + ShortestStayTicks))
            {
                Vector3 position = PositionOf(entities, unit), home = controller.HomePosition - position;
                home.Y = 0;
                if (home.Length() > StepOutMeters) home *= StepOutMeters / home.Length();
                new MoveEntitiesCommand(controller.Player, [unit], position + home, context.Tick).Execute(context);
                continue;
            }
            owned.CombatUnits.Remove(unit);
            inside++;
        }
        if (intelligence.Contacts.Count == 0) return;
        int orders = 0;
        foreach (EntityId unit in squads)
        {
            if (inside >= MaximumHeldSquads || orders >= HouseOrdersPerDecision) return;
            Vector3 position = PositionOf(entities, unit);
            if (FieldMedicineRules.IsCalm(entities, unit) || !IsFitForHouse(entities, unit, configuration) || entities.HasComponent<ResupplyOrder>(unit) ||
                !TryFindThreat(intelligence, position, HouseThreatMeters, out Vector3 threat) ||
                !TryFindShelter(context, controller, intelligence, position, threat, out GarrisonPlace place)) continue;
            new MoveEntitiesCommand(controller.Player, [unit], position, context.Tick, shape: new() { Enter = place }).Execute(context);
            owned.CombatUnits.Remove(unit);
            Record(context, controller.Player, OpponentTools.HoldHouses, OpponentToolReason.EnemyNearby);
            inside++;
            orders++;
        }
    }

    // One house at a time, and only with enough squads next to it.
    private void StormHouses(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        EntityRegistry entities = context.Entities;
        if (Garrisons is null || !configuration.Tools.HasFlag(OpponentTools.AssaultHouses)) return;
        foreach (EntityId unit in owned.Units)
            if (entities.TryGetComponent(unit, out GarrisonOrder order) && order.Assault) return;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            if (!contact.IsCurrent || !contact.IsIdentified ||
                !_intelligence.TryResolveCurrentlyIdentifiedEntity(controller.Faction, contact.ContactKey, out EntityId enemy) ||
                !entities.TryGetComponent(enemy, out Garrison garrison) || !garrison.Place.IsHouse ||
                !Garrisons.TryGet(entities, garrison.Place, controller.Player, out Stronghold house)) continue;
            EntityId[] squads = [.. owned.CombatUnits
                .Where(unit => IsRifleSquad(owned, unit) && !entities.HasComponent<ResupplyOrder>(unit) && !entities.HasComponent<Garrison>(unit) &&
                    IsFitForHouse(entities, unit, configuration) && DistanceTo(house, PositionOf(entities, unit)) <= StormWalkMeters)
                // Assault squads go first.
                .OrderBy(unit => UnitRoles.Is(owned.UnitByEntity[unit], UnitRole.CloseAssault) ? 0 : 1)
                .ThenBy(unit => DistanceTo(house, PositionOf(entities, unit))).ThenBy(static unit => unit).Take(StormingSquads)];
            if (squads.Length < StormingSquads) continue;
            new MoveEntitiesCommand(controller.Player, squads, contact.LastKnownPosition, context.Tick,
                shape: new() { Enter = garrison.Place, Assault = true }).Execute(context);
            owned.CombatUnits.RemoveAll(squads.Contains);
            Record(context, controller.Player, OpponentTools.AssaultHouses, OpponentToolReason.EnemyInside);
            return;
        }
    }

    private bool TryFindShelter(SimulationContext context, SkirmishOpponentController controller, FactionIntelligenceSnapshot intelligence,
        Vector3 position, Vector3 threat, out GarrisonPlace best)
    {
        EntityRegistry entities = context.Entities;
        best = default;
        float shortest = HouseWalkMeters;
        _knownHouses ??= [.. Garrisons!.Houses.Order().Select(GarrisonPlace.OfHouse)
            .Select(place => (place, Garrisons.TryDescribe(entities, place, out Stronghold house) ? house : default)).Where(static item => item.Item2.Capacity > 0)];
        foreach ((GarrisonPlace place, Stronghold house) in _knownHouses)
            if (IsBetter(place, house) && Garrisons!.TryGet(entities, place, controller.Player, out _)) (shortest, best) = (DistanceTo(house, position), place);
        foreach (EntityId building in entities.Query<CompletedBuilding>(QueryIterationOrder.StableByEntityIndex))
        {
            CompletedBuilding own = entities.GetComponent<CompletedBuilding>(building);
            if (own.Owner != controller.Player || !GarrisonRules.CanHold(own.BuildingId)) continue;
            GarrisonPlace place = GarrisonPlace.OfBuilding(building);
            if (!Garrisons!.TryGet(entities, place, controller.Player, out Stronghold house) || !IsBetter(place, house)) continue;
            // A bunker is of no use against an enemy behind it.
            if (own.BuildingId == BuildingIds.Bunker && !GarrisonRules.IsInFront(entities.GetComponent<WorldTransform>(building), threat - position)) continue;
            (shortest, best) = (DistanceTo(house, position), place);
        }
        // The first house of the plan is also the default value.
        return shortest < HouseWalkMeters;

        bool IsBetter(GarrisonPlace place, in Stronghold house)
        {
            if (DistanceTo(house, position) >= shortest) return false;
            var middle = new Vector3(house.Walls.Middle.X, 0, house.Walls.Middle.Y);
            if (HorizontalDistanceSquared(middle, threat) < NearestThreatMeters * NearestThreatMeters) return false;
            return TakenPlaces(entities, controller.Player, place) < house.Capacity && !IsKnownEnemyInside(entities, controller, intelligence, place);
        }
    }

    // Only identified enemies count. Whoever waits inside unseen is a surprise, like for every other player.
    private bool IsKnownEnemyInside(EntityRegistry entities, SkirmishOpponentController controller, FactionIntelligenceSnapshot intelligence, GarrisonPlace place)
    {
        if (!place.IsHouse) return false;
        foreach (IntelligenceContact contact in intelligence.Contacts)
            if (contact.IsCurrent && contact.IsIdentified && _intelligence.TryResolveCurrentlyIdentifiedEntity(controller.Faction, contact.ContactKey, out EntityId enemy) &&
                entities.TryGetComponent(enemy, out Garrison garrison) && garrison.Place == place) return true;
        return false;
    }

    private static int TakenPlaces(EntityRegistry entities, PlayerId player, GarrisonPlace place)
    {
        int taken = 0;
        foreach (EntityId unit in entities.Query<Garrison, ControllableEntity>())
            if (entities.GetComponent<Garrison>(unit).Place == place && entities.GetComponent<ControllableEntity>(unit).Owner == player) taken++;
        foreach (EntityId unit in entities.Query<GarrisonOrder>())
            if (entities.GetComponent<GarrisonOrder>(unit) is var order && order.Place == place && order.Issuer == player) taken++;
        return taken;
    }

    /// <summary>Squads in or on the way to a house and teams that keep a place under fire do not chase single enemies.</summary>
    internal static bool HoldsPost(EntityRegistry entities, EntityId unit) =>
        entities.HasComponent<Garrison>(unit) || entities.HasComponent<GarrisonOrder>(unit) ||
        entities.TryGetComponent(unit, out CombatOrderState order) && order.Kind == CombatOrderKind.SuppressArea;

    private static bool IsRifleSquad(OwnedState owned, EntityId unit) =>
        owned.UnitByEntity.TryGetValue(unit, out UnitId type) && UnitRoles.Of(type).Has(UnitRole.LineInfantry);

    private static bool IsFitForHouse(EntityRegistry entities, EntityId unit, SkirmishOpponentConfiguration configuration) =>
        entities.TryGetComponent(unit, out HealthState health) && health.Current >= health.Maximum * HouseHealthShare &&
        (!entities.TryGetComponent(unit, out UnitCombatReadiness readiness) || readiness.Ammunition >= configuration.ResupplyThreshold);

    /// <summary>The nearest current contact that is not a mere obstacle.</summary>
    private static bool TryFindThreat(FactionIntelligenceSnapshot intelligence, Vector3 position, float radius, out Vector3 threat)
    {
        threat = default;
        float nearest = radius * radius;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            if (!contact.IsCurrent || IsIgnoredIdentity(contact.IdentityKey)) continue;
            float distance = HorizontalDistanceSquared(position, contact.LastKnownPosition);
            if (distance >= nearest) continue;
            nearest = distance;
            threat = contact.LastKnownPosition;
        }
        return nearest < radius * radius;
    }

    private static float DistanceTo(in Stronghold house, Vector3 position) => Vector2.Distance(house.Walls.Middle, new(position.X, position.Z));

    private static Vector3 PositionOf(EntityRegistry entities, EntityId unit) => entities.GetComponent<WorldTransform>(unit).Position;
}
