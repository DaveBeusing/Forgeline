using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class CrewDisplayTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryUnitHasACompleteDisplay(string language) => In(language, () =>
    {
        using var scene = new FireStatusTests.Scene();
        int place = 0;
        foreach (UnitPresentationDefinition type in UnitPresentationCatalog.All)
        {
            EntityId unit = scene.Unit(type.Unit, Blue, new(-60 + place % 8 * 7, 0, 25 + place++ / 8 * 9));
            CrewDisplay display = Select(scene, unit);
            Complete(display, type.Unit.ToString());
            Assert.Equal(type.Unit, display.Unit);
            Assert.True(MapSymbolCatalog.IsSymbol(display.Symbol), display.Title);
            Assert.NotNull(display.Detail);
            Assert.InRange(display.Fields.Count, 4, CrewDisplay.MaximumFields);
            bool foot = UnitRoles.IsInfantry(type.Unit);
            Assert.Equal(!foot, UnitPlans.TryGet(type.Unit, out UnitPlans.Plan plan));
            Assert.Equal(foot, display.Detail.Soldiers is not null);
            if (!foot) Assert.Equal(type.TurretMeshAssetId is not null, plan.Turret is not null);
            if (!foot) Assert.NotNull(display.Detail.Armor);
            EntityRegistry entities = scene.Match.Simulation.Entities;
            Assert.Equal(entities.HasComponent<WeaponState>(unit) || entities.HasComponent<ArtilleryCapability>(unit), display.Detail.Weapon is not null);
        }
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryBuildingHasACompleteDisplayAlsoWhileItIsBuilt(string language) => In(language, () =>
    {
        using var scene = new FireStatusTests.Scene();
        int place = 0;
        foreach (BuildingPresentationDefinition type in BuildingPresentationCatalog.All)
        {
            Vector3 at = new(-60 + place % 5 * 30, 0, 30 + place++ / 5 * 30);
            EntityId building = scene.Building(type.Building, at);
            CrewDisplay display = Select(scene, building);
            Complete(display, type.Building.ToString());
            Assert.Equal(type.Building, display.Building);
            Assert.True(UnitPlans.TryGet(type.Building, out _), display.Title);
            Assert.NotEmpty(display.Fields);
            BuildingDefinition definition = scene.Match.Services.BuildingDefinitions[type.Building];
            if (definition.PowerDemand > 0) Assert.Contains(display.Fields, static field => field.Caption == HudText.Get("Crew.Energy"));
            if (definition.PowerGeneration > 0) Assert.Contains(display.Fields, static field => field.Caption == HudText.Get("Crew.Generates"));
            if (definition.Capabilities.HasFlag(BuildingCapability.UnitProduction)) Assert.Contains(display.Fields, static field => field.Caption == HudText.Get("Crew.Orders"));

            CrewDisplay site = Select(scene, scene.Building(type.Building, at + new Vector3(0, 0, 200), progress: 40));
            Complete(site, type.Building + " site");
            Assert.StartsWith(HudText.Get("Crew.UnderConstruction"), site.Status, StringComparison.Ordinal);
        }
    });

    private static void Complete(CrewDisplay display, string type)
    {
        Assert.True(display.Title.Length > 0 && display.Status.Length > 0, type);
        string[] words = [display.Title, display.Subtitle, display.Status, .. display.Fields.SelectMany(static field => new[] { field.Caption, field.Value })];
        Assert.All(words, word => Assert.DoesNotContain("Crew.", word, StringComparison.Ordinal));
        // A line may lose a quarter of its size before it loses letters. The narrowest cells are four fifths as wide.
        const float cell = CrewDisplayLayout.FieldWidth * .8f - 12;
        foreach (CrewField field in display.Fields)
        {
            Assert.True(field.Caption.Length > 0 && field.Value.Length > 0, type);
            Assert.True(UiFontMetrics.Default.Measure(field.Caption, 14 * .75f) <= cell, field.Caption);
            Assert.True(UiFontMetrics.Default.Measure(field.Value, 17 * .75f, true) <= cell, field.Value);
            Assert.InRange(field.Share ?? 0, 0, 1);
        }
    }

    [Fact]
    public void TheStatusNamesWhyAWeaponDoesNotFire() => In("en", () =>
    {
        using var scene = new FireStatusTests.Scene();
        EntityRegistry entities = scene.Match.Simulation.Entities;
        EntityId tank = scene.Unit(UnitIds.MainBattleTank, Blue, new(-45, 0, 0)), enemy = scene.Unit(UnitIds.MainBattleTank, Red, new(45, 0, 0));
        entities.SetComponent(scene.Unit(UnitIds.ScoutVehicle, Blue, new(45, 0, -40)), new FirePolicyState(FirePolicy.HoldFire));
        CrewDisplay ready = Select(scene, tank);
        Assert.Equal((HudText.Get("Crew.ReadyToFire"), CrewLevel.Ready), (ready.Status, ready.StatusLevel));

        scene.Attack(tank, enemy);
        CrewDisplay blocked = ready;
        for (int tick = 0; tick < 12; tick++) blocked = Create(scene.Next(), tank);
        Assert.StartsWith("NO LINE OF FIRE", blocked.Status, StringComparison.Ordinal);
        Assert.Equal(CrewLevel.Caution, blocked.StatusLevel);

        InventoryId stock = entities.GetComponent<AmmunitionState>(tank).InventoryId;
        Assert.True(scene.Match.Inventories.Remove(stock, ResourceIds.Ammunition, scene.Match.Inventories.GetAvailableQuantity(stock, ResourceIds.Ammunition)).Succeeded);
        CrewDisplay empty = Create(scene.Next(), tank);
        Assert.Equal(("NO AMMUNITION / RESUPPLY", CrewLevel.Warning), (empty.Status, empty.StatusLevel));
        Assert.Contains(empty.Fields, static field => field.Caption == "Shots" && field.Value.StartsWith("0 / ", StringComparison.Ordinal) && field.Level == CrewLevel.Warning);
    });

    [Fact]
    public void AFiringTankShowsItsReloadAndTurnsItsTurret() => In("en", () =>
    {
        using var scene = new FireStatusTests.Scene();
        EntityId tank = scene.Unit(UnitIds.MainBattleTank, Blue, new(-45, 0, 30)), enemy = scene.Unit(UnitIds.MainBattleTank, Red, new(45, 0, 30));
        int shots = Select(scene, tank).Detail!.Weapon!.Value.Shots;
        scene.Attack(tank, enemy);
        CrewDetail detail = null!;
        for (int tick = 0; tick < 200 && (detail is null || detail.Weapon!.Value.Shots == shots); tick++) detail = Create(scene.Next(), tank).Detail!;
        Assert.Equal(shots - 1, detail.Weapon!.Value.Shots);
        Assert.True(detail.Weapon.Value is { HasTarget: true, ReloadSeconds: > 0, ReloadShare: < 1 });
        // The enemy stands in the direction of +X, which is on the left of a vehicle that looks to +Z.
        float direction = detail.TurretYaw * 180 / MathF.PI;
        Assert.InRange(Math.Abs(((180 - detail.Heading) + direction - 90 + 540) % 360 - 180), 0, 8);
    });

    [Fact]
    public void DronesTheirTeamsAndJammersShowWhatTheyDo() => In("en", () =>
    {
        using var scene = new FireStatusTests.Scene();
        EntityRegistry entities = scene.Match.Simulation.Entities;
        CrewDisplay team = Select(scene, scene.Unit(UnitIds.ReconTeam, Blue, new(-45, 0, 0)));
        Assert.Contains(team.Fields, static field => field is { Caption: "Drones", Value: "1 / 1" });
        CrewDisplay strikes = Select(scene, scene.Unit(UnitIds.DroneTeam, Blue, new(-45, 0, 10)));
        Assert.Contains(strikes.Fields, static field => field.Caption == "Drones");

        EntityId vehicle = scene.Unit(UnitIds.JammingVehicle, Blue, new(-45, 0, 20));
        CrewDisplay off = Select(scene, vehicle);
        Assert.Equal("Jammer off", off.Status);
        Assert.Contains(off.Fields, static field => field.Caption == "Jamming range");
        entities.SetComponent(vehicle, entities.GetComponent<Jammer>(vehicle) with { Wanted = true, Status = JammerStatus.Active });
        Assert.Matches("^Jammer (on|starts)", Select(scene, vehicle).Status);

        EntityId drone = scene.Unit(UnitIds.AttackDrone, Blue, new(-45, 0, 30));
        Assert.Contains(Select(scene, drone).Fields, static field => field is { Caption: "Speed", Value: "94 km/h" });
    });

    [Fact]
    public void ACarrierShowsWhoRidesInItAndASquadHowManyStillStand() => In("en", () =>
    {
        using var scene = new FireStatusTests.Scene();
        EntityRegistry entities = scene.Match.Simulation.Entities;
        EntityId carrier = scene.Unit(UnitIds.InfantryFightingVehicle, Blue, new(-45, 0, 30));
        EntityId rifles = scene.Unit(UnitIds.RifleSquad, Blue, new(-45, 0, 40)), missiles = scene.Unit(UnitIds.AntiTankTeam, Blue, new(-45, 0, 45));
        double full = entities.GetComponent<HealthState>(rifles).Maximum;
        entities.SetComponent(rifles, new HealthState(full * .5, full));
        CrewDisplay squad = Select(scene, rifles);
        Assert.Equal((2, 4), squad.Detail!.Soldiers);
        Assert.Contains(squad.Fields, static field => field is { Caption: "Soldiers", Value: "2 / 4" });

        entities.AddComponent(rifles, new Passenger(carrier, 1, default));
        entities.AddComponent(missiles, new Passenger(carrier, 0, default));
        CrewDetail detail = Select(scene, carrier).Detail!;
        Assert.Equal([missiles, rifles], detail.Passengers.Select(static squad => squad.Entity));
        Assert.Equal([(2, 2), (2, 4)], detail.Passengers.Select(static squad => (squad.Standing, squad.Soldiers)));
        Assert.True(detail.PassengerPlaces >= 2);
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void AnySelectionUpTo200UnitsFitsTheTable(string language) => In(language, () =>
    {
        UnitId[] kinds = [.. UnitPresentationCatalog.All.Select(static type => type.Unit)];
        var all = Enumerable.Range(1, 200).Select(static index => new EntityId((uint)index, 1)).ToArray();
        // One unit is almost destroyed, and only two of its type are there.
        var members = all.Select((entity, index) => default(CombatGroupMemberReadModel) with
        {
            Entity = entity, HasHealth = true, HealthFraction = index == 150 ? .1 : .9, HasSupply = true, FuelFraction = .5, HasFirePolicy = true, AmmunitionFraction = .8,
            Unit = index is 150 or 151 ? kinds[^1] : kinds[index % (kinds.Length - 1)]
        }).ToArray();
        PresentationSnapshot snapshot = Snapshot(members);
        for (int count = 2; count <= 200; count++)
        {
            EntityId[] selected = all[..count];
            CrewDisplay display = CrewDisplay.Create(snapshot, selected)!;
            Assert.InRange(display.Rows.Count + (display.Others > 0 ? 1 : 0), 1, CrewDisplay.MaximumRows);
            Assert.Equal(count, display.Rows.Sum(static row => row.Count) + display.Others);
            Assert.StartsWith(count.ToString(CultureInfo.InvariantCulture), display.Title, StringComparison.Ordinal);
            if (count > 151) Assert.Equal(.1, Assert.Single(display.Rows, static row => row.HasWeakest).Weakest);
        }
        var layout = CrewDisplayLayout.Create(GameplayHudLayout.Create(1920, 1080, 96) with { ShowsCrew = true });
        Assert.True(layout.Row(0).Y >= layout.Bounds.Y + 26 && layout.Row(CrewDisplay.MaximumRows).Bottom <= layout.Bounds.Bottom);
        Assert.True(layout.Row(1).Height * .8f >= 13.5f);
        foreach (UnitId kind in kinds) Assert.True(UiFontMetrics.Default.Measure(HudText.Get(CrewDisplay.NameOf(kind)), 16 * .75f) <= layout.Row(1).Width * .34f - 32);
    });

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1600, 900)]
    [InlineData(1920, 1080)]
    [InlineData(3440, 1440)]
    [InlineData(3840, 2160)]
    public void TheDisplayHasItsOwnPlaceOnEveryScreen(int width, int height)
    {
        Span<HudRect> occupied = stackalloc HudRect[9];
        foreach (float scale in (float[])[.75f, 1, 1.5f, 2])
        {
            GameplayHudLayout empty = GameplayHudLayout.Create(width, height, 96, scale), layout = empty with { ShowsCrew = true };
            Assert.True(empty.CrewBounds.IsEmpty);
            HudRect bounds = layout.CrewBounds;
            Assert.False(bounds.IsEmpty, $"{width}x{height} {scale}");
            Assert.True(bounds.X >= layout.SafeArea.X && bounds.Right <= layout.SafeArea.Right && bounds.Bottom <= layout.SafeArea.Bottom + .01f);
            Assert.True(bounds.Y >= height * .72f, $"{width}x{height} {scale}: {bounds}");
            HudRect groups = layout.SecondaryView with { Width = MathF.Min(layout.SecondaryView.Width, 440 * layout.GroupOverviewScale) };
            foreach (HudRect other in (HudRect[])[layout.TopStatusBar, layout.PageKeyColumn, layout.AlertStack, layout.Minimap, layout.GameSpeedBounds, layout.OnboardingBounds, groups])
                Assert.False(bounds.Intersects(other), $"{width}x{height} {scale}: {bounds} and {other}");
            var parts = CrewDisplayLayout.Create(layout);
            for (int i = 0; i < CrewDisplay.MaximumFields; i++)
            {
                HudRect field = parts.Field(i);
                Assert.True(field.X > parts.Drawing.Right && field.Right <= bounds.Right && field.Bottom <= bounds.Bottom + .01f);
                for (int j = 0; j < i; j++) Assert.False(field.Intersects(parts.Field(j)));
            }

            Assert.False((layout with { PageOpen = true }).CrewBounds.Intersects(layout.PageArea), $"{width}x{height} {scale}: page");
            Assert.True(layout.For(HudViewMode.Reduced).CrewBounds.IsEmpty);
            Assert.True(layout.For(HudViewMode.Hidden).CrewBounds.IsEmpty);

            // Clicks there do not reach the world, and the action ring keeps away.
            var middle = new Vector2(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            Assert.True(HudInteractionContext.BlocksWorldPointer(middle, layout, true));
            Assert.False(HudInteractionContext.BlocksWorldPointer(middle, empty, true));
            RadialActionLayout.ResolveObstacles(occupied, layout);
            Assert.True(occupied.Contains(bounds));
        }
        Assert.False((GameplayHudLayout.Create(1920, 1080, 96) with { ShowsCrew = true, PageOpen = true }).CrewBounds.IsEmpty);
    }

    [Fact]
    public void ItIsMadeOncePerTickAndDrawsWithoutAllocations() => In("en", () =>
    {
        using var scene = new FireStatusTests.Scene();
        EntityId tank = scene.Unit(UnitIds.MainBattleTank, Blue, new(-45, 0, 0));
        scene.Interaction.SetSelection([tank]);
        PresentationSnapshot snapshot = scene.Next();
        using var device = new UiTextBatchTests.Device { KeepsBytes = false };
        using var surface = new CrewDisplaySurface(device, null);
        var graphics = new SelectionOverlayRenderingTests.RecordingContext();
        GameplayHudRenderContext Context(EntityId[] selected) => new(graphics, new RtsCamera(), snapshot, default, RtsInformationLayerView.Empty with { SelectedEntities = selected }, default, default,
            FormationTemplate.Compact, CombatGroupOverviewView.Empty, default, GameplayHudLayout.Create(graphics.Width, graphics.Height, 96) with { ShowsCrew = selected.Length > 0 }, 96, 1, null);
        surface.Render(Context([]));
        Assert.Equal(0, surface.LastRenderedVertexCount);
        GameplayHudRenderContext shown = Context([tank]);
        for (int i = 0; i < 3; i++) surface.Render(shown);
        Assert.Equal(0, OperationsTests.LowestAllocation(() => { for (int i = 0; i < 20; i++) surface.Render(shown); }));
        surface.Render(shown);
        Assert.True(surface.LastRenderedVertexCount > 0);
    });

    [Fact]
    public void NothingIsShownWithoutAnOwnSelection()
    {
        using var scene = new FireStatusTests.Scene();
        EntityId enemy = scene.Unit(UnitIds.MainBattleTank, Red, new(45, 0, 0));
        PresentationSnapshot snapshot = scene.Next();
        Assert.False(CrewDisplay.IsShown(snapshot, []));
        Assert.Null(CrewDisplay.Create(null, [enemy]));
        scene.Interaction.SetSelection([enemy]);
        Assert.Null(scene.Next().Crew);
    }

    private static CrewDisplay Select(FireStatusTests.Scene scene, EntityId entity)
    {
        scene.Interaction.SetSelection([entity]);
        scene.Next();
        return Create(scene.Next(), entity);
    }

    private static CrewDisplay Create(PresentationSnapshot snapshot, EntityId entity) => CrewDisplay.Create(snapshot, [entity]) ?? throw new InvalidOperationException("There is no display.");

    private static PresentationSnapshot Snapshot(CombatGroupMemberReadModel[] members) => new(new(1), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(1),
        playerExperience: default(PlayerExperienceSnapshot) with { Player = Blue, Tick = new(1), MatchStatus = PlayerMatchStatus.Active,
            Selection = default(PlayerSelectionSummary) with { Kind = PlayerSelectionKind.Unit, Count = members.Length } }, combatGroups: new(new(1), members, new(1)));

    private static void In(string language, Action test)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        try { test(); }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
