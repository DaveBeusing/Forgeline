using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Intelligence;
using ForgeLine.Assets;

namespace ForgeLine.Presentation;

internal readonly record struct HoverTooltipContent(
    string Title, string Role, string Status, string Hint,
    PlayerHoverSummary? World = null,
    IReadOnlyList<PlayerActionResourceAmount>? Costs = null,
    IReadOnlyList<PlayerActionResourceAmount>? Outputs = null,
    uint? ProductionTicks = null,
    string Requirement = "",
    IReadOnlyList<PlayerTechnologyPrerequisiteReadModel>? Prerequisites = null,
    string WorkStatus = "", string Explanation = "", UiSkinState VisualState = UiSkinState.Normal, bool WrapDetails = true,
    PlayerSelectionSummary? Selection = null, SelectedCombatGroup? Group = null,
    FormationTemplate Formation = default, PlayerCommandFeedback? Feedback = null,
    PlayerActionSnapshot? OwnedActions = null,
    string ActionTitle = "", string ActionStatus = "",
    ProductionInputInformation? ProductionInput = null,
    ProductionOutputStock? ProductionOutput = null,
    BuildingConveyorConnectionSnapshot? BuildingConveyors = null,
    string FireStatus = "", OrderSign Sign = OrderSign.None, RtsUiIcon Picture = RtsUiIcon.None,
    IReadOnlyList<HoverTooltipField>? Fields = null, bool Blocked = false);

/// <summary>A name and a value in one line. Both can be labels from the word list.</summary>
internal readonly record struct HoverTooltipField(string Label, string Value, bool Warning = false);

