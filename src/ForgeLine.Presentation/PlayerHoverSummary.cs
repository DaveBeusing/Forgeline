using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

public enum PlayerHoverCategory : byte
{
    Unit,
    Building,
    Construction,
    Deposit,
    IdentifiedContact,
    Conveyor,
    Bridge
}

// Facts are authorized before publication. Unavailable numeric facts are nullable.
public readonly record struct PlayerHoverSummary(
    EntityId Entity,
    SimulationSessionId SessionId,
    SimulationTick Tick,
    PlayerHoverCategory Category,
    string DisplayName,
    RtsUiIcon RoleIcon,
    PlayerSelectionSummary OwnedDetails,
    double? RemainingQuantity = null,
    string ExtractionState = "",
    string Requirement = "",
    ProductionInputInformation? ProductionInput = null,
    ProductionOutputStock? ProductionOutput = null)
{
    public DepositView? Deposit { get; init; }
    /// <summary>The rank of an identified enemy unit. Own units have it in their details.</summary>
    public UnitRank EnemyRank { get; init; }
}

internal static class PlayerHoverSummaryFactory
{
    public static PlayerHoverSummary? Capture(
        SimulationContext context, PresentationExtractionContext extraction, EntityId entity, IReadOnlyList<DepositView>? deposits = null)
    {
        var entities = context.Entities;
        if (!entity.IsValid || !entities.IsAlive(entity) ||
            !entities.TryGetComponent(entity, out WorldTransform transform) ||
            !entities.TryGetComponent(entity, out VisualIdentity visual) ||
            ((uint)visual.Visibility & (uint)RenderVisibilityMask.World) == 0)
            return null;

        var scenario = extraction.Scenario;
        var faction = new FactionId(checked((uint)extraction.Player.Value));
        bool owned = entities.TryGetComponent(entity, out ControllableEntity control) &&
            control.Owner == extraction.Player;

        if (owned && entities.TryGetComponent(entity,out ConveyorPiece conveyor))
        {
            var detail=PlayerExperienceSnapshotFactory.CaptureSelection(entities,extraction.Player,new[]{entity},
                scenario.Inventories,scenario.Production,scenario.UnitProduction,
                scenario.Services.UnitDefinitions,scenario.Services.BuildingDefinitions);
            var row=ConveyorConstructionService.Capture(entities,extraction.Player,scenario.Inventories).First(p=>p.Entity==entity);
            string info=row.Flow is {} flow?FormattableString.Invariant(
                $"{flow.Cause} / IN {flow.InputPerSecond:0.##} PER SECOND / OUT {flow.OutputPerSecond:0.##} PER SECOND"):
                "STRUCTURAL PART";
            if(row.Cargo is {} cargo && cargo.Count>0)info+=" / "+string.Join(" / ",cargo.Select(c=>FormattableString.Invariant(
                $"{c.Quantity:0.##} ")+(scenario.Services.Resources.TryGet(c.ResourceId,out var resource)?resource.DisplayName:c.ResourceId.ToString())));
            return new(entity,scenario.Simulation.SessionId,context.Tick,PlayerHoverCategory.Conveyor,
                "Conveyor / "+ConveyorGeometry.Name(conveyor.Placement.Module),RtsUiIcon.CommandBuild,detail,
                ExtractionState:row.Status.ToString(),
                Requirement:info);
        }
        if (entities.HasComponent<BridgeCombat>(entity) &&
            scenario.Intelligence.IsEntityCurrentlyIdentified(faction, entity))
        {
            var infrastructure = entities.GetComponent<StrategicInfrastructure>(entity);
            var state = entities.GetComponent<StrategicInfrastructureState>(entity);
            var health = entities.GetComponent<ForgeLine.Combat.HealthState>(entity);
            string status = FormattableString.Invariant(
                $"{state.State.ToString().ToUpperInvariant()} / HP {health.Current:0}/{health.Maximum:0} / WORK {state.RestorationProgressTicks}/{infrastructure.RestorationTicks}");
            status += scenario.Battlefield.Crossings.Any(crossing => crossing.IsWeak && crossing.Key == infrastructure.Key)
                ? " / TOO WEAK FOR ASSAULT TANKS" : " / CARRIES ALL VEHICLES";
            bool paid = entities.TryGetComponent(entity, out BridgeRepairWork work);
            if (paid && work.Block != BridgeRepairFailure.None) status += " / " + BridgeRepairText.Describe(work.Block);
            return new(entity, scenario.Simulation.SessionId, context.Tick, PlayerHoverCategory.Bridge,
                infrastructure.Key, RtsUiIcon.UnitLogistics, PlayerSelectionSummary.Empty,
                ExtractionState: status, Requirement: paid ? "KIT PAID / PAYING PLAYER'S ENGINEER TO RESUME" :
                    "COMBAT ENGINEER WITHIN 32m / OWN STOCK WITHIN 64m / 120 STEEL + 20 ELECTRONICS");
        }
        if (owned)
        {
            var details = PlayerExperienceSnapshotFactory.CaptureSelection(entities, extraction.Player,
                new[] { entity }, scenario.Inventories, scenario.Production, scenario.UnitProduction,
                scenario.Services.UnitDefinitions, scenario.Services.BuildingDefinitions);
            if (details.Count != 1) return null;
            details = PlayerTacticalProtection.Attach(entities, extraction.Player, details, scenario.Services.Cover);
            var category = details.Kind switch
            {
                PlayerSelectionKind.Unit => PlayerHoverCategory.Unit,
                PlayerSelectionKind.Construction => PlayerHoverCategory.Construction,
                _ => PlayerHoverCategory.Building
            };
            return new(entity, scenario.Simulation.SessionId, context.Tick, category,
                details.DisplayName, SelectionInspectorHudModel.ResolveRoleIcon(details), details,
                ProductionInput: ProductionInputInformationCapture.Capture(context, extraction, entity),
                ProductionOutput: ProductionOutputStockCapture.Capture(context, extraction, entity));
        }

        bool positionVisible = scenario.Intelligence.GetTerrainState(faction,
            scenario.Intelligence.WorldToCell(transform.Position)) == IntelligenceState.Visible;
        if (entities.TryGetComponent(entity, out ResourceDeposit deposit))
        {
            DepositView? known = null;
            foreach (DepositView item in deposits ?? []) if (item.Deposit == entity) known = item;
            if (!positionVisible && known is null || !entities.TryGetComponent(entity, out WorldPresentationIdentity world) ||
                !world.Inspectable || !scenario.Services.Resources.TryGet(deposit.ResourceId, out var resource))
                return null;

            // Only a locally owned extractor may publish its operational state.
            double remaining = known?.Remaining ?? deposit.RemainingQuantity;
            string state = remaining <= 0 ? "DEPLETED" : "AVAILABLE";
            foreach (EntityId extractorEntity in entities.Query<ResourceExtractor>())
            {
                var extractor = entities.GetComponent<ResourceExtractor>(extractorEntity);
                if (extractor.Deposit != entity || extractor.Owner != faction) continue;
                state = extractor.State.ToString();
                break;
            }
            string requirement = scenario.Services.BuildingDefinitions.TryGet(BuildingIds.Extractor, out var mine)
                ? mine.DisplayName : string.Empty;
            return new(entity, scenario.Simulation.SessionId, context.Tick, PlayerHoverCategory.Deposit,
                resource.DisplayName, RtsUiIcon.CommandBuild, PlayerSelectionSummary.Empty,
                remaining, state, requirement) { Deposit = known };
        }

        // Hostile metrics, inventory, work, supply and orders never cross this boundary.
        if (!entities.TryGetComponent(entity, out IntelligenceSignature signature) ||
            signature.Faction == faction || !scenario.Intelligence.IsEntityCurrentlyIdentified(faction, entity))
            return null;
        string name = "IDENTIFIED CONTACT";
        RtsUiIcon icon = RtsUiIcon.MinimapVisibleEnemy;
        if (entities.TryGetComponent(entity, out UnitIdentity unit) &&
            scenario.Services.UnitDefinitions.TryGet(unit.UnitId, out var unitDefinition))
        {
            name = unitDefinition.DisplayName;
            icon = RtsUiIconCatalog.ResolveUnitSymbol(unit.UnitId);
        }
        else if (entities.TryGetComponent(entity, out CompletedBuilding building) &&
            scenario.Services.BuildingDefinitions.TryGet(building.BuildingId, out var buildingDefinition))
        {
            name = buildingDefinition.DisplayName;
            icon = RtsUiIconCatalog.ResolveBuildingSymbol(building.BuildingId);
        }
        return new(entity, scenario.Simulation.SessionId, context.Tick, PlayerHoverCategory.IdentifiedContact,
            name, icon, PlayerSelectionSummary.Empty) { EnemyRank = UnitExperienceRules.RankOf(entities, entity) };
    }
}
