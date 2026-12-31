using System.Globalization;
using System.Numerics;
using System.Reflection;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Presentation.Tests.OverviewSymbolTests;

namespace ForgeLine.Presentation.Tests;

public sealed class MapSymbolTests
{
    private const int Width = 1920, Height = 1080;
    private static readonly PlayerId Local = new(1), Foreign = new(2);
    private static readonly AxisAlignedBounds Bounds = new(Vector3.Zero, new(4096, 40, 4096));

    [Fact]
    public void EveryUnitAndBuildingTypeHasASymbol()
    {
        Assert.All(Ids<UnitId>(typeof(UnitIds)), unit =>
        {
            Assert.True(MapSymbolCatalog.IsType(MapSymbolCatalog.Unit(unit.Id)), $"{unit.Name} needs a sign in MapSymbolCatalog.Unit.");
            Assert.False(MapSymbolCatalog.IsStructure(MapSymbolCatalog.Unit(unit.Id)));
        });
        Assert.All(Ids<BuildingId>(typeof(BuildingIds)), building =>
            Assert.True(MapSymbolCatalog.IsStructure(MapSymbolCatalog.Building(building.Id)), $"{building.Name} needs a sign in MapSymbolCatalog.Building."));
        Assert.Equal([RtsUiIcon.SymbolMachineGun, RtsUiIcon.SymbolAntiTank, RtsUiIcon.SymbolMortar, RtsUiIcon.SymbolMedic, RtsUiIcon.SymbolInfantryCarrier],
            new[] { UnitIds.MachineGunTeam, UnitIds.AntiTankTeam, UnitIds.MortarTeam, UnitIds.FieldMedic, UnitIds.InfantryFightingVehicle }.Select(MapSymbolCatalog.Unit));
        Assert.Equal([RtsUiIcon.SymbolAidStation, RtsUiIcon.SymbolBarbedWire, RtsUiIcon.SymbolTankTraps, RtsUiIcon.SymbolMinefield, RtsUiIcon.SymbolBunker],
            new[] { BuildingIds.AidStation, BuildingIds.BarbedWire, BuildingIds.TankTraps, BuildingIds.Minefield, BuildingIds.Bunker }.Select(MapSymbolCatalog.Building));
        Assert.Equal([RtsUiIcon.SymbolHelipad, RtsUiIcon.SymbolFieldHelipad, RtsUiIcon.SymbolAirfield], new[] { BuildingIds.Helipad, BuildingIds.FieldHelipad, BuildingIds.Airfield }.Select(MapSymbolCatalog.Building));
        Assert.Equal(RtsUiIcon.SymbolUnidentified, MapSymbolCatalog.Unit(default));
        Assert.Equal(RtsUiIcon.SymbolUnidentified, MapSymbolCatalog.Building(new(ConveyorGeometry.MenuBase)));

        static IEnumerable<(string Name, T Id)> Ids<T>(Type type) => type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(T)).Select(field => (field.Name, (T)field.GetValue(null)!));
    }

    [Fact]
    public void ANewTypeGetsTheSignOfItsBranchUntilItHasItsOwn()
    {
        var units = DirectorateContent.CreateUnitCatalog();
        RtsUiIcon Branch(UnitId id) { Assert.True(units.TryGet(id, out var unit)); return MapSymbolCatalog.Branch(unit); }
        Assert.Equal([RtsUiIcon.SymbolInfantry, RtsUiIcon.SymbolInfantry, RtsUiIcon.SymbolLightArmor, RtsUiIcon.SymbolArtillery, RtsUiIcon.SymbolCargo, RtsUiIcon.SymbolSupply],
            new[] { UnitIds.RifleSquad, UnitIds.CombatEngineer, UnitIds.MainBattleTank, UnitIds.MobileArtillery, UnitIds.CargoTruck, UnitIds.SupplyTruck }.Select(Branch));
        var buildings = InitialBuildingDefinitions.CreateCatalog();
        RtsUiIcon Purpose(BuildingId id) { Assert.True(buildings.TryGet(id, out var building)); return MapSymbolCatalog.Purpose(building); }
        Assert.Equal([RtsUiIcon.SymbolPower, RtsUiIcon.SymbolSmelter, RtsUiIcon.SymbolVehicleProduction, RtsUiIcon.SymbolRadar, RtsUiIcon.SymbolFortification],
            new[] { BuildingIds.PowerPlant, BuildingIds.Refinery, BuildingIds.Barracks, BuildingIds.Radar, BuildingIds.Trench }.Select(Purpose));
        Assert.Equal(RtsUiIcon.SymbolUnidentified, MapSymbolCatalog.Unit(new(9999)));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void EverySymbolHasAPictureAndANameInBothLanguages(string culture)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new(culture);
            var symbols = Enum.GetValues<RtsUiIcon>().Where(MapSymbolCatalog.IsSymbol).ToArray();
            Assert.Equal(symbols.Length, symbols.Select(MapSymbolCatalog.Label).Distinct().Count());
            Assert.All(symbols, symbol =>
            {
                Assert.False(MapSymbolCatalog.IsSymbol(MapSymbolCatalog.Picture(symbol)));
                Assert.NotNull(GameplayHudArtwork.Icon(MapSymbolCatalog.Picture(symbol), 24));
                Assert.True(RtsUiIconCatalog.TryGet(symbol, out var definition) && definition.Icon == symbol);
            });
            Assert.Equal(culture == "de-DE" ? "SCHÜTZENPANZER" : "INFANTRY CARRIER", MapSymbolCatalog.Label(RtsUiIcon.SymbolInfantryCarrier));
            Assert.Equal(culture == "de-DE" ? "GEGNER" : "ENEMY", MapSymbolCatalog.Label(MapSide.Enemy));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void AReportShowsOnlyWhatThePlayerSideLearned()
    {
        // The contact was identified once, then only detected, then lost.
        EntityId tank = new(9, 1);
        var store = new FactionIntelligenceStore();
        void Observe(ulong tick, IntelligenceState state)
        {
            store.BeginTick(new(tick));
            store.Observe(new(1), tank, new(new(2), UnitIds.MainBattleTank.Value), new(2000, 0, 2000), state, store.CurrentTick);
        }
        OverviewSymbol Seen()
        {
            var symbols = new OverviewSymbols();
            symbols.Update(Snapshot([], store.Capture(new(1), Bounds)), Camera(6000), Local, Width, Height, 1);
            return Assert.Single(symbols.Symbols.ToArray());
        }

        Observe(1, IntelligenceState.Identified);
        store.BeginTick(new(5));
        Assert.Equal((RtsUiIcon.SymbolArmor, MapSide.Enemy, false, 1ul), (Seen().Icon, Seen().Side, Seen().Current, Seen().LastSeen.Value));
        Observe(6, IntelligenceState.Detected);
        Assert.Equal((RtsUiIcon.SymbolUnidentified, MapSide.Unknown, true), (Seen().Icon, Seen().Side, Seen().Current));
        store.BeginTick(new(9));
        Assert.Equal((RtsUiIcon.SymbolUnidentified, MapSide.Unknown, false, 6ul), (Seen().Icon, Seen().Side, Seen().Current, Seen().LastSeen.Value));

        Assert.Equal(RtsUiIcon.SymbolRadar, MapSymbolCatalog.Report(BuildingConstructionSystem.IdentityKeyOf(BuildingIds.Radar)));
        Assert.Equal(RtsUiIcon.SymbolUnidentified, MapSymbolCatalog.Report(0));
        Assert.Equal(RtsUiIcon.SymbolUnidentified, MapSymbolCatalog.Report(BridgeCombat.IdentityKey));
    }

    [Fact]
    public void TheMinimapNamesSideAndTypeOfEveryObject()
    {
        Vector3 at = new(2000, 0, 2000);
        var enemyCore = Building(3, at, BuildingIds.CommandCore) with { Selectable = new(Foreign, ControllableEntityCategory.Building) };
        var symbols = RtsMinimapModelBuilder.Build(Snapshot([Unit(1, at, Local), Unit(2, at, Foreign, UnitIds.MobileArtillery), enemyCore,
            Building(4, at, BuildingIds.PowerPlant)]), Bounds, Local).Symbols.Where(symbol => symbol.Kind != RtsMinimapSymbolKind.Objective);
        Assert.Equal([(MapSide.Own, RtsUiIcon.SymbolArmor), (MapSide.Enemy, RtsUiIcon.SymbolArtillery), (MapSide.Enemy, RtsUiIcon.SymbolCommand), (MapSide.Own, RtsUiIcon.SymbolPower)],
            symbols.Select(symbol => (symbol.Side, symbol.Type)));
    }

    [Fact]
    public void GroupsNameTheMostFrequentTypeTheirSizeAndTheirWeakestMember()
    {
        Vector3 at = new(2048, 0, 2048);
        RenderInstance[] units = [.. Enumerable.Range(1, 7).Select(i => Unit((uint)i, at + Vector3.UnitX * i * .1f, Local,
            i is 1 or 5 ? UnitIds.RifleSquad : UnitIds.MainBattleTank))];
        var members = units.Select(unit => new CombatGroupMemberReadModel(unit.Entity, ControllableEntityCategory.Unit, true,
            unit.Entity.Index == 6 ? .4 : 1, true, BattlefieldSupplyStatus.Supplied, 1, unit.Entity.Index == 3 ? .2 : 1, true, 1, .7, false, default,
            true, CombatOrderKind.HoldPosition, true, CombatOrderStatus.Holding)).ToArray();
        var markers = new InfantryMarkers();
        markers.Update(Snapshot(units, members: members), Camera(420), Local, [], UnitHighlightMode.All, new(0, 60, Width, Height - 60), 1, Width, Height, military: true);
        InfantryMarker marker = Assert.Single(markers.Markers.ToArray());
        Assert.Equal((RtsUiIcon.SymbolArmor, 7, .4f), (marker.Icon, marker.Count, marker.Health));

        var overview = new OverviewSymbols();
        overview.Update(Snapshot(units, members: members), Camera(2000), Local, Width, Height, 1);
        OverviewSymbol symbol = Assert.Single(overview.Symbols.ToArray());
        Assert.Equal((RtsUiIcon.CommandHold, .7f, .2f), (symbol.Order, symbol.Readiness, symbol.Ammunition));
        members[0] = members[0] with { Order = CombatOrderKind.Attack };
        overview.Update(Snapshot(units, members: members), Camera(2000), Local, Width, Height, 1);
        Assert.Equal(RtsUiIcon.None, Assert.Single(overview.Symbols.ToArray()).Order);

        Assert.Equal([(0, false), (2, false), (3, false), (3, false), (1, true), (2, true), (3, true)],
            GroupCounts.Select(MapSymbolCatalog.GroupSize));
    }

    [Fact]
    public void TwoHundredUnitsStaySeparateGroupsAndUpdatingThemAllocatesNothing()
    {
        var random = new Random(3);
        var snapshots = Enumerable.Range(0, 2).Select(_ => Snapshot([.. Enumerable.Range(1, 200).Select(i =>
            Unit((uint)i, new(1850 + random.NextSingle() * 400, 0, 1900 + random.NextSingle() * 300), i % 2 == 0 ? Foreign : Local))])).ToArray();
        var markers = new InfantryMarkers();
        var clip = new HudRect(0, 60, Width, Height - 60);
        void Update(int i) => markers.Update(snapshots[i % 2], Camera420, Local, NoSelection, UnitHighlightMode.All, clip, 1, Width, Height, military: true);
        for (int i = 0; i < 4; i++) Update(i);
        var large = markers.Markers.ToArray().Where(marker => !marker.Small).ToArray();
        foreach (var a in large)
            foreach (var b in large.Where(b => b.Enemy == a.Enemy && b != a))
            {
                Vector2 gap = Vector2.Abs(a.Screen - b.Screen);
                Assert.True(MathF.Max(gap.X, gap.Y) >= InfantryMarkers.MilitarySizePixels * .7f - .01f);
            }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 40; i++) Update(i);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static readonly int[] GroupCounts = [1, 2, 4, 9, 10, 30, 90];
    private static readonly RtsCamera Camera420 = Camera(420);
    private static readonly HashSet<EntityId> NoSelection = [];
}