internal static class HoverTooltipResolver
{
    public static HoverTooltipContent? Resolve(PresentationSnapshot snapshot, in HoverTooltipView view,
        in PlayerActionPanelView panel, SelectedCombatGroup? group = null, FormationTemplate formation = default)
    {
        if (!view.Ready || view.SessionId != snapshot.SessionId ||
            snapshot.PlayerExperience is not { IsMatchComplete: false }) return null;
        if (view.SelectionStatus)
        {
            var ring = panel.Ring;
            var experience = snapshot.PlayerExperience.Value;
            if (!ring.UsesRing || !ring.Open || !ring.Resolved || !ring.Geometry.IsValid || panel.SelectionPending ||
                ring.Session != snapshot.SessionId || ring.Revision != view.MenuRevision ||
                ring.SelectionRevision != view.SelectionRevision || experience.Tick != snapshot.Tick ||
                (ring.SingleOwned && (experience.Selection.Count != 1 || experience.Selection.PrimaryEntity != ring.Entity)) ||
                (ring.Global && experience.Selection.Count != 0) ||
                (ring.Group is not null && (experience.Selection.Count != ring.Group.SelectedCount ||
                    !ring.Group.MatchesSelection(snapshot.PlayerActions?.Tactical?.SelectedEntities)))) return null;
            var content = new HoverTooltipContent(experience.Selection.Count == 0 ? "COMMANDS" : experience.Selection.DisplayName,
                SelectionInspectorHudModel.ResolveKindLabel(experience.Selection.Kind), "", "STATUS ONLY",
                Selection: experience.Selection,
                Group: ring.Group is not null && group?.Tick == snapshot.Tick && group.TotalCount == experience.Selection.Count ? group : null,
                Formation: formation, Feedback: experience.Feedback,
                FireStatus: snapshot.FireStatus is { } fire && fire.Tick == snapshot.Tick ? fire.Summary : "",
                BuildingConveyors: SelectionInspectorHudModel.ResolveConveyors(snapshot, experience.Selection),
                OwnedActions: experience.Selection.Count == 1 &&
                    snapshot.PlayerActions is { } actions &&
                    actions.SessionId == snapshot.SessionId && actions.Tick == snapshot.Tick &&
                    (actions.Logistics?.Entity == experience.Selection.PrimaryEntity ||
                     actions.Supply?.Entity == experience.Selection.PrimaryEntity ||
                     actions.Production?.Entity == experience.Selection.PrimaryEntity ||
                     actions.UnitProduction?.Entity == experience.Selection.PrimaryEntity)
                    ? actions : null,
                ProductionInput: snapshot.PlayerActions is { } inputActions &&
                    inputActions.SessionId == snapshot.SessionId && inputActions.Tick == snapshot.Tick &&
                    inputActions.ProductionInput?.Entity == experience.Selection.PrimaryEntity
                        ? inputActions.ProductionInput : null,
                ProductionOutput: snapshot.PlayerActions is { } outputActions &&
                    outputActions.SessionId == snapshot.SessionId && outputActions.Tick == snapshot.Tick &&
                    outputActions.ProductionOutput?.Entity == experience.Selection.PrimaryEntity
                        ? outputActions.ProductionOutput : null);
            if (view.ActionReady && ResolveDock(snapshot, view, panel) is { } action)
                content = content with { ActionTitle = action.Title, ActionStatus = action.Status,
                    Costs = action.Costs, Outputs = action.Outputs, ProductionTicks = action.ProductionTicks,
                    Requirement = action.Requirement, Prerequisites = action.Prerequisites,
                    WorkStatus = action.WorkStatus, Explanation = action.Explanation, Hint = action.Hint,
                    Sign = action.Sign, Picture = action.Picture, Fields = action.Fields, Blocked = action.Blocked };
            return content;
        }
        if (view.DockControl != 0) return ResolveDock(snapshot, view, panel);
        if (view.Contact.IsSpecified)
        {
            if (snapshot.Intelligence is not { } intelligence || intelligence.Tick != snapshot.Tick) return null;
            for (int i = 0; i < intelligence.Contacts.Count; i++)
            {
                var contact = intelligence.Contacts[i];
                if (contact.ContactKey == view.Contact && contact.IsCurrent && contact.State == IntelligenceState.Detected)
                {
                    string fire = snapshot.FireStatus is { Armed: > 0 } ? FireObstacleText.Get(new(FireObstacle.NotIdentified)) : "";
                    return contact.IsAir
                        ? new("AIR CONTACT", contact.IsHeard ? "HEARD / POSITION ROUGH" : "DETECTED", "IDENTITY UNAVAILABLE", "", FireStatus: fire)
                        : new("UNKNOWN CONTACT", contact.IsSignal ? "RADIO SIGNAL / POSITION ROUGH" : contact.IsHeard ? "SHOT HEARD / POSITION ROUGH" : "DETECTED", "IDENTITY UNAVAILABLE", "", FireStatus: fire);
                }
            }
            return null;
        }
        if (snapshot.Hover is not { } world || world.Entity != view.Entity ||
            world.SessionId != snapshot.SessionId || world.Tick != snapshot.Tick) return null;
        bool visible = false;
        foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
            if (instance.Entity == world.Entity && (instance.Visibility & RenderVisibilityMask.World) != 0)
            { visible = true; break; }
        if (!visible) return null;
        BuildingId building = world.OwnedDetails.CommonBuildingId;
        string role = world.Category switch
        {
            PlayerHoverCategory.Building when building == BuildingIds.Trench || building == BuildingIds.BarrierWall ||
                building == BuildingIds.WeaponPosition || building == BuildingIds.AirDefencePosition || building == BuildingIds.BarbedWire || building == BuildingIds.TankTraps ||
                building == BuildingIds.Minefield || building == BuildingIds.Bunker => "FIELD DEFENCE",
            PlayerHoverCategory.Building when building == BuildingIds.AidStation => "FIELD MEDICINE",
            PlayerHoverCategory.Building when building == BuildingIds.Helipad || building == BuildingIds.FieldHelipad => "HELICOPTER BASE",
            PlayerHoverCategory.Building when building == BuildingIds.Airfield => "AIR BASE",
            PlayerHoverCategory.Conveyor => "CONVEYOR INFRASTRUCTURE",
            PlayerHoverCategory.Deposit => "RESOURCE DEPOSIT",
            PlayerHoverCategory.Construction => "CONSTRUCTION",
            PlayerHoverCategory.IdentifiedContact => "IDENTIFIED HOSTILE",
            _ => RtsUiIconCatalog.Get(world.RoleIcon).ShortLabel
        };
        string hint = world.OwnedDetails.Count == 1 ? "LEFT CLICK TO SELECT" : string.Empty;
        List<HoverTooltipField>? worldFields = null;
        string explanation = (panel.Bindings ?? GameplayBindingRegistry.Default).Text(ProductionContextFeedback.Explain(world.OwnedDetails.Work.BlockReason));
        if (world.OwnedDetails.Count == 1 && snapshot.PlayerActions is { } selected && selected.SessionId == snapshot.SessionId && selected.Tick == snapshot.Tick)
        {
            if (selected.Logistics is { } logistics && logistics.Entity == world.Entity && logistics.Cargo is { } cargo)
            {
                explanation = LogisticsStatusCatalog.ServiceDetails(logistics.Service);
                worldFields = [new("Tip.CargoOrder", $"{HudText.Get(cargo.ResourceName)}, {Number(cargo.CargoQuantity)} / {Number(cargo.RequestedQuantity)}"),
                    new("Tip.Source", cargo.SourceName), new("Tip.Destination", cargo.DestinationName)];
            }
            else if (selected.Supply is { } supply && supply.Entity == world.Entity)
            {
                explanation = supply.IsFixedGun ? LogisticsStatusCatalog.FieldSupply(supply) : LogisticsStatusCatalog.ServiceDetails(supply.Service);
                worldFields = SupplyFields(supply);
            }
        }
        if (world.Deposit is { } deposit) worldFields = DepositFields(deposit, snapshot);
        foreach (CarrierView carrier in snapshot.Transports.Carriers)
            if (carrier.Vehicle == world.Entity) explanation = TransportText.Places(carrier.Inside, carrier.Expected, carrier.Capacity) + (explanation.Length > 0 ? ". " + explanation : "");
        foreach (MissileRackView rack in snapshot.Racks.Vehicles)
            if (rack.Vehicle == world.Entity) explanation = MissileRackText.Of(rack) + (explanation.Length > 0 ? ". " + explanation : "");
        foreach (HelipadView pad in snapshot.Helipads)
            if (pad.Pad == world.Entity) explanation = HelipadText.Describe(pad) + (explanation.Length > 0 ? ". " + explanation : "");
        foreach (AirfieldView field in snapshot.Airfields)
            if (field.Field == world.Entity) explanation = AirfieldText.Describe(field) + (explanation.Length > 0 ? ". " + explanation : "");
        foreach (ObstacleView obstacle in snapshot.Obstacles.Obstacles)
            if (obstacle.Entity == world.Entity) explanation = ObstacleText.Remaining(obstacle);
        if(world.Category==PlayerHoverCategory.Conveyor) explanation=world.Requirement;
        return new(world.DisplayName, role, world.ExtractionState, hint, world, Explanation: explanation,
            FireStatus: snapshot.FireStatus is { } status && status.Tick == snapshot.Tick && status.HoverTarget == world.Entity ? status.Hover : "",
            ProductionInput: world.ProductionInput, ProductionOutput: world.ProductionOutput, Fields: worldFields);
    }

