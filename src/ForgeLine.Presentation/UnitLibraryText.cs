using System.Globalization;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>What the player reads about a unit in the list of the main menu.</summary>
public static class UnitLibraryText
{
    private static readonly Lazy<UnitDefinitionCatalog> Units = new(DirectorateContent.CreateUnitCatalog);
    private static readonly Lazy<ResourceCatalog> Resources = new(InitialResourceDefinitions.CreateCatalog);
    private static readonly Lazy<BuildingDefinitionCatalog> Buildings = new(DirectorateContent.CreateBuildingCatalog);
    private static readonly Lazy<TechnologyDefinitionCatalog> Technologies = new(DirectorateTechnologyDefinitions.CreateCatalog);

    public static string Name(UnitDefinition unit) => UnitMenuText.Name(unit.DisplayName);

    /// <summary>Values, strengths, weaknesses and what the unit needs.</summary>
    public static FrontendPanelView Panel(UnitDefinition unit)
    {
        UnitFacts facts = UnitFacts.Of(unit);
        string[] names = UnitMenuText.ValueNames, values = UnitMenuText.Values(facts);
        var lines = new List<FrontendPanelLineView> { new(UnitMenuText.Text("Task"), UnitMenuText.Group(facts.Group)) };
        // The list of a factory has no room for the words.
        (names[2], values[2]) = (UnitMenuText.Text("Pace"), values[2] + " km/h");
        for (int index = 0; index < names.Length; index++) lines.Add(new(names[index], values[index] == "-" ? UnitMenuText.Text("None") : values[index]));
        foreach (string text in UnitMenuText.Matchups(facts)) if (text.Length > 0) lines.Add(new("", text));
        if (Carrier(unit) is { } carrier) lines.Add(new(UnitMenuText.Text("Carrier"), Name(carrier)));
        else if (Factory(unit) is { } factory) lines.Add(new(UnitMenuText.Text("Factory"), HudText.Get(factory)));
        if (Research(unit) is { } research) lines.Add(new(UnitMenuText.Text("Needs"), HudText.Get(research)));
        lines.Add(new(UnitMenuText.Text("Time"), UnitMenuText.Text("Seconds", Math.Ceiling(unit.ProductionTicks / (double)FixedTickClock.DefaultTicksPerSecond))));
        lines.Add(new("", UnitMenuText.Text("Price", Price(unit))));
        return new("UNT", Name(unit), lines);
    }

    /// <summary>The values in one line, for a window without room for the panel.</summary>
    public static string Summary(UnitDefinition unit) =>
        string.Join("  ", UnitMenuText.ValueNames.Zip(UnitMenuText.Values(UnitFacts.Of(unit)), static (name, value) => name + " " + value));

    internal static string? Factory(UnitDefinition unit) =>
        Buildings.Value.Definitions.FirstOrDefault(building => (building.UnitProductionCapabilities & unit.RequiredProductionCapability) != 0)?.DisplayName;

    /// <summary>The team that brings a drone. No factory builds it on its own.</summary>
    internal static UnitDefinition? Carrier(UnitDefinition unit) => Units.Value.Definitions.FirstOrDefault(other => other.LaunchedDrone == unit.Id);

    internal static string? Research(UnitDefinition unit) => !unit.RequiredTechnologyCapability.IsSpecified ? null :
        Technologies.Value.Definitions.FirstOrDefault(technology => technology.Unlocks.Contains(unit.RequiredTechnologyCapability))?.DisplayName;

    private static string Price(UnitDefinition unit) => string.Join(", ", unit.Costs.Select(static cost =>
        string.Create(CultureInfo.InvariantCulture, $"{HudText.Get(Resources.Value.TryGet(cost.ResourceId, out ResourceDefinition? resource) ? resource!.DisplayName : "")} {cost.Quantity:0}")));
}
