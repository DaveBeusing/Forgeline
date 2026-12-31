using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

public enum PlacementContextState : byte { None, Pending, Stale, Invalid, Valid, MissingMaterials, Warning }

public readonly record struct PlacementContextFeedbackView(
    PlacementContextState State, string Title, string Reason, string Hint,
    IReadOnlyList<PlayerActionResourceAmount>? Costs = null,
    SimulationSessionId SessionId = default, SimulationTick Tick = default,
    string PortInformation = "")
{
    /// <summary>What the building needs from the power network and what is free there.</summary>
    public string Power { get; init; } = "";
    public PlacementContextFeedbackView() : this(default, "", "", "") { }
    public bool Visible => State != PlacementContextState.None;
}

public static class PlacementContextFeedback
{
    public static PlacementContextFeedbackView Resolve(RtsBuildingPlacementController controller, PresentationSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (controller.Templates.IsActive) return controller.Templates.Context(snapshot);
        if (controller.Conveyor.IsActive) return controller.Conveyor.Context(snapshot);
        if (controller.IsDrawingLines)
        {
            var line = controller.Line.Context(controller.ActiveBuilding, snapshot);
            return line with { Hint = controller.Bindings.Text(line.Hint) };
        }
        if (controller.AwaitingResult)
            return new(PlacementContextState.Pending, "BUILDING PLACEMENT", "BUILD REQUEST PENDING",
                "WAIT A MOMENT", SessionId: snapshot?.SessionId ?? default, Tick: snapshot?.Tick ?? default);
        var view = Resolve(controller.ActiveBuilding, controller.PreviewFreshness, controller.Preview, snapshot);
        return view with { Hint = controller.Bindings.Text(view.Hint) };
    }

    public static PlacementContextFeedbackView Resolve(BuildingId building, PlacementPreviewFreshness freshness,
        BuildingPlacementPreview? preview, PresentationSnapshot? snapshot)
    {
        var view = ResolveCore(building, freshness, preview, snapshot);
        string ports = string.Empty;
        if (freshness == PlacementPreviewFreshness.Current && preview is { } current &&
            snapshot?.PlacementPreview is { } captured && captured.CompletedTick == snapshot.Tick &&
            captured.Preview == current)
        {
            if (current.ConveyorInput is { } input)
                ports = $"{HudText.Get("Placement.In")} {ConveyorPortText.Compass(input.Facing, true)}: {current.ConveyorInputMaterials}";
            if (current.ConveyorOutput is { } output)
                ports += (ports.Length > 0 ? "; " : "") + $"{HudText.Get("Placement.Out")} {ConveyorPortText.Compass(output.Facing, false)}: {current.ConveyorOutputMaterials}";
        }
        return view with { SessionId = snapshot?.SessionId ?? default, Tick = snapshot?.Tick ?? default, PortInformation = ports };
    }

    internal static PlayerConstructionActionReadModel? FindAction(BuildingId building, PresentationSnapshot? snapshot)
    {
        if (snapshot?.PlayerActions is { } actions && actions.SessionId == snapshot.SessionId && actions.Tick == snapshot.Tick)
            for (int i = 0; i < actions.Construction.Count; i++)
                if (actions.Construction[i].BuildingId == building) return actions.Construction[i];
        return null;
    }

    private static (string Text, bool Enough) Power(BuildingId building, PresentationSnapshot? snapshot)
    {
        if (snapshot?.PlayerExperience is not { } experience || experience.Tick != snapshot.Tick ||
            PlacementSurvey.Definition(building) is not { } definition) return ("", true);
        if (definition.PowerGeneration > 0) return ($"ADDS {definition.PowerGeneration:0} POWER", true);
        if (definition.PowerDemand <= 0) return ("", true);
        double free = Math.Max(0, experience.Power.Generation - experience.Power.Demand);
        return definition.PowerDemand <= free
            ? ($"NEEDS {definition.PowerDemand:0} POWER, {Math.Floor(free):0} FREE", true)
            : ($"NEEDS {definition.PowerDemand:0} POWER, ONLY {Math.Floor(free):0} FREE", false);
    }