    private static HoverTooltipContent? ResolveDock(PresentationSnapshot snapshot, in HoverTooltipView view,
        in PlayerActionPanelView panel)
    {
        var control = (PlayerActionDockControlKind)view.DockControl;
        var mode = view.DockMode;
        if (control == PlayerActionDockControlKind.Page && panel.Ring.Group is { } group && view.DockIndex <= -99)
        {
            int groupControl = -100 - view.DockIndex;
            if (view.DockIndex == -99) return new($"GROUP {group.Count} / SELECTED {group.SelectedCount}", "SELECTION TOOLS",
                panel.Ring.VisibleMembers < group.Count ? "PART OF SELECTION VISIBLE" : "SELECTION VISIBLE",
                "HIDDEN MEMBERS GET THE ORDER TOO", Sign: OrderSign.Select);
            if (groupControl is < 0 or > 11) return null;
            int participants = group.Participants(groupControl);
            return new(GroupActionRingContext.Label(groupControl), "GROUP SELECTION",
                group.HasOperationalFacts && panel.Ring.GroupFactsCurrent ? $"ELIGIBLE {participants} / SELECTED {group.SelectedCount}" : "UPDATING GROUP DATA", !group.HasOperationalFacts || !panel.Ring.GroupFactsCurrent ? "WAIT FOR CURRENT GROUP DATA" : participants == 0 ? "NO ELIGIBLE MEMBERS" :
                groupControl < 8 ? "FILTER CURRENT SELECTION; SAVED GROUP UNCHANGED" : "CLICK TO REQUEST", Sign: OrderSigns.Group(groupControl));
        }
        if (view.Contextual)
        {
            for (int i = 0; ContextualCommandModel.TryGet(snapshot, i, out var command,
                    ContextualCommandModel.HasPending(panel, snapshot), panel.SelectionPending, panel.Bindings); i++)
                if (command.Mode == mode && command.ItemIndex == view.DockIndex)
                    return new(command.Label, "SELECTION COMMAND", command.Availability.CanActivate
                        ? "AVAILABLE" : command.Availability.DisabledReason,
                        command.OpensMode ? command.Shortcut + " OPENS ADVANCED MODE" : (panel.Bindings ?? GameplayBindingRegistry.Default).Text("CLICK OR K / TAB / ENTER; WATCH COMMAND FEEDBACK"));
            return null;
        }
        if (control == PlayerActionDockControlKind.Mode)
            return new(PlayerActionDockHudModel.ResolveModeLabel(mode), "ACTION PANEL",
                "", "Tip." + mode, Sign: OrderSigns.Mode(mode), Fields: [new("Tip.Key", PlayerActionDockHudModel.ResolveModeShortcut(mode, panel.Bindings))]);
        if (panel.SelectionPending || !panel.IsOpen || panel.Mode != mode || snapshot.PlayerActions is not { } actions ||
            actions.SessionId != snapshot.SessionId || actions.Tick != snapshot.Tick) return null;
        if (panel.Ring.Group is { } currentGroup && !currentGroup.MatchesSelection(actions.Tactical?.SelectedEntities))
            return new("GROUP ACTION", "CURRENT SELECTION", "UPDATING SELECTION", "");
        if (control == PlayerActionDockControlKind.Page)
            return new(panel.Ring.UsesRing ? "RING NAVIGATION" : "PAGE CARDS", "ACTION NAVIGATION", "CHANGES SELECTION", "CLICK / WHEEL / TAB");
        int index = view.DockIndex;
        if (control != PlayerActionDockControlKind.Item && index != panel.SelectedIndex) return null;
        if (control == PlayerActionDockControlKind.Item &&
            (index < 0 || index >= PlayerActionDockInteractionLayout.GetItemCount(mode, actions))) return null;
        var state = PlayerActionDockHudModel.ResolveItemState(mode, index, actions, ContextualCommandModel.HasPending(panel, snapshot));
        bool item = control == PlayerActionDockControlKind.Item;
        bool enabled = item ? state.CanActivate : PlayerActionDockHudModel.CanUseControl(control, mode, index, panel, actions);
        string title = item ? PlayerActionDockHudModel.ResolveItemTitle(mode, index, actions) :
            ResolveControlTitle(control, mode);
        if (title.Length == 0) return null;
        string status = enabled ? "AVAILABLE" :
            !state.CanActivate && control is PlayerActionDockControlKind.Item or PlayerActionDockControlKind.Activate
                ? state.DisabledReason : "UNAVAILABLE IN CURRENT CONTEXT";
        string hint = !enabled ? string.Empty : item ? (panel.Ring.UsesRing ? "CLICK TO ACT / PARAMETERS TO EDIT" : "SELECT CARD / ENTER TO ACT") : "CLICK TO REQUEST";
        List<HoverTooltipField>? fields = null;
        IReadOnlyList<PlayerActionResourceAmount>? costs = null, outputs = null;
        uint? ticks = null;
        string requirement = mode == PlayerActionPanelMode.Tactical && panel.Ring.Group is { } selectedGroup && actions.Tactical is { } tactical
              ? $"ELIGIBLE {tactical.EligibleCount(index)} / SELECTED {selectedGroup.SelectedCount}; THE OTHERS KEEP THEIR ORDERS" : string.Empty;
        IReadOnlyList<PlayerTechnologyPrerequisiteReadModel>? prerequisites = null;
        if ((item || control == PlayerActionDockControlKind.Activate) && index >= 0 &&
            index < PlayerActionDockInteractionLayout.GetItemCount(mode, actions))
        {
            switch (mode)
            {
                case PlayerActionPanelMode.Construction:
                    costs = actions.Construction[index].Costs;
                    requirement = actions.Construction[index].MissingTechnology is { Length: > 0 } research ? "REQUIRES " + research.ToUpperInvariant()
                        : actions.Construction[index].RequiresResourceDeposit ? "REQUIRES RESOURCE DEPOSIT" : string.Empty;
                    break;
                case PlayerActionPanelMode.Production when actions.Production is { } production && index < production.QueueRecipes.Count:
                    costs = production.QueueRecipes[index].Inputs;
                    outputs = production.QueueRecipes[index].Outputs;
                    break;
                case PlayerActionPanelMode.UnitProduction when actions.UnitProduction is { } units && index < units.Units.Count:
                    costs = units.Units[index].Costs;
                    ticks = units.Units[index].ProductionTicks;
                    requirement = units.Units[index].TechnologyUnlocked ? string.Empty : "REQUIRES TECHNOLOGY";
                    break;
                case PlayerActionPanelMode.Logistics when actions.BridgeRepairs.Count > 0 &&
                    index < actions.BridgeRepairs.Count:
                    var bridge = actions.BridgeRepairs[index];
                    requirement = bridge.Details;
                    hint = bridge.Failure == BridgeRepairFailure.None ? "CLICK TO REPAIR / RESUME" : BridgeRepairText.Describe(bridge.Failure);
                    break;
                case PlayerActionPanelMode.Logistics when actions.Logistics is { } logistics:
                    if (index >= logistics.Policies.Count)
                    {
                        var input = logistics.Requirements[index - logistics.Policies.Count];
                        costs = input.Inputs;
                        fields = [new("Tip.Steps", Number(panel.LogisticsSteps))];
                        hint = "USE INPUTS PREPARES EDITOR; APPLY POLICY FOR EACH RESOURCE";
                    }
                    else
                    {
                        var stock = logistics.Policies[index];
                        requirement = index == panel.SelectedIndex ? panel.StockPreview : string.Empty;
                        status = stock.HasPolicy ? "POLICY SAVED" : "NO SAVED POLICY";
                        fields = StockFields(logistics, stock, index == panel.SelectedIndex ? panel : null);
                        hint = stock.FailureReason != LogisticsTransportRequestFailureReason.None ? LogisticsStatusCatalog.Advice(stock.FailureReason)
                            : logistics.IsCommandCore ? "SELECT MATERIAL / EDIT MIN MAX / APPLY STOCK ENABLES AUTO REFILL" : string.Empty;
                    }
                    break;
                case PlayerActionPanelMode.Supply when actions.Supply is { } supply:
                    if (supply.IsStaticProvider)
                    {
                        if (supply.HasLocalProviderInventory) fields = [new("Fuel", Number(supply.LocalProviderFuel)), new("Ammunition", Number(supply.LocalProviderAmmunition))];
                        else requirement = "LOCAL PROVIDER INVENTORY UNAVAILABLE";
                        hint = "LOGISTICS / APPLY POLICY REPLENISHES LOCAL PROVIDER STOCK"; break;
                    }
                    fields = SupplyFields(supply);
                    if (supply.IsFixedGun) hint = LogisticsStatusCatalog.FieldSupply(supply);
                    break;
                case PlayerActionPanelMode.Technology:
                    costs = actions.Technology[index].Costs;
                    if (actions.Technology[index].RequiredFacilityName.Length > 0) fields = [new("Tip.Facility", actions.Technology[index].RequiredFacilityName)];
                    hint = actions.Technology[index].EffectDescription;
                    prerequisites = actions.Technology[index].Prerequisites;
                    break;
            }
        }
        string workReason = mode switch
        {
            PlayerActionPanelMode.Production when actions.Production is { } processing => PlayerActionDockHudModel.ResolveProductionBlockLabel(processing.BlockReason),
            PlayerActionPanelMode.UnitProduction when actions.UnitProduction is { } factory => PlayerActionDockHudModel.ResolveUnitProductionBlockLabel(factory.BlockReason),
            _ => string.Empty
        };
        string explanation = (panel.Bindings ?? GameplayBindingRegistry.Default).Text(ProductionContextFeedback.Explain(enabled ? workReason : state.DisabledReason));
        if (mode == PlayerActionPanelMode.Logistics && actions.Logistics is { } logisticsHelp)
        {
            if (index >= 0 && index < logisticsHelp.Policies.Count)
                explanation = (logisticsHelp.IsCommandCore
                    ? "BELOW MIN: FREE OWN CARGO TRUCK COLLECTS SOURCE SURPLUS AND REFILLS TO MAX. INCOMING STOCK COUNTS; SHARED CAPACITY STILL APPLIES. "
                    : "MIN TRIGGERS REFILL USING STOCK + OUTSTANDING; TARGET REFILLS TO; MAX IS SAVED POLICY, NOT A HARD CAP. ") +
                    LogisticsStatusCatalog.Service(logisticsHelp.Policies[index].Service);
            else explanation = "CATALOG INPUTS; SHARED CAPACITY INCLUDES LOCAL STOCK AND OUTSTANDING DELIVERY DEMAND. PREVIEW CREATES NO ORDERS.";
            if (control is PlayerActionDockControlKind.CycleSecondary or PlayerActionDockControlKind.Increase or PlayerActionDockControlKind.Decrease)
                hint = index >= logisticsHelp.Policies.Count ? "ADJUST ADDITIONAL STEP COUNT WITH - / +" : panel.StockThresholdField switch
                {
                    PlayerStockThresholdField.Minimum => "MIN: REQUEST WHEN STOCK + OUTSTANDING FALLS BELOW THIS VALUE",
                    PlayerStockThresholdField.Maximum => "MAX: VALIDATED AND SAVED; DISPATCHER DOES NOT ENFORCE A HARD CAP",
                    _ => "TARGET: REFILL GOAL; ACTUAL SHARED STORAGE CAPACITY STILL APPLIES"
                };
        }
        return new(title, PlayerActionDockHudModel.ResolveModeLabel(mode), status, hint,
            Costs: costs, Outputs: outputs, ProductionTicks: ticks, Requirement: requirement, Prerequisites: prerequisites,
            WorkStatus: ProductionContextFeedback.WorkLabel(workReason),
            Explanation: explanation,
            VisualState: EconomicCardVisual.Resolve(mode, index, actions, ContextualCommandModel.HasPending(panel, snapshot)).State,
            Sign: item ? OrderSigns.Item(mode, index, actions) : OrderSigns.Control(control, mode),
            Picture: item ? PlayerActionDockHudModel.ResolveItemIcon(mode, index, actions) : RtsUiIcon.None, Fields: fields, Blocked: !enabled);
    }

