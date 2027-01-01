using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    // What is the easiest to do without. The plants and factories always have work, and a building with work cannot be demolished.
    private static readonly BuildingId[] SalvageOrder = [BuildingIds.StorageDepot, BuildingIds.LogisticsHub, BuildingIds.SupplyDepot];

    /// <summary>
    /// Extractors and power plants cost silicates. Whoever loses the extractor for silicates with an empty store could never build either again.
    /// The opponent then demolishes a building that it can do without, and gets part of the price back like every player.
    /// </summary>
    private void SalvageForSilicates(SimulationContext context, SkirmishOpponentController controller, OwnedState owned)
    {
        double missing = SilicatesOf(BuildingIds.Extractor) - StoredSilicates(context, controller);
        if (missing <= 1e-9 || owned.ConstructionSites.Count > 0 || HasOperationalExtractor(context, owned, ResourceIds.Silicates) ||
            HasPendingExtractor(context, owned, ResourceIds.Silicates) || FindWorkableDeposits(context, controller, owned, ResourceIds.Silicates).Count == 0) return;
        EntityId[] candidates = [.. owned.Buildings.Where(building => IsSalvageable(context.Entities, building))
            .OrderBy(building => Array.IndexOf(SalvageOrder, context.Entities.GetComponent<CompletedBuilding>(building).BuildingId))
            .ThenBy(static building => building)];
        // If all of it together is not enough, nothing is gained by it.
        if (candidates.Length == 0 || candidates.Sum(building => Refund(context.Entities, building)) + 1e-9 < missing) return;
        new DemolishBuildingsCommand(controller.Player, [candidates[0]], context.Tick).Execute(context);
    }

    private bool PowerPlantWaitsForSilicates(SimulationContext context, SkirmishOpponentController controller, OwnedState owned) =>
        GetBuildingCount(owned, BuildingIds.PowerPlant) > 0 && StoredSilicates(context, controller) + 1e-9 < SilicatesOf(BuildingIds.PowerPlant);

    private double StoredSilicates(SimulationContext context, SkirmishOpponentController controller) =>
        context.Entities.TryGetComponent(controller.PreferredConstructionSource, out InventoryStorage storage) && _inventories.Contains(storage.InventoryId)
            ? _inventories.GetAvailableQuantity(storage.InventoryId, ResourceIds.Silicates) : 0;

    private double SilicatesOf(BuildingId building) =>
        _buildings[building].Costs.Where(static cost => cost.ResourceId == ResourceIds.Silicates).Sum(static cost => cost.Quantity);

    // A store that still holds something cannot be demolished.
    private bool IsSalvageable(EntityRegistry entities, EntityId building) =>
        entities.TryGetComponent(building, out CompletedBuilding done) && Array.IndexOf(SalvageOrder, done.BuildingId) >= 0 && Refund(entities, building) > 0 &&
        (!entities.TryGetComponent(building, out InventoryStorage storage) || !_inventories.Contains(storage.InventoryId) ||
         _inventories.GetResourceQuantities(storage.InventoryId).Length == 0);

    private static double Refund(EntityRegistry entities, EntityId building) =>
        entities.TryGetComponent(building, out PaidBuildingMaterials paid)
            ? paid.Items.Where(static cost => cost.ResourceId == ResourceIds.Silicates).Sum(static cost => cost.Quantity) * BuildingDemolitionSystem.RefundedShare : 0;
}
