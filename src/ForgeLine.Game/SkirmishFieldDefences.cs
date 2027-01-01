using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const int UnfinishedDefences = 2;
    private const float NearestLineMeters = 90, FarthestLineMeters = 210, LineStepMeters = 20;
    private const float SideThreatMeters = 700, WorkerReachMeters = 260, SamePieceMeters = 5;

    // Guns decide more matches than anything else. The second one comes before support teams and everything that costs Steel in a line.
    private static bool HasFullBattery(OwnedState owned) =>
        GetUnitCount(owned, UnitIds.MobileArtillery) + GetPendingUnitCount(owned, UnitIds.MobileArtillery) >= 2;

    // One line across the threatened side: trenches in the middle, a weapon position and a bunker at the ends, wire in front.
    // Lateral and Ahead are meters from the middle of the line.
    private static readonly (BuildingId Building, float Lateral, float Ahead)[] DefenceLine =
    [
        (BuildingIds.Trench, -4, 0), (BuildingIds.Trench, 4, 0), (BuildingIds.WeaponPosition, 26, 0), (BuildingIds.Trench, -12, 0), (BuildingIds.Trench, 12, 0),
        (BuildingIds.BarbedWire, 0, 24), (BuildingIds.BarbedWire, -15, 24), (BuildingIds.BarbedWire, 15, 24), (BuildingIds.Bunker, -26, 0)
    ];

    /// <summary>The roads that field defences must not block.</summary>
    public LogisticsNetwork? Roads { get; init; }

    private void DigIn(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        FactionIntelligenceSnapshot intelligence, in SkirmishEconomyAssessment economy, SkirmishOpponentConfiguration configuration)
    {
        EntityRegistry entities = context.Entities;
        if (!configuration.Tools.HasFlag(OpponentTools.FieldDefences)) return;
        SendWorkers(context, controller, owned, squads: configuration.Commander.DefendsEarly || intelligence.Contacts.Any(contact => !contact.IsAir && !IsIgnoredIdentity(contact.IdentityKey) &&
            HorizontalDistanceSquared(contact.LastKnownPosition, controller.HomePosition) <= SideThreatMeters * SideThreatMeters));
        if (owned.FieldSites.Count >= UnfinishedDefences || !configuration.Commander.DefendsEarly && !HasLiveCoreAssaultForce(owned, configuration) || HasPendingBuildRequest(context, controller.Player, fieldDefences: true)) return;

        Vector3 enemy = SelectDeepOffensiveWaypoint(controller) - controller.HomePosition;
        bool steel = StoredQuantity(economy, ResourceIds.Steel) >= configuration.Commander.DefenceSteel && (configuration.Commander.DefendsEarly || HasFullBattery(owned));
        if (Continue(Side(enemy), Vector3.Normalize(enemy with { Y = 0 }))) return;
        // Whoever comes from another side gets a second line in his way.
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            Vector3 way = contact.LastKnownPosition - controller.HomePosition;
            if (contact.IsAir || IsIgnoredIdentity(contact.IdentityKey) || way.X * way.X + way.Z * way.Z is < 100 * 100 or > SideThreatMeters * SideThreatMeters || Side(way) == Side(enemy)) continue;
            Continue(Side(way), Side(way));
            return;
        }

        bool Continue(Vector3 side, Vector3 direction)
        {
            if (!TryFindLine(context, controller, side, direction, out Vector3 middle))
            {
                CallBuilder(context, controller, owned, controller.HomePosition + direction * (NearestLineMeters + LineStepMeters));
                return true;
            }
            var lateral = new Vector3(side.Z, 0, -side.X);
            foreach ((BuildingId building, float across, float ahead) in DefenceLine)
            {
                BuildingDefinition definition = _buildings[building];
                if (definition.Costs.Count > 0 && (!steel || !HasEngineer(entities, owned))) continue;
                BuildingOrientation orientation = Facing(side);
                Vector3 place = ConstructionGrid.Snap(middle + lateral * across + side * ahead, definition, orientation);
                if (HasPiece(entities, controller.Player, building, place)) continue;
                BuildingPlacementResult result = _placement.Evaluate(entities, controller.Player, building, place, orientation);
                if (!result.IsValid || !TrySelectConstructionSource(context, controller, owned, definition, out EntityId source) ||
                    definition.Fortification != FortificationKind.Trench && BlocksTraffic(context, controller, definition, result)) continue;
                var command = new BuildCommand(controller.Player, building, result.GroundPosition, orientation, source, context.Tick);
                command.Execute(context);
                if (!command.RequestEntity.IsValid) continue;
                Record(context, controller.Player, OpponentTools.FieldDefences, OpponentToolReason.ThreatenedSide);
                return true;
            }
            return false;
        }
    }

    // The nearest place in front of the base where the trenches fit. A line that has been started stays where it is.
    private bool TryFindLine(SimulationContext context, SkirmishOpponentController controller, Vector3 side, Vector3 direction, out Vector3 middle)
    {
        BuildingDefinition trench = _buildings[BuildingIds.Trench];
        BuildingOrientation orientation = Facing(side);
        var lateral = new Vector3(side.Z, 0, -side.X);
        Vector3? free = null;
        for (float distance = NearestLineMeters; distance <= FarthestLineMeters; distance += LineStepMeters)
        {
            middle = controller.HomePosition + direction * distance;
            int fitting = 0;
            foreach ((BuildingId building, float across, _) in DefenceLine)
            {
                if (building != BuildingIds.Trench) continue;
                Vector3 place = ConstructionGrid.Snap(middle + lateral * across, trench, orientation);
                if (HasPiece(context.Entities, controller.Player, building, place)) return true;
                if (free is null && _placement.Evaluate(context.Entities, controller.Player, building, place, orientation).IsValid) fitting++;
            }
            if (fitting >= 3) free ??= middle;
        }
        middle = free ?? default;
        return free.HasValue;
    }

    private static bool HasEngineer(EntityRegistry entities, OwnedState owned) => owned.Units.Exists(unit => ObstacleClearing.IsEngineer(entities, unit));

    // A site keeps its material back in the factory or the core that pays for it. Without an engineer nobody would ever build it,
    // and the factory would wait forever for the same steel.
    private void GiveUpUnstaffedSites(SimulationContext context, SkirmishOpponentController controller, OwnedState owned)
    {
        if (owned.FieldSites.Count == 0 || HasEngineer(context.Entities, owned)) return;
        foreach (EntityId site in owned.FieldSites)
            if (context.Entities.TryGetComponent(site, out ConstructionSite state) && state.ProgressTicks == 0 && _buildings[state.BuildingId].Costs.Count > 0 &&
                !context.Entities.HasComponent<ConstructionCancellationRequest>(site))
                new CancelConstructionCommand(controller.Player, site, context.Tick).Execute(context);
    }

    // Outside the building area somebody has to stand next to the place.
    private static void CallBuilder(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, Vector3 place)
    {
        EntityRegistry entities = context.Entities;
        foreach (EntityId unit in owned.Units)
        {
            if (!ObstacleClearing.IsEngineer(entities, unit) || HasOwnTask(entities, unit) || !IsNearHome(controller, PositionOf(entities, unit))) continue;
            owned.CombatUnits.Remove(unit);
            if (HorizontalDistanceSquared(PositionOf(entities, unit), place) > LineStepMeters * LineStepMeters && !TacticalCommandUtilities.TryGetMovementIntent(context, unit, out _))
                new MoveEntitiesCommand(controller.Player, [unit], place, context.Tick).Execute(context);
            return;
        }
    }

    // Engineers build first. Squads that have not left yet only dig themselves when an enemy is near, otherwise they are missing in the attack.
    private static void SendWorkers(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, bool squads)
    {
        EntityRegistry entities = context.Entities;
        foreach (EntityId site in owned.FieldSites)
        {
            bool taken = false;
            foreach (EntityId unit in owned.Units) taken |= entities.TryGetComponent(unit, out FieldWorkOrder work) && work.Target == site;
            if (taken) continue;
            Vector3 place = PositionOf(entities, site);
            EntityId worker = owned.Units
                .Where(unit => (squads ? FieldWork.WorkOf(entities, unit) > 0 : ObstacleClearing.IsEngineer(entities, unit)) && !HasOwnTask(entities, unit) && !entities.HasComponent<ResupplyOrder>(unit) && !entities.HasComponent<Garrison>(unit) &&
                    !entities.HasComponent<GarrisonOrder>(unit) && FieldMedicineRules.IsCalm(entities, unit) && !HasDeparted(context, controller, unit) &&
                    HorizontalDistanceSquared(PositionOf(entities, unit), place) <= WorkerReachMeters * WorkerReachMeters)
                .OrderByDescending(unit => FieldWork.WorkOf(entities, unit)).ThenBy(unit => HorizontalDistanceSquared(PositionOf(entities, unit), place)).ThenBy(static unit => unit)
                .FirstOrDefault();
            if (!worker.IsValid) continue;
            new MoveEntitiesCommand(controller.Player, [worker], place, context.Tick, shape: new() { Work = site }).Execute(context);
            owned.CombatUnits.Remove(worker);
        }
    }

    private bool BlocksTraffic(SimulationContext context, SkirmishOpponentController controller, BuildingDefinition definition, in BuildingPlacementResult place)
    {
        if (TakesNeededRoom(context, controller.Player, definition.Id, place)) return true;
        bool turned = place.Orientation is BuildingOrientation.East or BuildingOrientation.West;
        var half = new Vector3(turned ? definition.Footprint.Depth : definition.Footprint.Width, 0, turned ? definition.Footprint.Width : definition.Footprint.Depth) * .5f;
        return Roads is not null && FortificationRouteCheck.CrossesRoad(Roads, new(place.GroundPosition - half, place.GroundPosition + half));
    }

    private static bool HasPiece(EntityRegistry entities, PlayerId player, BuildingId building, Vector3 place)
    {
        foreach (EntityId piece in entities.Query<Fortification, WorldTransform>())
            if (FieldWork.IsOwn(entities, piece, player) && HorizontalDistanceSquared(PositionOf(entities, piece), place) <= SamePieceMeters * SamePieceMeters &&
                (entities.TryGetComponent(piece, out CompletedBuilding done) ? done.BuildingId : entities.GetComponent<ConstructionSite>(piece).BuildingId) == building) return true;
        return false;
    }

    /// <summary>The side of the base (x or z axis) that a way leads to. Field defences only stand along these axes.</summary>
    private static Vector3 Side(Vector3 way) => MathF.Abs(way.X) >= MathF.Abs(way.Z) ? new(MathF.Sign(way.X), 0, 0) : new(0, 0, MathF.Sign(way.Z));

    private static BuildingOrientation Facing(Vector3 side)
    {
        var best = BuildingOrientation.North;
        float highest = float.NegativeInfinity;
        foreach (BuildingOrientation orientation in Enum.GetValues<BuildingOrientation>())
        {
            float match = Vector3.Dot(Vector3.Transform(Vector3.UnitZ, BuildingFootprint.GetRotation(orientation)), side);
            if (match <= highest) continue;
            highest = match;
            best = orientation;
        }
        return best;
    }
}
