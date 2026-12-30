using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>How the opponent plays for sectors in a Front Line match.</summary>
public sealed partial class SkirmishOpponentSystem
{
    /// <summary>So many sectors are taken at the same time, with one squad each.</summary>
    private const int SectorParties = 3;
    private const float SectorArrivalMeters = 40;
    private Vector3?[] _sectorPlaces = [];

    /// <summary>The sectors of a Front Line match, otherwise nothing.</summary>
    internal FrontLineSystem? FrontLine { get; set; }

    // Single squads walk to the nearest sectors that nobody holds. They are free again as soon as the sector is taken.
    private void TakeSectors(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, SkirmishOpponentConfiguration configuration)
    {
        if (FrontLine is null || configuration.SectorGoalWeight <= 0) return;
        EntityRegistry entities = context.Entities;
        int[] open = [.. Enumerable.Range(0, FrontLine.Map.Sectors.Length)
            .Where(sector => FrontLine.OwnerOf(sector) != controller.Player && FrontLine.Supplies(controller.Player, sector) && SectorPlace(sector).HasValue)
            .OrderBy(sector => HorizontalDistanceSquared(SectorPlace(sector)!.Value, controller.HomePosition) / FrontLine.ValueOf(sector)).ThenBy(static sector => sector)
            .Take(SectorParties)];
        foreach (int sector in open)
        {
            Vector3 place = SectorPlace(sector)!.Value;
            EntityId squad = owned.CombatUnits
                .Where(unit => owned.UnitByEntity.TryGetValue(unit, out UnitId type) && UnitRoles.Of(type).Has(UnitRole.LineInfantry) && !entities.HasComponent<ResupplyOrder>(unit))
                .OrderBy(unit => HasPlace(unit, place) ? 0 : 1)
                .ThenBy(unit => HorizontalDistanceSquared(PositionOf(entities, unit), place)).ThenBy(static unit => unit)
                .FirstOrDefault();
            if (!squad.IsValid) return;
            owned.CombatUnits.Remove(squad);
            if (!HasPlace(squad, place))
                new AttackMoveCommand(controller.Player, [squad], place, context.Tick, FormationTemplate.Compact,
                    pursuitLeashMeters: ReconnaissancePursuitLeashMeters).Execute(context);
        }

        bool HasPlace(EntityId unit, Vector3 place) => entities.TryGetComponent(unit, out CombatOrderState order) && order.HasDestination &&
            HorizontalDistanceSquared(order.Destination, place) <= SectorArrivalMeters * SectorArrivalMeters;
    }

    // The main force goes for an enemy sector, unless the way to the enemy base is worth more.
    private Vector3 PreferSector(SkirmishOpponentController controller, Vector3 objective, SkirmishOpponentConfiguration configuration)
    {
        if (FrontLine is null || configuration.SectorGoalWeight <= 0) return objective;
        double best = 1 / Way(objective);
        for (int sector = 0; sector < FrontLine.Map.Sectors.Length; sector++)
        {
            PlayerId owner = FrontLine.OwnerOf(sector);
            if (!owner.IsSpecified || owner == controller.Player || SectorPlace(sector) is not { } place) continue;
            double worth = configuration.SectorGoalWeight * FrontLine.ValueOf(sector) / Way(place);
            if (worth <= best) continue;
            best = worth;
            objective = place;
        }

        return objective;

        double Way(Vector3 place) => 200 + Math.Sqrt(HorizontalDistanceSquared(controller.HomePosition, place));
    }

    // A site can always be reached. Any other sector center may lie in a river or a building, then open ground beside it will do.
    private Vector3? SectorPlace(int sector)
    {
        BattlefieldSectors map = FrontLine!.Map;
        if (_sectorPlaces.Length != map.Sectors.Length) _sectorPlaces = [.. Enumerable.Range(0, map.Sectors.Length).Select(Find)];
        return _sectorPlaces[sector];

        Vector3? Find(int index)
        {
            foreach (BattlefieldSiteDefinition site in _battlefield.Sites)
                if (map.Find(site.Position.X, site.Position.Z) == index) return site.Position;
            Vector2 center = map.Sectors[index].Center;
            var middle = new Vector3(center.X, _battlefield.Starts[0].CommandCorePosition.Y, center.Y);
            if (_navigation is null) return middle;
            var foot = NavigationCapabilities.For(NavigationMovementClass.Infantry);
            for (int ring = 0; ring <= 8; ring++)
                for (int direction = 0; direction < (ring == 0 ? 1 : 8); direction++)
                {
                    float angle = direction * MathF.Tau / 8;
                    Vector3 place = middle + new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * ring * 24;
                    if (map.Find(place.X, place.Z) == index && _navigation.World.Grid.IsOpenGround(place, foot)) return place;
                }

            return null;
        }
    }
}
