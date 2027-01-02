using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SituationMapTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    /// <summary>The match, 160 ticks old. The riflemen of the enemy are out of sight since tick 60.</summary>
    private static PresentationSnapshot Late(Scene scene)
    {
        scene.After(60);
        EntityRegistry entities = scene.Match.Simulation.Entities;
        foreach (EntityId unit in scene.Hidden)
            if (entities.IsAlive(unit))
                entities.SetComponent(unit, entities.GetComponent<WorldTransform>(unit) with { Position = scene.Match.Battlefield.Starts.Single(start => start.Player == Red).CommandCorePosition + new Vector3(0, 0, 60) });
        return scene.After(100);
    }

    [Fact]
    public void ADepositOutOfSightKeepsItsLastKnownAmount()
    {
        using var scene = new Scene(CentralDivideScenario.CompositionKey);
        PresentationSnapshot before = scene.After(1);
        DepositView hidden = before.Deposits.First(static item => !item.IsCurrent);
        EntityRegistry entities = scene.Match.Simulation.Entities;
        ResourceDeposit deposit = entities.GetComponent<ResourceDeposit>(hidden.Deposit);
        entities.SetComponent(hidden.Deposit, ResourceDeposit.Restore(deposit.ResourceId, deposit.Bounds, deposit.TotalQuantity, 0, deposit.BaseExtractionRatePerSecond));
        scene.Interaction.SetHover(hidden.Deposit, scene.Match.Simulation.SessionId);
        PresentationSnapshot after = scene.After(20);

        Assert.Equal(hidden, after.Deposits.Single(item => item.Deposit == hidden.Deposit));
        Assert.Equal(Look(before), Look(after));
        Assert.Equal((hidden.Total, hidden), (after.Hover!.Value.RemainingQuantity, after.Hover.Value.Deposit));

        object? Look(PresentationSnapshot snapshot)
        {
            foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
                if (instance.Entity == hidden.Deposit) return instance.WorldFeature;
            return null;
        }
    }

    [Fact]
    public void WarningsReportsAndTheDrawnGridUseTheSameSquares()
    {
        using var scene = new Scene(CentralDivideScenario.CompositionKey);
        PresentationSnapshot snapshot = Late(scene);
        AxisAlignedBounds world = scene.Match.Terrain.WorldBounds;
        IReadOnlyList<SituationReport> reports = SituationReport.List(snapshot, world);
        var (columns, rows) = MapGrid.Count(world);
        var map = new HudRect(100, 50, 900, 900);
        foreach (SituationReport report in reports)
        {
            // The square that is drawn around the mark on the map, counted from the upper left corner.
            Vector2 at = MapGrid.OnMap(report.Place, map, world);
            float size = MapGrid.SquareMeters(world) / (world.Maximum.X - world.Minimum.X) * map.Width;
            Assert.Equal($"{(char)('A' + Math.Min((int)((at.X - map.X) / size), columns - 1))}{Math.Min((int)((at.Y - map.Y) / size), rows - 1) + 1}", report.Square);
            Vector3 back = MapGrid.Place(at, map, world);
            Assert.True(Vector2.Distance(new(back.X, back.Z), new(report.Place.X, report.Place.Z)) < .1f);
        }

        ActionableAlertSnapshot alerts = ActionableAlertSnapshot.Resolve(snapshot)!;
        ActionableAlert alert = alerts.Alerts.First(static a => a.Place.HasValue);
        Assert.Equal(MapGrid.Name(world, alert.Place!.Value), alert.Square);
        Assert.Contains(reports, r => r.Kind == SituationReportKind.Warning && r.Label == alert.Label && r.Square == alert.Square);
        Span<char> text = stackalloc char[NotificationText.Capacity], age = stackalloc char[32];
        var item = new AlertNotification(alert.Identity.Kind);
        Assert.Contains($", {alert.Square}", NotificationText.Detail(snapshot.PlayerExperience!.Value, alerts, item, text).ToString(), StringComparison.Ordinal);
        Assert.StartsWith(", 00:0", age[..NotificationText.Age(age, snapshot, item)].ToString(), StringComparison.Ordinal);
        Assert.Equal(0, NotificationText.Age(age, snapshot, item with { Hidden = 2 }));
    }

    [Fact]
    public void ReportsPutWarningsFirstAndKeepOldOnesApart()
    {
        using var scene = new Scene(CentralDivideScenario.CompositionKey);
        PresentationSnapshot snapshot = Late(scene);
        IReadOnlyList<SituationReport> reports = SituationReport.List(snapshot, scene.Match.Terrain.WorldBounds);
        Assert.Contains(reports, static r => r.Kind == SituationReportKind.Warning);
        Assert.Contains(reports, static r => r.IsOld);
        int Order(SituationReport r) => r.Kind == SituationReportKind.Warning ? 0 : r.IsOld ? 2 : 1;
        for (int i = 1; i < reports.Count; i++)
        {
            Assert.True(Order(reports[i - 1]) <= Order(reports[i]));
            if (Order(reports[i]) > 0 && Order(reports[i - 1]) == Order(reports[i])) Assert.True(reports[i - 1].Age <= reports[i].Age);
        }

        SituationReport[] seen = [.. reports.Where(static r => r.Kind != SituationReportKind.Warning)];
        Assert.Equal(snapshot.Intelligence!.Contacts.Count, seen.Sum(static r => r.Count));
        // One line for each kind in a square, now and before.
        Assert.Equal(seen.Length, seen.Select(static r => (r.Square, r.Type, r.IsOld)).Distinct().Count());
        // An old report shows how long nobody has seen the place.
        Assert.All(seen, r => Assert.True(!r.IsOld || r.Age > TimeSpan.Zero));

        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            SituationReport tanks = seen[0] with { Kind = SituationReportKind.LastSeen, Type = RtsUiIcon.SymbolArmor, Square = "F4", Count = 4 };
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("Last seen in F4: 4 × Tank", tanks.Title());
            Assert.Equal("Contact in F4: Tank", (tanks with { Kind = SituationReportKind.Contact, Count = 1 }).Title());
            Assert.Equal("Movement in F4", (tanks with { Kind = SituationReportKind.Movement }).Title());
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("Zuletzt in F4: 4 × Panzer", tanks.Title());
        }
        finally { CultureInfo.CurrentUICulture = before; }

        SituationBalance[] balance = SituationBalance.Create(snapshot);
        Assert.Equal(["Balance.Vehicles", "Balance.Infantry", "Balance.Artillery"], balance.Select(static row => row.Label));
        Assert.True(balance[0].Own >= 6 && balance[1].Own >= 3 && balance[2].Own == 3);
        // The enemy has more than that. Only what was seen counts.
        Assert.True(balance.Sum(static row => row.Enemy) <= snapshot.Intelligence.Contacts.Count);
    }

    [Fact]
    public void EveryFightingUnitTypeIsCountedInItsBranch()
    {
        string[] Names(int row) => [.. DirectorateContent.CreateUnitCatalog().Definitions.Where(d => SituationBalance.Row(d.Id) == row).Select(d => d.Key.Split('.')[^1])];
        Assert.Superset(new HashSet<string> { "patrol_vehicle", "troop_truck", "armoured_carrier", "missile_carrier", "jamming_vehicle", "light_tank" }, Names(0).ToHashSet());
        Assert.Superset(new HashSet<string> { "assault_squad", "recon_team", "drone_team", "field_medic" }, Names(1).ToHashSet());
        Assert.Superset(new HashSet<string> { "mobile_artillery", "mortar_team", "flak_tank" }, Names(2).ToHashSet());
        // Only supply, cargo and aircraft stay out of the comparison.
        Assert.All(DirectorateContent.CreateUnitCatalog().Definitions.Where(static d => SituationBalance.Row(d.Id) < 0),
            static d => Assert.True(d.IsSupplyTruck || d.CargoCapacity > 0 || d.Flight is not null, d.Key));
    }

    [Fact]
    public void OrdersAndFireAreCollectedOnlyWhileTheMapIsOpen()
    {
        using var scene = new Scene(CentralDivideScenario.CompositionKey);
        SituationSnapshot situation = scene.After(5).Situation!;
        Assert.Contains(situation.Orders, static o => o.Kind == SelectedUnitOrderKind.AttackMove && o.Seconds > 0);
        Assert.Contains(situation.Orders, static o => o.Kind == SelectedUnitOrderKind.Hold);
        // Three guns fire at one place.
        SituationFireArea fire = Assert.Single(situation.FireAreas);
        Assert.True(fire.RadiusMeters > 0 && !fire.Smoke);
        PresentationSnapshot open = scene.After(1);
        Assert.Equal((6, 6), (open.Obstacles.Obstacles.Count(static o => o.IsMinefield), open.Obstacles.Obstacles.Count(static o => !o.IsMinefield)));
        scene.Interaction.SetMapOpen(false);
        Assert.Null(scene.After(2).Situation);
    }

    [Fact]
    public void UnitsWithTheSameOrderShareOneArrow()
    {
        SituationOrder Order(uint id, SelectedUnitOrderKind kind, Vector3 from, Vector3 to, float seconds) => new(new(id, 1), kind, from, to, seconds);
        IReadOnlyList<SituationArrow> arrows = SituationArrow.Group([
            Order(1, SelectedUnitOrderKind.AttackMove, new(10, 0, 10), new(610, 0, 10), 30),
            Order(2, SelectedUnitOrderKind.Attack, new(30, 0, 10), new(630, 0, 10), 50),
            Order(3, SelectedUnitOrderKind.Move, new(20, 0, 10), new(620, 0, 10), 20),
            Order(4, SelectedUnitOrderKind.AttackMove, new(10, 0, 2000), new(610, 0, 10), 90)]);
        Assert.Equal(3, arrows.Count);
        SituationArrow attack = arrows[0];
        // The arrival of a group is the arrival of its last unit.
        Assert.Equal((SituationArrowKind.Attack, 2, 50f, new Vector3(20, 0, 10), new Vector3(620, 0, 10)), (attack.Kind, attack.Count, attack.Seconds, attack.From, attack.To));
    }

    [Theory]
    [InlineData(SituationLayers.None, StrategicOverlayMode.None)]
    [InlineData(SituationLayers.Units | SituationLayers.Movement | SituationLayers.Mines, StrategicOverlayMode.None)]
    [InlineData(SituationLayers.Front | SituationLayers.Units, StrategicOverlayMode.Front)]
    [InlineData(SituationLayers.Sight, StrategicOverlayMode.Sensors)]
    [InlineData(SituationLayers.Energy, StrategicOverlayMode.Power)]
    [InlineData(SituationLayers.Supply, StrategicOverlayMode.All)]
    [InlineData(SituationLayers.Front | SituationLayers.Sight, StrategicOverlayMode.All)]
    public void OnlyTheDataOfTheShownLayersIsRequested(SituationLayers layers, StrategicOverlayMode mode) =>
        Assert.Equal(mode, new SituationMapView(true, layers, 0).Mode);

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(135)]
    [InlineData(-100)]
    public void NothingIsMirroredBetweenTheMapsAndTheView(float yawDegrees)
    {
        var world = new AxisAlignedBounds(new(-400, 0, -300), new(400, 0, 300));
        var camera = new RtsCamera(new RtsCameraSettings { InitialYawRadians = yawDegrees * MathF.PI / 180 });
        var layout = GameplayHudLayout.Create(1920, 1080, 96);
        var map = new HudRect(100, 100, 800, 600);
        foreach (Func<Vector3, Vector2> draw in (Func<Vector3, Vector2>[])[place => MapGrid.OnMap(place, map, world), place => RtsMinimapInteractionLayout.MapWorldToPointer(place, layout, world)])
        {
            Vector2 here = draw(camera.Target), ahead = draw(camera.Target + camera.GroundForward * 50) - here, right = draw(camera.Target + camera.GroundRight * 50) - here;
            // With Y downwards, right lies clockwise of ahead, as it does on the screen.
            Assert.True(ahead.X * right.Y - ahead.Y * right.X > 0);
            Assert.True(draw(new(0, 0, -200)).Y < draw(new(0, 0, 200)).Y);
        }
        Vector2 point = RtsMinimapInteractionLayout.MapWorldToPointer(new(120, 0, -90), layout, world);
        Assert.True(RtsMinimapInteractionLayout.TryMapPointerToWorld(point, layout, world, out Vector3 back));
        Assert.True(Vector3.Distance(new(120, 0, -90), back) < .1f);
        Assert.True(Vector3.Distance(new(120, 0, -90), MapGrid.Place(MapGrid.OnMap(new(120, 0, -90), map, world), map, world)) < .1f);
        Assert.Equal("A1", MapGrid.Name(world, new(-399, 0, -299)));
    }

    [Fact]
    public void KeysSwitchLayersAndAReportLeadsToItsPlace()
    {
        using var scene = new Scene(CentralDivideScenario.CompositionKey);
        PresentationSnapshot snapshot = Late(scene);
        TerrainWorld terrain = scene.Match.Terrain;
        IReadOnlyList<SituationReport> reports = SituationReport.List(snapshot, terrain.WorldBounds);
        var layout = GameplayHudLayout.Create(1920, 1080, 96);
        var places = SituationMapLayout.Create(layout, terrain.WorldBounds);
        var controller = new SituationMapController();
        var input = new InputState();

        Assert.Null(Press(PlatformKey.D1));
        Assert.False(controller.View.Open);
        Press(PlatformKey.F10);
        Assert.True(controller.View.Open);
        SituationLayers first = controller.View.Layers;
        for (int i = 0; i < SituationMapLayout.Layers; i++)
        {
            Press(PlatformKey.D1 + i);
            Assert.Equal(first ^ (SituationLayers)(1 << i), controller.View.Layers);
            Click(Middle(places.LayerKey(i)));
            Assert.Equal(first, controller.View.Layers);
        }

        Press(PlatformKey.D2);
        Press(PlatformKey.Escape);
        Assert.False(controller.View.Open);
        // The choice of layers stays for the match.
        Press(PlatformKey.F10);
        Assert.Equal(first | SituationLayers.Supply, controller.View.Layers);
        Press(PlatformKey.Up);
        Assert.Equal(0, controller.View.Selected);
        Press(PlatformKey.Down);
        Assert.Equal(1, controller.View.Selected);
        Assert.Equal(reports[1].Place, Press(PlatformKey.Enter));
        Assert.False(controller.View.Open);

        Press(PlatformKey.F10);
        Assert.Equal(reports[2].Place, Click(Middle(places.Row(2))));
        Press(PlatformKey.F10);
        Vector2 point = new(places.Map.X + places.Map.Width * .25f, places.Map.Y + places.Map.Height * .25f);
        Vector3 place = Click(point)!.Value;
        // The upper left quarter of the map is the north-west, and north lies towards smaller Z.
        Vector3 center = (terrain.WorldBounds.Minimum + terrain.WorldBounds.Maximum) * .5f;
        Assert.True(place.X < center.X && place.Z < center.Z);
        Assert.False(controller.View.Open);
        Press(PlatformKey.F10);
        Assert.Null(Click(Middle(places.CloseKey)));
        Assert.False(controller.View.Open);
        Press(PlatformKey.F10);
        controller.Update(input, GameplayBindingRegistry.Default, snapshot, layout, terrain, available: false);
        Assert.False(controller.View.Open);

        static Vector2 Middle(HudRect area) => new(area.X + area.Width * .5f, area.Y + area.Height * .5f);
        Vector3? Press(PlatformKey key)
        {
            input.BeginFrame();
            input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, key));
            return Step(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyUp, key));
        }
        Vector3? Click(Vector2 at)
        {
            input.BeginFrame();
            input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)at.X, (int)at.Y));
            return Step(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Left, (int)at.X, (int)at.Y));
        }
        Vector3? Step(PlatformInputEvent release)
        {
            Vector3? jump = controller.Update(input, GameplayBindingRegistry.Default, snapshot, layout, terrain, available: true);
            input.Apply(release);
            return jump;
        }
    }

    [Theory]
    [InlineData(1280, 720, 1, 1)]
    [InlineData(1920, 1080, 1, 1)]
    [InlineData(1920, 1080, 1.5, 1)]
    [InlineData(3440, 1440, 1, 1)]
    [InlineData(3840, 2160, 2, 1)]
    [InlineData(1920, 1080, 1, 2)]
    public void PartsStayApartAndInsideTheScreen(int width, int height, float scale, float aspect)
    {
        var world = new AxisAlignedBounds(new(-1000 * aspect, 0, -1000), new(1000 * aspect, 50, 1000));
        var layout = GameplayHudLayout.Create(width, height, 96, scale);
        var places = SituationMapLayout.Create(layout, world);
        HudRect[] panels = [places.LayerPanel, places.MapPanel, places.ReportPanel];
        for (int i = 0; i < 3; i++)
        {
            Assert.True(Inside(panels[i], layout.SafeArea));
            for (int j = 0; j < i; j++) Assert.False(panels[i].Intersects(panels[j]));
        }
        Assert.True(Inside(places.Map, places.MapPanel));
        Assert.Equal(aspect, places.Map.Width / places.Map.Height, .01f);
        for (int i = 0; i < SituationMapLayout.Layers; i++) Assert.True(Inside(places.LayerKey(i), places.LayerPanel));
        Assert.True(places.Rows >= 3);
        HudRect last = places.Row(places.Rows - 1);
        Assert.True(Inside(last, places.ReportPanel));
        Assert.False(last.Intersects(places.JumpKey));
        Assert.True(places.Balance.IsEmpty || !last.Intersects(places.Balance));
        Assert.False(places.JumpKey.Intersects(places.CloseKey));

        static bool Inside(HudRect part, HudRect whole) =>
            part.X >= whole.X - .5f && part.Y >= whole.Y - .5f && part.Right <= whole.Right + .5f && part.Bottom <= whole.Bottom + .5f;
    }

    [Fact]
    public void TheChartShowsWaterRoadsAndTownsWithNorthAtTheTop()
    {
        using var scene = new Scene(SettledBattlefields.CentralDivideKey);
        BattlefieldDefinition map = scene.Match.Battlefield;
        TerrainWorld terrain = scene.Match.Terrain;
        AxisAlignedBounds world = terrain.WorldBounds;
        TerrainPresentationProfile profile = AuthoredGroundDetail.CreateTerrainProfile(map, terrain);
        MapChart chart = MapChart.Create(map, terrain, profile, null);
        Assert.Equal(MapChart.DetailPixels, chart.Detail.Width);
        Assert.Equal(MapChart.SmallPixels, chart.Small.Width);
        Assert.True(chart.ContourMeters >= 1);
        foreach (MapChartSheet sheet in (MapChartSheet[])[chart.Detail, chart.Small])
        {
            Assert.Equal(sheet.Width * sheet.Height * 4, sheet.Pixels.Length);
            WaterPoint inside = profile.Water!.Reaches[0].First(p => MathF.Abs(p.Position.Y) < world.Maximum.Z * .9f);
            var (red, _, blue) = Color(sheet, inside.Position);
            Assert.True(blue > red + 40);
            SettlementObject house = map.Settlement.Objects.Where(o => SettlementCatalog.Models[o.Model].Role == SettlementRole.Building)
                .MaxBy(o => SettlementCatalog.Models[o.Model].Width * SettlementCatalog.Models[o.Model].Depth);
            Vector2 at = new(house.X / 1000f, house.Z / 1000f);
            Assert.True(Color(sheet, at).Red > 105);
        }

        (byte Red, byte Green, byte Blue) Color(MapChartSheet sheet, Vector2 place)
        {
            Vector2 at = MapGrid.OnMap(new(place.X, 0, place.Y), new(0, 0, sheet.Width, sheet.Height), world);
            int start = (Math.Min((int)at.Y, sheet.Height - 1) * sheet.Width + Math.Min((int)at.X, sheet.Width - 1)) * 4;
            return (sheet.Pixels[start], sheet.Pixels[start + 1], sheet.Pixels[start + 2]);
        }
    }

    /// <summary>A match in which both sides have moved out: an attack, a march, a defence, a fire mission and enemies in sight and lost from sight.</summary>
    internal sealed class Scene : IDisposable
    {
        private readonly PresentationSnapshotBuffer _buffer;

        internal Scene(string composition)
        {
            Match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 4209, composition: ScenarioRegistry.Default.Resolve(composition)) with
            { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
            _buffer = WorldHoverExtractionTests.Observe(Match, Interaction);
            Vector3 own = Start(Blue), foe = Start(Red);
            EntityId[] tanks = Group(UnitIds.MainBattleTank, Blue, Vector3.Lerp(own, foe, .30f), 6), infantry = Group(UnitIds.RifleSquad, Blue, Vector3.Lerp(own, foe, .36f), 3),
                guns = Group(UnitIds.MobileArtillery, Blue, Vector3.Lerp(own, foe, .2f), 3), scouts = Group(UnitIds.ScoutVehicle, Blue, Vector3.Lerp(own, foe, .12f), 2);
            Group(UnitIds.MainBattleTank, Red, Vector3.Lerp(own, foe, .40f), 4);
            Hidden = Group(UnitIds.RifleSquad, Red, Vector3.Lerp(own, foe, .43f), 2);
            foreach (EntityId unit in Match.Simulation.Entities.Query<ControllableEntity, UnitIdentity>())
                if (Match.Simulation.Entities.GetComponent<ControllableEntity>(unit).Owner == Red && Match.Simulation.Entities.HasComponent<FirePolicyState>(unit)) Match.Simulation.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            SimulationTick tick = Match.Simulation.CurrentTick;
            Match.Simulation.SubmitCommand(new AttackMoveCommand(Blue, tanks, Ground(Vector3.Lerp(own, foe, .55f)), tick), tick.Next());
            Match.Simulation.SubmitCommand(new HoldPositionCommand(Blue, infantry, tick), tick.Next());
            Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, scouts, Ground(Vector3.Lerp(own, foe, .28f) + new Vector3(300, 0, 0)), tick), tick.Next());
            Match.Simulation.SubmitCommand(new FireMissionCommand(Blue, guns, Ground(Vector3.Lerp(own, foe, .42f)), 6, tick), tick.Next());
            Obstacles(BuildingIds.Minefield, Vector3.Lerp(own, foe, .36f) + new Vector3(0, 0, 150));
            Obstacles(BuildingIds.BarbedWire, Vector3.Lerp(own, foe, .36f) - new Vector3(0, 0, 150));
            Interaction.SetMapOpen(true);
            Interaction.SetStrategicOverlay(StrategicOverlayMode.All);
        }

        internal MatchRuntime Match { get; }
        internal PresentationInteractionState Interaction { get; } = new();
        internal EntityId[] Hidden { get; }

        internal PresentationSnapshot After(int ticks)
        {
            for (int i = 0; i < ticks; i++) Match.Simulation.AdvanceOneTick();
            Assert.True(_buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }

        private Vector3 Start(PlayerId player) => Match.Battlefield.Starts.Single(start => start.Player == player).CommandCorePosition;

        private Vector3 Ground(Vector3 place) => Match.Terrain.TrySampleHeight(place.X, place.Z, out float height) ? place with { Y = height } : place;

        private EntityId[] Group(UnitId kind, PlayerId owner, Vector3 middle, int count) =>
            [.. Enumerable.Range(0, count).Select(i => Match.UnitFactory.Create(Match.Services.UnitDefinitions[kind], Ground(middle + new Vector3(i % 3 * 14, 0, i / 3 * 14)), owner))];

        /// <summary>Six finished parts in a row.</summary>
        private void Obstacles(BuildingId kind, Vector3 middle)
        {
            BuildingDefinition definition = Match.Services.BuildingDefinitions[kind];
            EntityRegistry entities = Match.Simulation.Entities;
            var size = new Vector3(definition.Footprint.Width, definition.Footprint.Height, definition.Footprint.Depth);
            for (int i = 0; i < 6; i++)
            {
                EntityId part = entities.CreateEntity();
                entities.AddComponent(part, new WorldTransform(Ground(middle + new Vector3(0, 0, 20 * i - 50)), Quaternion.Identity, size));
                entities.AddComponent(part, new VisualIdentity(definition.VisualId));
                entities.AddComponent(part, new ControllableEntity(Blue, ControllableEntityCategory.Building));
                entities.AddComponent(part, new SpatialPresence(size * .5f, new SpatialEntryMetadata(Blue.Value, (ulong)ControllableEntityCategory.Building, SpatialMobility.Static)));
                entities.AddComponent(part, new Fortification(definition.Fortification));
                entities.AddComponent(part, new CompletedBuilding(kind, Blue, Match.Simulation.CurrentTick));
            }
        }

        public void Dispose() => Match.Dispose();
    }
}