    private static string Number(double value) => value.ToString("#,0.##", HudText.Numbers);

    private static List<HoverTooltipField> StockFields(PlayerLogisticsActionReadModel logistics, PlayerStockPolicyActionReadModel stock, in PlayerActionPanelView? draft)
    {
        var fields = new List<HoverTooltipField>
        {
            new("Tip.Here", Number(stock.CurrentQuantity)),
            new("Tip.FreeReserved", $"{Number(stock.AvailableQuantity)} / {Number(stock.ReservedQuantity)}"),
            new("Tip.OrderedComing", $"{Number(stock.RequestedQuantity)} / {Number(stock.AnnouncedQuantity)}"),
            new("Tip.Storage", $"{Number(logistics.InventoryQuantity)} / {Number(logistics.InventoryCapacity)}"),
            new("Tip.Limits", $"{Number(stock.DesiredMinimum)} / {Number(stock.DesiredTarget)}")
        };
        if (draft is { } edited) fields.Add(new("Tip.Draft", $"{Number(edited.StockMinimum)} / {Number(logistics.IsCommandCore ? edited.StockMaximum : edited.StockTarget)}"));
        fields.Add(new("Tip.Source", string.IsNullOrEmpty(stock.SourceName) ? "Tip.None" : stock.SourceName));
        fields.Add(new("Tip.Truck", stock.AssignedTruck.IsValid ? "Tip.OnTheWay" : "Tip.None"));
        if (stock.FailureReason == LogisticsTransportRequestFailureReason.NoTruckAvailable)
        {
            var fleet = logistics.CargoFleet;
            fields.Add(new("Tip.Fleet", $"{fleet.Total} / {fleet.Working}"));
            fields.Add(new("Tip.FleetIdle", $"{fleet.EmptyIdle} / {fleet.NoDriveFuel}", fleet.NoDriveFuel > 0));
        }
        if (!logistics.HasEnabledGraphNode) fields.Add(new("Tip.Network", "Tip.None", true));
        return fields;
    }

