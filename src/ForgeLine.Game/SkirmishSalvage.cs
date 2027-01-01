using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    // What is the easiest to do without. The plants and factories always have work, and a building with work cannot be demolished.
    private static readonly BuildingId[] SalvageOrder = [BuildingIds.StorageDepot, BuildingIds.LogisticsHub, BuildingIds.SupplyDepot, BuildingIds.PowerPlant];
    // Less power only slows the plants down. Without silicates they stand still anyway.
    private const int PowerPlantsToKeep = 1;
    // Without these two nothing else can be built.
    private static readonly ResourceId[] BuildingMaterials = [ResourceIds.FerrousOre, ResourceIds.Silicates];

    /// <summary>
    /// Extractors and power plants cost ore and silicates. Whoever loses the extractor for one of them with an empty store could never build either again.
    /// The opponent then demolishes a building that it can do without, and gets part of the price back like every player.
    /// </summary>
    private void SalvageForExtractors(SimulationContext context, SkirmishOpponentController controller, OwnedState owned)
    {
        foreach (ResourceId resource in BuildingMaterials)
            if (SalvageFor(context, controller, owned, resource)) return;
    }

    private bool SalvageFor(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, ResourceId resource)
    {
        double missing = PriceOf(BuildingIds.Extractor, resource) - Stored(context, controller, resource);
        if (missing <= 1e-9 || owned.ConstructionSites.Count > 0 || HasOperationalExtractor(context, owned, resource) ||
            HasPendingExtractor(context, owned, resource) || FindWorkableDeposits(context, controller, owned, resource).Count == 0) return false;
        EntityId[] candidates = [.. owned.Buildings.Where(building => IsSalvageable(context.Entities, building, resource, GetBuildingCount(owned, BuildingIds.PowerPlant) > PowerPlantsToKeep))
            .OrderBy(building => Array.IndexOf(SalvageOrder, context.Entities.GetComponent<CompletedBuilding>(building).BuildingId))
            .ThenBy(static building => building)];
        // If all of it together is not enough, nothing is gained by it.
        if (candidates.Length == 0 || candidates.Sum(building => Refund(context.Entities, building, resource)) + 1e-9 < missing) return false;
        new DemolishBuildingsCommand(controller.Player, [candidates[0]], context.Tick).Execute(context);
        return true;
    }

    private bool TryRestoreBuildingMaterial(SimulationContext context, SkirmishOpponentController controller, OwnedState owned)
    {
        foreach (ResourceId resource in BuildingMaterials)
            if (PowerPlantWaitsFor(context, controller, owned, resource) && !HasOperationalExtractor(context, owned, resource) &&
                !HasPendingExtractor(context, owned, resource) && TryIssueExtractor(context, controller, owned, resource)) return true;
        return false;
    }

    // The store has to pay for both. If it cannot, the extractor goes before the power plant.
    // At the beginning, before there is any plant, the first deliveries stay reserved for power.
    private bool PowerPlantWaitsFor(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, ResourceId resource) =>
        owned.ProductionFacilities.Count > 0 && GetBuildingCount(owned, BuildingIds.PowerPlant) > 0 && Stored(context, controller, resource) + 1e-9 <
            PriceOf(BuildingIds.PowerPlant, resource) + PriceOf(BuildingIds.Extractor, resource);

    private double Stored(SimulationContext context, SkirmishOpponentController controller, ResourceId resource) =>
        context.Entities.TryGetComponent(controller.PreferredConstructionSource, out InventoryStorage storage) && _inventories.Contains(storage.InventoryId)
            ? _inventories.GetAvailableQuantity(storage.InventoryId, resource) : 0;

    private double PriceOf(BuildingId building, ResourceId resource) =>
        _buildings[building].Costs.Where(cost => cost.ResourceId == resource).Sum(static cost => cost.Quantity);

    // A store that still holds something cannot be demolished.
    private bool IsSalvageable(EntityRegistry entities, EntityId building, ResourceId resource, bool sparePower) =>
        entities.TryGetComponent(building, out CompletedBuilding done) && (sparePower || done.BuildingId != BuildingIds.PowerPlant) && Array.IndexOf(SalvageOrder, done.BuildingId) >= 0 && Refund(entities, building, resource) > 0 &&
        (!entities.TryGetComponent(building, out InventoryStorage storage) || !_inventories.Contains(storage.InventoryId) ||
         _inventories.GetResourceQuantities(storage.InventoryId).Length == 0);

    private static double Refund(EntityRegistry entities, EntityId building, ResourceId resource) =>
        entities.TryGetComponent(building, out PaidBuildingMaterials paid)
            ? paid.Items.Where(cost => cost.ResourceId == resource).Sum(static cost => cost.Quantity) * BuildingDemolitionSystem.RefundedShare : 0;
}