    private static PlacementContextFeedbackView ResolveCore(BuildingId building, PlacementPreviewFreshness freshness,
        BuildingPlacementPreview? preview, PresentationSnapshot? snapshot)
    {
        if (!building.IsSpecified) return default;
        PlayerConstructionActionReadModel? action = FindAction(building, snapshot);
        string title = action?.DisplayName ?? "BUILDING PLACEMENT";
        if (freshness == PlacementPreviewFreshness.Stale)
            return new(PlacementContextState.Stale, title, "CHECKING THE LOCATION", "WAIT A MOMENT");
        if (freshness != PlacementPreviewFreshness.Current || preview is not { } current || current.BuildingId != building)
            return new(PlacementContextState.Pending, title, "CHECKING THE LOCATION", "MOVE THE POINTER TO A BUILDABLE LOCATION");
        if (!current.IsValid)
            return new(PlacementContextState.Invalid, title, PlayerActionDockHudModel.ResolvePlacementFailureLabel(current.Failure),
                current.Failure == BuildingPlacementFailureReason.TechnologyRequired
                    ? "H TECHNOLOGY / RESEARCH " + (action?.MissingTechnology ?? "THE REQUIRED UNLOCK").ToUpperInvariant() :
                current.Failure == BuildingPlacementFailureReason.ResourceDepositRequired
                    ? "PLACE THE EXTRACTOR ON A RESOURCE DEPOSIT" :
                building == BuildingIds.Airfield ? "USE ONE OF THE MARKED PLACES / Q E ROTATE" : "CHOOSE ANOTHER LOCATION / Q E ROTATE");
        if (action is { HasRequiredResources: false })
            return new(PlacementContextState.MissingMaterials, title, "MISSING CORE MATERIALS", "REPLENISH COMMAND CORE CONSTRUCTION STOCK", action.Costs);
        (string power, bool enough) = Power(building, snapshot);
        return new(enough ? PlacementContextState.Valid : PlacementContextState.Warning, title, "LOCATION FREE",
            "LEFT CLICK REQUEST / Q E ROTATE / ESC CANCEL", action?.Costs) { Power = power };
    }
}

internal static class ProductionContextFeedback
{
    public static string Explain(string reason) => reason switch
    {
        "NoInput" or "NO INPUT" or "MISSING INPUT" => "DELIVER INPUTS WITH CARGO / L LOGISTICS",
        "NoPower" or "NO POWER" => "ADD POWER GENERATION; CHECK THE POWER HUD",
        "OutputFull" or "OUTPUT FULL" => "MOVE OUTPUT TO STORAGE / L LOGISTICS",
        "Paused" or "PAUSED" => "CHECK PAUSED REQUEST / CANCEL IF NEEDED",
        "DesiredStockReached" or "TARGET REACHED" => "STOCK TARGET MET; CHANGE IT IF NEEDED",
        "MISSING MATERIALS" => "REPLENISH COMMAND CORE CONSTRUCTION STOCK",
        "TECH REQUIRED" => "H TECHNOLOGY / CHECK THE REQUIRED UNLOCK",
        _ => string.Empty
    };

    public static string WorkLabel(string reason) => reason switch
    {
        "NO INPUT" => "CURRENT WORK: NO INPUT",
        "NO POWER" => "CURRENT WORK: NO POWER",
        "OUTPUT FULL" => "CURRENT WORK: OUTPUT FULL",
        "PAUSED" => "CURRENT WORK: PAUSED",
        "TARGET REACHED" => "CURRENT WORK: STOCK TARGET MET",
        "UNSUPPORTED" => "CURRENT WORK: UNSUPPORTED",
        "INVENTORY" or "INVALID FACILITY" => "CURRENT WORK: INVALID FACILITY / INVENTORY",
        _ => string.Empty
    };
}