    private static List<HoverTooltipField> DepositFields(in DepositView deposit, PresentationSnapshot snapshot)
    {
        var fields = new List<HoverTooltipField>();
        Span<char> clock = stackalloc char[16];
        if (deposit.Left is { } left && deposit.Remaining > 0)
            fields.Add(new("Deposit.Left", clock[..ReadoutFormat.ShortClock(clock, left)].ToString(), left.TotalSeconds < DepositWatch.WarningSeconds));
        else if (deposit.IsOwn && deposit.Remaining > 0) fields.Add(new("Deposit.Left", HudText.Get("Deposit.Still")));
        fields.Add(new("Deposit.Holder", HudText.Get(deposit.Holder switch { MapSide.Own => "Deposit.Own", MapSide.Enemy => "Deposit.Enemy", _ => "Deposit.Nobody" })));
        if (!deposit.IsCurrent)
            fields.Add(new("Deposit.Seen", deposit.Seen is { } seen
                ? HudText.Get("Deposit.Ago").Replace("#", Number(Math.Floor((snapshot.Tick.Value - seen.Value) * snapshot.TickDuration.TotalMinutes)), StringComparison.Ordinal)
                : HudText.Get("Deposit.Never")));
        return fields;
    }

    private static List<HoverTooltipField>? SupplyFields(PlayerSupplyActionReadModel supply)
    {
        if (supply.IsFixedGun) return null;
        var fields = new List<HoverTooltipField>();
        if (supply.DriveFuelCapacity > 0) fields.Add(new("Tip.Tank", $"{Number(supply.DriveFuelQuantity)} / {Number(supply.DriveFuelCapacity)}"));
        if (supply.IsSupplyTruck)
        {
            fields.Add(new("Tip.CargoFuel", Number(supply.CargoFuel)));
            fields.Add(new("Tip.CargoAmmunition", Number(supply.CargoAmmunition)));
        }
        else
        {
            fields.Add(new("Tip.ProviderFuel", Number(supply.ProviderFuel)));
            fields.Add(new("Tip.ProviderAmmunition", Number(supply.ProviderAmmunition)));
        }
        return fields;
    }

