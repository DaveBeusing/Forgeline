using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;

namespace ForgeLine.Game;

/// <summary>A way through the research. Every path ends with a project that costs Rare Elements.</summary>
public enum TechnologyPath : byte
{
    /// <summary>The first project, which opens all paths.</summary>
    Basics = 0,
    Industry = 1,
    Army = 2,
    Missiles = 3
}

/// <summary>What finished research changes for its side. Without such a project every value stays as it was.</summary>
public static class ResearchEffects
{
    public static double ExtractionFactor(EntityRegistry entities, FactionId side) =>
        side.IsSpecified ? Percent(entities, new PlayerId(side.Value), 25, TechnologyIds.DeepExtraction, 25) / 100.0 : 1;

    /// <summary>The speed of processing in percent.</summary>
    public static int ProcessingPercent(EntityRegistry entities, EntityId facility) =>
        entities.TryGetComponent(facility, out ControllableEntity building) && building.Owner.IsSpecified
            ? Percent(entities, building.Owner, 25, TechnologyIds.ContinuousProcessing, 25) : 100;

    /// <summary>Trucks that are on the road get the larger bed as well.</summary>
    public static double TruckLoadFactor(EntityRegistry entities, PlayerId player) =>
        TechnologyStateQueries.IsCompleted(entities, player, TechnologyIds.BulkHaulage) ? 1.5 : 1;

    public static UnitRank StartingRank(EntityRegistry entities, PlayerId player) =>
        TechnologyStateQueries.IsCompleted(entities, player, TechnologyIds.VeteranCadre) ? UnitRank.Veteran : UnitRank.None;

    internal static void Apply(EntityRegistry entities, InventoryStore inventories, UnitDefinitionCatalog? units, PlayerId player, TechnologyId technology)
    {
        if (technology != TechnologyIds.BulkHaulage) return;
        foreach (EntityId truck in entities.Query<CargoTransport, UnitIdentity>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<CargoTransport>(truck).Owner == player && units?.TryGet(entities.GetComponent<UnitIdentity>(truck).UnitId, out UnitDefinition? definition) == true)
                Enlarge(entities, inventories, truck, definition);
    }

    /// <summary>Supply Trucks keep their load, because their fuel and ammunition have places of their own.</summary>
    internal static void Enlarge(EntityRegistry entities, InventoryStore inventories, EntityId truck, UnitDefinition definition)
    {
        if (definition.IsSupplyTruck || !entities.TryGetComponent(truck, out CargoTransport transport)) return;
        double capacity = definition.CargoCapacity * TruckLoadFactor(entities, transport.Owner);
        if (capacity <= transport.Capacity) return;
        inventories.RaiseTotalCapacity(transport.CargoInventory, capacity);
        entities.SetComponent(truck, new CargoTransport(transport.CargoInventory, capacity, transport.Owner));
    }

    private static int Percent(EntityRegistry entities, PlayerId player, int own, TechnologyId technology, int automated) =>
        100 + (TechnologyStateQueries.IsCompleted(entities, player, technology) ? own : 0) +
        (TechnologyStateQueries.IsCompleted(entities, player, TechnologyIds.AutomatedIndustry) ? automated : 0);
}
