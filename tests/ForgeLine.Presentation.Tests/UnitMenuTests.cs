using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class UnitMenuTests
{
    private const int Width = 1600, Height = 900;

    [Theory]
    [InlineData(1280, 720, "en")]
    [InlineData(1280, 720, "de")]
    [InlineData(1920, 1080, "en")]
    [InlineData(1920, 1080, "de")]
    [InlineData(3840, 2160, "en")]
    [InlineData(3840, 2160, "de")]
    public void EveryRowFitsWithoutCutTextInBothLanguages(int width, int height, string language)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            foreach (UnitProductionCapability capability in (UnitProductionCapability[])[UnitProductionCapability.Infantry, UnitProductionCapability.Vehicle, UnitProductionCapability.Logistics, UnitProductionCapability.Vehicle | UnitProductionCapability.Logistics])
            {
                foreach (double stock in (double[])[0, 100_000])
                {
                    PlayerUnitProductionFacilityActionReadModel facility = Facility(capability, stock);
                    GameplayHudLayout layout = GameplayHudLayout.Create(width, height, 96);
                    UnitMenuLayout places = UnitMenuLayout.Create(layout, facility.Units);
                    HudRect[] all = [places.Switch, .. places.Rows, .. places.Repeats, .. places.Headings.Select(static heading => heading.Bounds), .. places.Lines];
                    Assert.All(all, item => Assert.True(!item.IsEmpty && item.X >= places.Panel.X && item.Right <= places.Panel.Right + .1f && item.Y >= places.Panel.Y && item.Bottom <= places.Panel.Bottom + .1f, $"{item} in {places.Panel}"));
                    for (int one = 0; one < all.Length; one++)
                        for (int two = one + 1; two < all.Length; two++) Assert.False(Overlap(all[one], all[two]), $"{one} and {two}");
                    Assert.False(Overlap(places.Panel, layout.Minimap) || Overlap(places.Panel, layout.TopStatusBar) || Overlap(places.Panel, layout.CrewBounds));

                    float size = places.TextSize, scale = places.Scale;
                    for (int index = 0; index < facility.Units.Count; index++)
                    {
                        PlayerUnitProductionActionReadModel unit = facility.Units[index];
                        HudRect row = places.Rows[index];
                        Fits(unit.DisplayName, UnitMenuLayout.Cell(row, UnitMenuLayout.NameAt, UnitMenuLayout.ValuesAt), size, true);
                        Fits(UnitMenuText.Obstacle(unit), UnitMenuLayout.Cell(row, UnitMenuLayout.ValuesAt, UnitMenuLayout.TimeAt), size);
                        Assert.InRange(unit.Costs.Count, 1, 4);
                        for (int item = 0; item < unit.Costs.Count; item++) Fits(UnitMenuText.Amount(unit.Costs[item]), UnitMenuLayout.Cost(row, item, out _), size);
                        Fits(UnitMenuText.Time(unit), UnitMenuLayout.Cell(row, UnitMenuLayout.TimeAt, 1), size);
                        Fits(UnitMenuText.Text("Repeat"), places.Repeats[index], size, true);
                        string[] values = UnitMenuText.Values(unit.Facts), names = UnitMenuText.ValueNames;
                        for (int column = 0; column < values.Length; column++)
                        {
                            Fits(values[column], OperationsHudSurface.Column(row, column), size);
                            Fits(names[column], OperationsHudSurface.Column(row, column), size);
                        }

                        string[] details = UnitMenuText.Details(unit, true, "M");
                        for (int line = 0; line < details.Length; line++) Fits(details[line], places.Lines[line], size, line == 0);
                    }

                    foreach (UnitMenuLayout.GroupHeading heading in places.Headings) Fits(UnitMenuText.Group(heading.Group), heading.Bounds with { Width = heading.Bounds.Width * UnitMenuLayout.ValuesAt }, size, true);
                    Fits(UnitMenuText.Text("Values"), places.Switch, size);
                    Fits(UnitMenuText.Text("Prices"), places.Switch, size);

                    void Fits(string text, HudRect place, float height, bool bold = false)
                    {
                        float room = place.Width - 6 * scale, used = OperationsHudSurface.FitText(text, room, height, bold);
                        Assert.True(UiFontMetrics.Default.Measure(text, used, bold) <= room && (height < 14 || width < 1920 || used >= 14), $"'{text}' at {used:0.0} of {height:0.0} in {room:0}");
                    }
                }
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }

        static bool Overlap(in HudRect a, in HudRect b) => a.X < b.Right - .1f && b.X < a.Right - .1f && a.Y < b.Bottom - .1f && b.Y < a.Bottom - .1f;
    }

    [Fact]
    public void TwoInputsOrderAnyOfTheFirstTenUnitsAndTheModifiersOrderMore()
    {
        PlayerUnitProductionFacilityActionReadModel facility = Facility(UnitProductionCapability.Infantry, 100_000);
        var menu = new Menu(new(facility.Entity, default, default, default, default, 0,
            [.. facility.Units.Select(static unit => new PlayerUnitProductionActionReadModel(unit.UnitId, unit.DisplayName, unit.Costs, unit.ProductionTicks) { Facts = unit.Facts })], []));
        PlatformKey[] digits = [PlatformKey.D1, PlatformKey.D2, PlatformKey.D3, PlatformKey.D4, PlatformKey.D5, PlatformKey.D6, PlatformKey.D7, PlatformKey.D8, PlatformKey.D9, PlatformKey.D0];
        for (int index = 0; index < Math.Min(digits.Length, menu.Facility.Units.Count); index++)
        {
            Assert.Equal(PlayerActionPanelMode.UnitProduction, menu.Controller.Mode);
            PlayerActionRequest request = menu.Press(digits[index]);
            Assert.Equal((PlayerActionRequestKind.QueueUnitProduction, menu.Facility.Units[index].UnitId, 1), (request.Kind, request.UnitId, request.UnitCount));
            // The control groups do not hear the number key.
            Assert.False(menu.Input.WasKeyPressed(digits[index]));
        }

        Assert.Equal(5, menu.Press(PlatformKey.D1, PlatformKey.LeftShift).UnitCount);
        Assert.Equal(RepeatOrder.MaximumBatch, menu.Press(PlatformKey.D1, PlatformKey.LeftControl).UnitCount);
        PlayerActionRequest repeat = menu.Press(PlatformKey.D2, PlatformKey.LeftControl, PlatformKey.LeftShift);
        Assert.Equal((PlayerActionRequestKind.RepeatUnitProduction, menu.Facility.Units[1].UnitId), (repeat.Kind, repeat.UnitId));
    }

    [Fact]
    public void APressOnTheRowOrdersAndTheButtonBesideItStartsAndEndsTheRepeatOrder()
    {
        PlayerUnitProductionFacilityActionReadModel facility = Facility(UnitProductionCapability.Vehicle, 100_000);
        int open = facility.Units.ToList().FindIndex(static unit => unit.TechnologyUnlocked);
        UnitId unit = facility.Units[open].UnitId;
        var menu = new Menu(facility);
        UnitMenuLayout places = UnitMenuLayout.Create(GameplayHudLayout.Create(Width, Height, 96), facility.Units);
        Assert.Equal((PlayerActionRequestKind.QueueUnitProduction, unit), Kind(menu.Click(places.Rows[open])));
        Assert.True(menu.Controller.PointerCaptured);
        Assert.Equal(open, menu.View.UnitMenu.Hovered);
        Assert.Equal((PlayerActionRequestKind.RepeatUnitProduction, unit), Kind(menu.Click(places.Repeats[open])));

        menu = new Menu(Facility(UnitProductionCapability.Vehicle, 100_000, unit));
        Assert.Equal((PlayerActionRequestKind.RepeatUnitProduction, UnitId.None), Kind(menu.Click(places.Repeats[open])));
        Assert.False(menu.View.UnitMenu.ShowsValues);
        Assert.Equal(PlayerActionRequestKind.None, menu.Click(places.Switch).Kind);
        Assert.True(menu.View.UnitMenu.ShowsValues);

        static (PlayerActionRequestKind, UnitId) Kind(in PlayerActionRequest request) => (request.Kind, request.UnitId);
    }

    [Fact]
    public void WithoutMaterialNothingIsOrderedAndTheMissingMaterialIsNamed()
    {
        var menu = new Menu(Facility(UnitProductionCapability.Infantry, 0));
        Assert.Equal(PlayerActionRequestKind.None, menu.Press(PlatformKey.D1).Kind);
        Assert.Contains("Steel", menu.Controller.Feedback, StringComparison.Ordinal);
    }

    [Fact]
    public void StrengthsAndWeaknessesComeFromTheMeasuredBattles()
    {
        UnitDefinition[] units = [.. DirectorateContent.CreateUnitCatalog().Definitions.Where(static unit => unit.RequiredProductionCapability is not (UnitProductionCapability.Field or UnitProductionCapability.Air or UnitProductionCapability.Runway))];
        var keys = units.Select(static unit => unit.Key).ToHashSet(StringComparer.Ordinal);
        Assert.All(units, unit => Assert.NotEmpty(UnitMatchups.Of(unit.Key)));
        Assert.All(units, unit => Assert.All(UnitMatchups.Of(unit.Key), other =>
        {
            Assert.Contains(other.Key, keys);
            Assert.InRange(other.Value, -1, 1);
            Assert.Equal(-other.Value, UnitMatchups.Of(other.Key).Single(back => back.Key == unit.Key).Value, 9);
        }));
        UnitFacts missiles = Facts(UnitIds.AntiTankTeam), tank = Facts(UnitIds.MainBattleTank), truck = Facts(UnitIds.CargoTruck);
        Assert.NotEmpty(missiles.GoodAgainst);
        Assert.NotEmpty(missiles.WeakAgainst);
        Assert.Empty(missiles.GoodAgainst.Intersect(missiles.WeakAgainst));
        Assert.True(tank.FrontArmour > 0 && tank.RangeMeters > 0 && tank.KilometersPerHour > 0);
        Assert.Equal(0, truck.RangeMeters);

        // Nobody is praised for beating a unit that can shoot at aircraft only.
        Assert.All(Facility(UnitProductionCapability.Infantry | UnitProductionCapability.Vehicle | UnitProductionCapability.Logistics, 0).Units, static row =>
            Assert.DoesNotContain(row.Facts!.GoodAgainst, static name => name is "Air-Defence Launcher" or "Air-Defence Team"));

        static UnitFacts Facts(UnitId unit) => Facility(UnitProductionCapability.Infantry | UnitProductionCapability.Vehicle | UnitProductionCapability.Logistics, 0).Units.Single(row => row.UnitId == unit).Facts!;
    }

    [Fact]
    public void TheQueueFilterSkipsGroupsThatNoFactoryBuilds()
    {
        GlobalProductionFactory factory = GlobalProductionTests.Factory(new(1, 1)) with { Groups = 1 << (int)UnitGroup.Tank | 1 << (int)UnitGroup.AirDefence };
        var data = new GlobalProductionSnapshot(new(1), new(1), new(1), [factory], [], 1, 1);
        GlobalProductionFilter filter = GlobalProductionFilter.All;
        var seen = new List<GlobalProductionFilter>();
        do seen.Add(filter = data.Next(filter)); while (filter != GlobalProductionFilter.All);
        Assert.Equal([GlobalProductionFilter.Selected, GlobalProductionFilter.Tanks, GlobalProductionFilter.AirDefence, GlobalProductionFilter.Blocked, GlobalProductionFilter.Deposits, GlobalProductionFilter.All], seen);
        Assert.All(Enum.GetValues<UnitGroup>(), group => Assert.False(string.IsNullOrEmpty(UnitMenuText.Group(group)) || UnitMenuText.ShortGroup(group).Length > 6));
    }

    [Fact]
    public void NamesOfGroupsCostNoMemoryInEveryFrame()
    {
        for (int group = 0; group < UnitGroups.Count; group++) _ = SelectedCombatGroup.TypeLabel(group);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int group = 0; group < UnitGroups.Count; group++) _ = SelectedCombatGroup.TypeLabel(group);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>The menu of a factory that builds everything of these kinds, read from a real match.</summary>
    internal static PlayerUnitProductionFacilityActionReadModel Facility(UnitProductionCapability capability, double stock, UnitId repeated = default)
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        PlayerId player = new(1);
        EntityId core = match.GetBase(player).CommandCore;
        InventoryId inventory = match.Inventories.CreateInventory(new InventorySpecification(1e6));
        if (stock > 0)
            foreach (ResourceDefinition resource in match.Services.Resources.Definitions) match.Inventories.Add(inventory, resource.Id, stock);
        entities.AddComponent(core, new UnitProductionFacility(inventory, capability, player, Vector3.Zero, SimulationTick.Zero));
        if (repeated.IsSpecified) match.Simulation.SubmitCommand(PlayerUnitProductionActionCommand.SetRepeat(player, core, repeated, SimulationTick.Zero), match.Simulation.CurrentTick.Next());
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([core]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        match.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        PlayerUnitProductionFacilityActionReadModel facility = Assert.IsType<PlayerUnitProductionFacilityActionReadModel>(snapshot.PlayerActions?.UnitProduction);
        Assert.Equal(repeated, facility.RepeatedUnit);
        Assert.Equal(facility.Units.OrderBy(static unit => unit.Group).Select(static unit => unit.UnitId), facility.Units.Select(static unit => unit.UnitId));
        return facility;
    }

    private sealed class Menu
    {
        private readonly PresentationSnapshot _snapshot;

        internal Menu(PlayerUnitProductionFacilityActionReadModel facility)
        {
            Facility = facility;
            _snapshot = PlayerActionPanelTests.CreateSnapshot(unitProduction: facility);
            Controller.Update(Input, _snapshot, Width, Height);
            Press(PlatformKey.U);
        }

        internal PlayerUnitProductionFacilityActionReadModel Facility { get; }
        internal InputState Input { get; } = new();
        internal PlayerActionPanelController Controller { get; } = new();
        internal PlayerActionPanelView View => Controller.CreateView(Width, Height, _snapshot.PlayerActions);

        internal PlayerActionRequest Press(PlatformKey key, params PlatformKey[] held)
        {
            foreach (PlatformKey other in held) PlayerActionPanelTests.Press(Input, other);
            PlayerActionPanelTests.Press(Input, key);
            PlayerActionRequest request = Update();
            PlayerActionPanelTests.Release(Input, key);
            Update();
            foreach (PlatformKey other in held) PlayerActionPanelTests.Release(Input, other);
            Update();
            return request;
        }

        internal PlayerActionRequest Click(HudRect place)
        {
            GlobalProductionTests.Edge(Input, PlatformInputEventKind.MouseButtonDown, place);
            Update();
            GlobalProductionTests.Edge(Input, PlatformInputEventKind.MouseButtonUp, place);
            return Update();
        }

        private PlayerActionRequest Update()
        {
            Controller.Update(Input, _snapshot, Width, Height);
            return Controller.TryTakeRequest(out PlayerActionRequest request) ? request : default;
        }
    }
}