    private static string ResolveControlTitle(PlayerActionDockControlKind control, PlayerActionPanelMode mode)
    {
        if (PlayerActionDockHudModel.ResolveFooterLabel(control, mode).Length == 0) return string.Empty;
        return control switch
        {
            PlayerActionDockControlKind.Activate => "ACTIVATE SELECTED ACTION",
            PlayerActionDockControlKind.Cancel => "CANCEL SELECTED REQUEST",
            PlayerActionDockControlKind.CyclePrimary => "CYCLE PRIORITY",
            PlayerActionDockControlKind.CycleSecondary => mode switch
            {
                PlayerActionPanelMode.Production => "CYCLE PRODUCTION MODE",
                PlayerActionPanelMode.Supply => "TOGGLE AUTOMATIC RESUPPLY",
                _ => "CYCLE STOCK THRESHOLD FIELD"
            },
            PlayerActionDockControlKind.DecreaseMinimum => "DECREASE REFILL TRIGGER",
            PlayerActionDockControlKind.IncreaseMinimum => "INCREASE REFILL TRIGGER",
            PlayerActionDockControlKind.DecreaseMaximum => "DECREASE REFILL GOAL",
            PlayerActionDockControlKind.IncreaseMaximum => "INCREASE REFILL GOAL",
            PlayerActionDockControlKind.Decrease => "DECREASE SELECTED VALUE",
            PlayerActionDockControlKind.Increase => "INCREASE SELECTED VALUE",
            _ => string.Empty
        };
    }
}
