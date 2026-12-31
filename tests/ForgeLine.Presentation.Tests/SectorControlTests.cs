using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SectorControlTests
{
    private static readonly AxisAlignedBounds Bounds = new(new(0, -64, 0), new(1024, 128, 1024));
    private static readonly BattlefieldSectors Map = new(
        [new("west", "West", new(256, 512)), new("east", "East", new(768, 512))], Bounds);

    [Theory]
    [InlineData(false, 0, false, 0, .1f, SectorState.Unknown)]
    [InlineData(false, 0, false, 0, .6f, SectorState.Secure)]
    [InlineData(true, 0, false, 0, 0f, SectorState.Secure)]
    [InlineData(true, 2, true, 3, 1f, SectorState.Contested)]
    [InlineData(true, 2, true, 4, 1f, SectorState.Threatened)]
    [InlineData(true, 0, true, 1, 1f, SectorState.Threatened)]
    [InlineData(true, 0, true, 0, 1f, SectorState.Contested)]
    [InlineData(false, 0, true, 1, 1f, SectorState.Lost)]
    public void StateFollowsFromOwnAndKnownEnemyPresence(bool own, int ownTroops, bool enemy, int enemyTroops, float visible, SectorState expected) =>
        Assert.Equal(expected, SectorControlRules.Classify(new(own, ownTroops, enemy, enemyTroops, visible), SectorState.Unknown));

    [Fact]
    public void ThresholdsKeepTheCurrentState()
    {
        SectorObservation even = new(true, 2, true, 3, 1), watched = new(false, 0, false, 0, .45f);
        Assert.Equal(SectorState.Threatened, SectorControlRules.Classify(even, SectorState.Threatened));
        Assert.Equal(SectorState.Contested, SectorControlRules.Classify(even, SectorState.Contested));
        Assert.Equal(SectorState.Secure, SectorControlRules.Classify(watched, SectorState.Secure));
        Assert.Equal(SectorState.Unknown, SectorControlRules.Classify(watched, SectorState.Unknown));
    }

    [Fact]
    public void EveryStateHasItsOwnPatternAndLabel()
    {
        SectorState[] states = Enum.GetValues<SectorState>();
        string Pattern(SectorState state) => string.Concat(from z in Enumerable.Range(0, 8) from x in Enumerable.Range(0, 8)
            select SectorControlRules.Fills(state, x, z) ? '#' : '.');
        Assert.Equal(states.Length, states.Select(Pattern).Distinct().Count());
        Assert.Equal(states.Length, states.Select(SectorControlRules.Label).Distinct().Count());
    }

    [Fact]
    public void AChangeShowsOnlyAfterItHeldForThreeSeconds()
    {
        var match = new Match();
        match.Own(0, 2);
        Assert.Equal(SectorState.Secure, match.At(20)[0].State);
        for (int i = 0; i < 4; i++) match.See(i + 1, new(300 + i, 0, 500));
        Assert.Equal(SectorState.Secure, match.At(30)[0].State);
        Assert.Equal(SectorState.Secure, match.At(70)[0].State);
        Assert.Null(match.Tracker.Alert);
        Assert.Equal(SectorState.Threatened, match.At(80)[0].State);
        Assert.Equal("SECTOR THREATENED / WEST", match.Tracker.Alert!.Value.Label);
        Assert.Equal(301.5f, match.Tracker.Alert.Value.Position.X, 1);
    }

    [Fact]
    public void AnEnemyThatCrossesTheBorderAgainAndAgainDoesNotFlicker()
    {
        var match = new Match();
        match.Own(0, 1);
        match.Own(1, 1);
        match.At(20);
        for (ulong tick = 30; tick < 400; tick += 10)
        {
            match.See(1, new(tick / 10 % 2 == 0 ? 500 : 524, 0, 500));
            var sectors = match.At(tick);
            Assert.Equal(SectorState.Secure, sectors[0].State);
            Assert.Equal(SectorState.Secure, sectors[1].State);
        }
        Assert.Null(match.Tracker.Alert);
    }

    [Fact]
    public void EachChangeRaisesOneAlertThatEndsAfterFifteenSeconds()
    {
        var match = new Match();
        match.Own(0, 1);
        match.At(20);
        match.KeepSeeing(1, new(300, 0, 500));
        match.KeepSeeing(2, new(310, 0, 500));
        ulong cause = 0;
        for (ulong tick = 30; tick <= 90; tick += 10) match.At(tick);
        cause = match.Tracker.Alert!.Value.Cause;
        for (ulong tick = 100; tick < 380; tick += 10)
        {
            match.At(tick);
            Assert.Equal(cause, match.Tracker.Alert!.Value.Cause);
        }
        for (ulong tick = 390; tick < 800; tick += 10)
        {
            Assert.Equal(SectorState.Threatened, match.At(tick)[0].State);
            Assert.Null(match.Tracker.Alert);
        }
        match.LoseAll(0);
        for (ulong tick = 800; tick <= 870; tick += 10) match.At(tick);
        Assert.Equal("SECTOR LOST / WEST", match.Tracker.Alert!.Value.Label);
        Assert.NotEqual(cause, match.Tracker.Alert.Value.Cause);
    }

    [Fact]
    public void ASectorThatWasNeverOwnIsEnemyHeldAndRaisesNoAlert()
    {
        var match = new Match();
        match.Own(0, 1);
        match.KeepSeeing(1, new(800, 0, 500));
        match.KeepSeeing(2, new(810, 0, 500));
        Assert.Equal("ENEMY HELD", match.At(20)[1].Label);
        match.Own(1, 1);
        for (ulong tick = 30; tick <= 120; tick += 10) match.At(tick);
        Assert.Equal(SectorState.Threatened, match.Tracker.Current!.Sectors[1].State);
        match.LoseAll(1);
        for (ulong tick = 130; tick <= 220; tick += 10) match.At(tick);
        Assert.Equal("ENEMY HELD", match.Tracker.Current!.Sectors[1].Label);
        Assert.Null(match.Tracker.Alert);
    }

    [Fact]
    public void ADestroyedEnemyStaysForgottenWhenThePlaceGoesOutOfSight()
    {
        var match = new Match();
        match.Own(0, 1);
        match.See(1, new(800, 0, 500));
        Assert.Equal(SectorState.Lost, match.At(20)[1].State);
        match.LookAt = new(800, 0, 500);
        for (ulong tick = 30; tick <= 200; tick += 10) match.At(tick);
        Assert.Equal(0, match.Tracker.Current!.Sectors[1].Observation.EnemyTroops);
        match.LookAt = null;
        for (ulong tick = 210; tick <= 400; tick += 10) match.At(tick);
        Assert.False(match.Tracker.Current!.Sectors[1].Observation.EnemyPresence);
    }

    [Fact]
    public void AUnitIsRememberedForAMinuteAndABuildingUntilItsPlaceIsSeenEmpty()
    {
        uint factory = 0x8000_0000u | (uint)BuildingIds.VehicleFactory.Value;
        var match = new Match();
        match.See(1, new(800, 0, 500));
        match.See(2, new(200, 0, 500), factory);
        Assert.Equal((0, 1), (match.At(20)[0].Observation.EnemyTroops, match.At(20)[1].Observation.EnemyTroops));
        match.At(1100);
        Assert.True(match.Tracker.Current!.Sectors[1].Observation.EnemyPresence);
        match.At(1300);
        Assert.False(match.Tracker.Current!.Sectors[1].Observation.EnemyPresence);
        match.At(20_000);
        Assert.True(match.Tracker.Current!.Sectors[0].Observation.EnemyPresence);
    }

    [Fact]
    public void TrenchesAndWallsOfTheEnemyAreNoPresence()
    {
        var match = new Match();
        match.See(1, new(800, 0, 500), 0x8000_0000u | (uint)BuildingIds.Trench.Value);
        match.See(2, new(810, 0, 500), 0x8000_0000u | (uint)BuildingIds.BarrierWall.Value);
        Assert.False(match.At(20)[1].Observation.EnemyPresence);
        match.See(3, new(820, 0, 500), 0x8000_0000u | (uint)BuildingIds.WeaponPosition.Value);
        Assert.Equal(1, match.At(30)[1].Observation.EnemyTroops);
    }

    [Fact]
    public void TheSameCourseGivesTheSameResult()
    {
        static string Run()
        {
            var match = new Match();
            match.Own(0, 2);
            var text = new System.Text.StringBuilder();
            for (ulong tick = 10; tick < 600; tick += 10)
            {
                for (int i = 0; i < 4; i++) match.See(i + 1, new(900 - (float)tick + i * 20, 0, 400 + i * 40));
                foreach (var sector in match.At(tick)) text.Append(sector);
                foreach (var part in match.Tracker.Current!.Front) text.Append(part);
            }
            return text.ToString();
        }
        Assert.Equal(Run(), Run());
    }

    [Fact]
    public void TheFrontRunsBetweenBothSidesAndPointsAtTheEnemy()
    {
        var match = new Match();
        match.OwnAt(new(300, 512));
        match.See(1, new(700, 0, 512));
        match.At(20);
        var front = match.Tracker.Current!.Front;
        Assert.NotEmpty(front);
        Assert.All(front, part =>
        {
            Assert.InRange(part.Start.X, 490, 510);
            Assert.InRange(part.End.X, 490, 510);
            Assert.Equal(1, part.TowardsEnemy.X, 2);
        });
        // Far away from both sides there is no front.
        match = new();
        match.OwnAt(new(20, 20));
        match.See(1, new(1000, 0, 1000));
        match.At(20);
        Assert.DoesNotContain(match.Tracker.Current!.Front, part => Vector3.Distance(part.Start, new(20, 1, 20)) > 800);
    }

    [Fact]
    public void ANewMatchAndAnEarlierTickStartOver()
    {
        var match = new Match();
        match.Own(0, 1);
        match.At(20);
        match.KeepSeeing(1, new(300, 0, 500));
        match.KeepSeeing(2, new(310, 0, 500));
        for (ulong tick = 30; tick <= 100; tick += 10) match.At(tick);
        Assert.NotNull(match.Tracker.Alert);
        Assert.Equal(SectorState.Threatened, match.At(10)[0].State);
        Assert.Null(match.Tracker.Alert);
        match.Session = new(2);
        match.LoseAll(0);
        Assert.Equal("ENEMY HELD", match.At(20)[0].Label);
    }

    [Fact]
    public void SectorsCoverTheMapAndKeepTheirBorders()
    {
        foreach (var definition in new[] { CentralDivideBattlefield.Create(), SplitBasinBattlefield.Create() })
        {
            var bounds = new AxisAlignedBounds(new(0, -64, 0), new(definition.Metadata.WidthMeters, 128, definition.Metadata.HeightMeters));
            var sectors = BattlefieldSectors.Create(definition, bounds);
            Assert.InRange(sectors.Sectors.Length, 8, BattlefieldSectors.MaximumSectors);
            Assert.NotEqual(sectors.Find(definition.Starts[0].CommandCorePosition.X, definition.Starts[0].CommandCorePosition.Z),
                sectors.Find(definition.Starts[1].CommandCorePosition.X, definition.Starts[1].CommandCorePosition.Z));
            foreach (var crossing in definition.Crossings)
                Assert.Equal(crossing.DisplayName, sectors.Sectors[sectors.Find(crossing.Position.X, crossing.Position.Z)].Name);
            foreach (var border in sectors.Borders)
            {
                Vector2 middle = (border.Start + border.End) * .5f, side = Vector2.Normalize(border.End - border.Start);
                side = new(-side.Y, side.X);
                int[] both = [sectors.Find(middle.X + side.X, middle.Y + side.Y), sectors.Find(middle.X - side.X, middle.Y - side.Y)];
                Assert.Equal([border.First, border.Second], both.Order());
            }
        }
    }

    [Fact]
    public void AMapWithoutAuthoredSectorsGetsThemFromItsLayout()
    {
        BattlefieldDefinition source = SplitBasinBattlefield.Create();
        var generated = new BattlefieldDefinition(source.Metadata with { Key = "battlefield.generated.test" }, [.. source.Starts],
            [.. source.Resources], [], [.. source.Sites], [.. source.RoadNodes], [.. source.RoadEdges], [.. source.Crossings],
            [.. source.Objectives], [.. source.StaticNavigationObstacles], source.TerrainVisual);
        var bounds = new AxisAlignedBounds(new(0, -64, 0), new(2048, 128, 2048));
        string[] names = [.. BattlefieldSectors.Create(generated, bounds).Sectors.ToArray().Select(sector => sector.Name)];
        Assert.Equal(["West Base", "East Base", "West Expansion", "East Expansion", "West Mine", "East Mine",
            "West Forward Base", "East Forward Base", "North Fields", "South Fields", "Center"], names);
        Assert.Equal(names, BattlefieldSectors.Create(generated, bounds).Sectors.ToArray().Select(sector => sector.Name));
    }

    [Fact]
    public void AHiddenEnemyChangesNothing()
    {
        CancellationToken stop = TestContext.Current.CancellationToken;
        using var scenario = WorldHoverExtractionTests.CreateScenario();
        using var other = WorldHoverExtractionTests.CreateScenario();
        var interaction = new PresentationInteractionState();
        interaction.SetStrategicOverlay(StrategicOverlayMode.Front);
        PresentationSnapshotBuffer seen = WorldHoverExtractionTests.Observe(scenario, interaction),
            changed = WorldHoverExtractionTests.Observe(other, interaction);
        // The whole enemy side moves next to the center, but stays out of sight.
        EntityRegistry entities = other.Simulation.Entities;
        int moved = 0;
        foreach (EntityId entity in entities.Query<UnitIdentity, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
        {
            if (entities.GetComponent<ControllableEntity>(entity).Owner == new PlayerId(1)) continue;
            WorldTransform transform = entities.GetComponent<WorldTransform>(entity);
            entities.SetComponent(entity, transform with { Position = new(1800 + 12 * moved++, transform.Position.Y, 1536) });
        }
        Assert.True(moved > 0);
        for (int tick = 0; tick < 30; tick++)
        {
            stop.ThrowIfCancellationRequested();
            scenario.Simulation.AdvanceOneTick();
            other.Simulation.AdvanceOneTick();
        }
        int near = 0;
        foreach (EntityId entity in entities.Query<UnitIdentity, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<ControllableEntity>(entity).Owner != new PlayerId(1) &&
                entities.GetComponent<WorldTransform>(entity).Position.X < 2200) near++;
        Assert.Equal(moved, near);
        Assert.True(seen.TryReadLatest(out var first));
        Assert.True(changed.TryReadLatest(out var second));
        Assert.Equal(first.StrategicOverlay!.Sectors!.Sectors, second.StrategicOverlay!.Sectors!.Sectors);
        Assert.Equal(first.StrategicOverlay.Sectors.Front, second.StrategicOverlay.Sectors.Front);
        Assert.Contains(first.StrategicOverlay.Sectors.Sectors, sector => sector is { Name: "West Base", State: SectorState.Secure });
        Assert.DoesNotContain(first.StrategicOverlay.Sectors.Sectors, sector => sector.Observation.EnemyPresence);
    }

    [Fact]
    public void AFrontLineMatchShowsOwnersAndPointsButNoHiddenEnemy()
    {
        PlayerId own = new(1), enemy = new(2);
        var course = new Match { FrontLine = new(500, [own, enemy], [120, 90], [own, enemy], [1, 2]) };
        course.Own(0, 2);
        var sectors = course.At(0);
        Assert.Equal(["WEST / OURS", "EAST / ENEMY / DOUBLE POINTS"], sectors.Select(sector => sector.Caption));
        Assert.Equal([SectorState.Secure, SectorState.Lost], sectors.Select(sector => sector.State));
        // The front follows the border of the own sectors, although no enemy was ever seen.
        Assert.NotEmpty(course.Tracker.Current!.Front);
        Assert.All(course.Tracker.Current.Front, piece =>
        {
            Assert.Equal(512, piece.Start.X, 1f);
            Assert.True(piece.TowardsEnemy.X > .99f);
        });
        Assert.Null(course.Tracker.Alert);

        course.FrontLine = course.FrontLine with { Owners = [PlayerId.None, enemy] };
        Assert.Equal("WEST / OPEN", course.At(20)[0].Caption);
        Assert.Empty(course.Tracker.Current!.Front);

        course.FrontLine = course.FrontLine with { Owners = [own, enemy] };
        for (ulong tick = 40; tick <= 200; tick += 20) { course.See(1, new(300, 0, 512)); sectors = course.At(tick); }
        Assert.Equal("WEST / OURS / CONTESTED", sectors[0].Caption);

        Assert.Equal("Points 120 : 90 / 500", FrontLineScore.Create(course.FrontLine, own)!.Value.Text);
        Assert.Equal("Points 90 : 120 / 500", FrontLineScore.Create(course.FrontLine, enemy)!.Value.Text);
        Assert.Null(FrontLineScore.Create(null, own));
    }

    [Fact]
    public void TheAirspaceFollowsFromOwnUnitsAndIdentifiedContacts()
    {
        var course = new Match();
        course.Own(0, 2);
        course.Air.Add((Map.Sectors[0].Center, 200));
        Assert.Equal([AirspaceState.Own, AirspaceState.Open], course.At(0).Select(sector => sector.Airspace));
        Assert.Equal("WEST / SECURE / OUR AIRSPACE", course.Tracker.Current!.Sectors[0].Caption);

        // A tank says nothing about the air, a flak tank and a fighter do.
        Vector3 east = new(Map.Sectors[1].Center.X, 0, Map.Sectors[1].Center.Y);
        ulong tick = 20;
        for (; tick <= 100; tick += 20) { course.See(1, east, (uint)UnitIds.MainBattleTank.Value); course.At(tick); }
        Assert.Equal(AirspaceState.Open, course.Tracker.Current!.Sectors[1].Airspace);
        for (; tick <= 200; tick += 20) { course.See(2, east, (uint)UnitIds.FlakTank.Value); course.At(tick); }
        Assert.Equal(AirspaceState.Enemy, course.Tracker.Current!.Sectors[1].Airspace);

        // A fighter reaches both sectors, but nobody remembers it for long.
        Vector3 west = new(Map.Sectors[0].Center.X, 0, Map.Sectors[0].Center.Y);
        for (; tick <= 300; tick += 20) { course.See(3, west, (uint)UnitIds.Fighter.Value); course.At(tick); }
        Assert.Equal(AirspaceState.Contested, course.Tracker.Current!.Sectors[0].Airspace);
        for (; tick <= 600; tick += 20) course.At(tick);
        Assert.Equal([AirspaceState.Own, AirspaceState.Enemy], course.Tracker.Current!.Sectors.Select(sector => sector.Airspace));
    }

    [Fact]
    public void TheAlertLeadsToTheSectorWithoutAnEntity()
    {
        var experience = default(PlayerExperienceSnapshot) with
        {
            Player = new(1), Tick = new(4), MatchStatus = PlayerMatchStatus.Active, Alerts = PlayerAlertState.SectorEndangered
        };
        var position = new Vector3(1536, 4, 920);
        ActionableAlertSnapshot alerts = new AlertLifecycleTracker().Capture(new(1), experience, [],
            observations: [new(PlayerAlertState.SectorEndangered, 1, "SECTOR LOST / NORTH BRIDGE", position)]);
        ActionableAlert alert = Assert.Single(alerts.Alerts);
        Assert.True(alert is { CanFocus: true, Target.IsValid: false, Severity: AlertSeverity.Warning, Label: "SECTOR LOST / NORTH BRIDGE" });
        var snapshot = new PresentationSnapshot(new(4), TimeSpan.FromSeconds(.05), 0, [], sessionId: new(1),
            playerExperience: experience, alerts: alerts);
        GameplayHudLayout layout = GameplayHudLayout.Create(1600, 900, 96);
        var input = new InputState();
        var controller = new ActionableAlertController();
        controller.Update(input, snapshot, layout);
        ActionableAlertTests.Click(input, ActionableAlertLayout.Resolve(snapshot, layout).Card(0).Action);
        AlertActivation activation = controller.Update(input, snapshot, layout);
        Assert.Equal(position, activation.Position);
        Assert.False(activation.Target.IsValid || activation.OpenOperations);
    }

    private sealed class Match
    {
        private static readonly FactionId Faction = new(1);
        private readonly FactionIntelligenceStore _store = new();
        private readonly List<Vector2> _own = [];
        private readonly List<(int Entity, Vector3 Position)> _seen = [], _steady = [];
        private readonly Dictionary<int, uint> _identity = [];
        private readonly bool[] _present = new bool[2];
        private readonly int[] _troops = new int[2];

        public SectorControlTracker Tracker { get; } = new();
        public SimulationSessionId Session { get; set; } = new(1);
        public Vector3? LookAt { get; set; }
        public FrontLineReadModel? FrontLine { get; set; }
        public List<(Vector2 Place, float Reach)> Air { get; } = [];

        public void Own(int sector, int troops)
        {
            _present[sector] = true;
            _troops[sector] = troops;
            _own.Add(Map.Sectors[sector].Center);
        }

        public void OwnAt(Vector2 position)
        {
            _present[Map.Find(position.X, position.Y)] = true;
            _own.Add(position);
        }

        public void LoseAll(int sector)
        {
            _present[sector] = false;
            _troops[sector] = 0;
            _own.Remove(Map.Sectors[sector].Center);
        }

        public void See(int entity, Vector3 position, uint identity = 5)
        {
            _seen.Add((entity, position));
            _identity[entity] = identity;
        }

        public void KeepSeeing(int entity, Vector3 position)
        {
            _steady.Add((entity, position));
            _identity[entity] = 5;
        }

        public IReadOnlyList<SectorControlReadModel> At(ulong tick)
        {
            _store.BeginTick(new(tick));
            if (LookAt is { } place) _store.MarkVisibleCircle(Faction, place, 60);
            foreach ((int entity, Vector3 position) in _seen.Concat(_steady))
                _store.Observe(Faction, new((uint)entity, 1), new(new(2), _identity[entity]), position, IntelligenceState.Identified, new(tick));
            _seen.Clear();
            return Tracker.Update(Session, new(1), new(tick), 20, Map, new Flat(), _own, _present, _troops,
                _store.Capture(Faction, Bounds), FrontLine, Air).Sectors;
        }
    }

    private sealed class Flat : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => Bounds;
        public bool TrySampleHeight(float x, float z, out float height) { height = 0; return true; }
        public bool TrySampleNormal(float x, float z, out Vector3 normal) { normal = Vector3.UnitY; return true; }
    }
}
