using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;

namespace ForgeLine.Game;

/// <summary>What is different at the start of a match in which a town is held.</summary>
internal static class HoldTheLineSetup
{
    // The attackers arrive at the edge of the map. Only the controller stays, because it leads them.
    internal static void RemoveBase(EntityRegistry entities, PlayerId attacker, EntityId controller)
    {
        var gone = new List<EntityId>();
        foreach (EntityId entity in entities.Query<ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
            if (entity != controller && entities.GetComponent<ControllableEntity>(entity).Owner == attacker) gone.Add(entity);
        foreach (EntityId entity in entities.Query<CommandCoreObjective>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<CommandCoreObjective>(entity).Owner == attacker && !gone.Contains(entity)) gone.Add(entity);
        foreach (EntityId entity in gone) entities.DestroyEntity(entity);
    }

    // The garrison stands on open ground around the center, on the side of the base first.
    internal static void PlaceGarrison(UnitFactory factory, UnitDefinitionCatalog units, HierarchicalPathfinder paths, PlayerId defender, Vector3 town, Vector3 home)
    {
        float towardsHome = MathF.Atan2(home.X - town.X, home.Z - town.Z);
        int step = 0;
        foreach ((UnitId type, int count) in HoldTheLineRules.Garrison)
            for (int i = 0; i < count; i++)
            {
                UnitDefinition definition = units[type] with { InitialFuelFraction = 1, InitialAmmunitionFraction = 1 };
                var capabilities = NavigationCapabilities.For(definition.MovementClass);
                Vector3 place = town;
                for (; step < 240; step++)
                {
                    // Golden angle: neighbours never end up beside each other.
                    float angle = towardsHome + step * 2.39996f, distance = 12 + MathF.Sqrt(step) * 9;
                    Vector3 candidate = town + new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * distance;
                    // A yard behind walls is open ground too, but nobody gets out of it.
                    if (!paths.World.Grid.IsOpenGround(candidate, capabilities) ||
                        paths.FindPath(candidate, town, capabilities, projectBlockedEndpoints: true).Path is not { } way || !paths.World.Grid.IsOpenLine(candidate, way.Waypoints[0], capabilities.MovementClass != NavigationMovementClass.Infantry)) continue;
                    place = candidate;
                    step++;
                    break;
                }

                factory.Create(definition, place, defender);
            }
    }
}
