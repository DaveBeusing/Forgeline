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

public sealed class FortificationLineTests
{
    [Fact]
    public void DraggingBuildsEverySegmentOfTheLine()
    {
        using var field = new Field();
        Assert.True(field.Controller.IsDrawingLines);
        field.PointAt(field.Start);
        Assert.Single(field.Controller.Line.Segments);

        field.Press();
        field.PointAt(field.End);
        Assert.True(field.Controller.Line.IsDrawing);
        Assert.Equal(3, field.Controller.Line.Segments.Count);
        Assert.False(field.Controller.TryTakePlacementRequest(out _));
        PlacementContextFeedbackView view = field.View;
        Assert.Equal(PlacementContextState.Valid, view.State);
        Assert.Equal("3 SEGMENTS / 60 STEEL", view.Reason);

        field.Release();
        Assert.Equal(3, field.SubmitRequests());
        field.Tick();
        Assert.Equal(3, Fortification.CountOwnedBy(field.Match.Simulation.Entities, Field.Player));
        // The tool stays in the hand for the next line.
        Assert.True(field.Controller.IsDrawingLines);
        Assert.False(field.Controller.AwaitingResult);
        Assert.False(field.Controller.Line.IsDrawing);
    }

    [Fact]
    public void ReleasingBeforeTheCheckIsBackWaitsForIt()
    {
        using var field = new Field();
        field.PointAt(field.Start);
        field.Press();
        field.Aim(field.End);
        field.Release();
        Assert.False(field.Controller.TryTakePlacementRequest(out _));
        // The pointer may move on. The released line does not follow it.
        field.Aim(field.Start + new Vector3(0, 0, 64));
        field.Tick();
        Assert.Equal(3, field.SubmitRequests());
    }

    [Theory]
    [InlineData(PlatformKey.Escape)]
    [InlineData(PlatformKey.Unknown)]
    public void TheFirstCancelDropsTheLineAndTheSecondPutsTheToolAway(PlatformKey key)
    {
        using var field = new Field();
        field.PointAt(field.Start);
        field.Press();
        field.PointAt(field.End);
        field.CancelWith(key);
        Assert.False(field.Controller.Line.IsDrawing);
        Assert.True(field.Controller.IsActive);
        field.Release();
        field.Tick();
        Assert.False(field.Controller.TryTakePlacementRequest(out _));

        field.CancelWith(key);
        Assert.False(field.Controller.IsActive);
    }

    [Fact]
    public void OnlySegmentsThatCanBePaidForAreRequested()
    {
        using var field = new Field();
        var storage = field.Match.Simulation.Entities.GetComponent<InventoryStorage>(field.Core).InventoryId;
        double steel = field.Match.Inventories.GetQuantity(storage, ResourceIds.Steel);
        Assert.True(field.Match.Inventories.Remove(storage, ResourceIds.Steel, steel - 45).Succeeded);
        field.PointAt(field.Start);
        field.Press();
        field.PointAt(field.End);
        Assert.Equal(PlacementContextState.MissingMaterials, field.View.State);
        Assert.Equal("MATERIALS ONLY FOR 2 OF 3 SEGMENTS / 60 STEEL", field.View.Reason);
        field.Release();
        Assert.Equal(2, field.SubmitRequests());
    }

    [Fact]
    public void ALineThatBlocksARoadIsMarkedBeforeItIsBuilt()
    {
        using var field = new Field();
        var edge = field.Match.Logistics.GetEdges().First(edge => edge.Enabled);
        Assert.True(field.Match.Logistics.TryGetNode(edge.Source, out var source));
        Assert.True(field.Match.Logistics.TryGetNode(edge.Destination, out var destination));
        FortificationRouteImpact road = new(0, 0, true);
        Assert.Equal("BLOCKS A SUPPLY ROAD", RtsFortificationLineController.Warning(road));
        Assert.Equal("ENCLOSES 1 OWN UNIT / CUTS OFF 2 OWN BUILDINGS", RtsFortificationLineController.Warning(new(1, 2, false)));

        for (int step = 1; step < 32; step++)
        {
            field.PointAt(Vector3.Lerp(source.WorldPosition, destination.WorldPosition, step / 32f));
            if (field.View.State != PlacementContextState.Warning) continue;
            Assert.StartsWith("BLOCKS A SUPPLY ROAD", field.View.Reason);
            return;
        }
        Assert.Fail("No place along the road can be built on.");
    }

    [Fact]
    public void AnOrdinaryBuildingIsStillPlacedWithOneClick()
    {
        using var field = new Field();
        field.Controller.SelectBuilding(BuildingIds.PowerPlant);
        Assert.False(field.Controller.IsDrawingLines);
        field.PointAt(EarlyGameGuidanceTests.FindPlacement(field.Match, BuildingIds.PowerPlant));
        field.Press();
        Assert.True(field.Controller.TryTakePlacementRequest(out var request));
        Assert.Equal(BuildingIds.PowerPlant, request.BuildingId);
        Assert.True(field.Controller.AwaitingResult);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    public void ABuiltGunTurnsTowardsItsTarget(uint kind)
    {
        using var field = new Field();
        var position = new BuildingId(kind);
        field.Match.Simulation.Entities.AddComponent(field.Match.Simulation.Entities.CreateEntity(), new TechnologyCapabilityUnlock(Field.Player,
            TechnologyCapabilityIds.FieldEngineering, TechnologyIds.IndustrialStandardization, field.Match.Simulation.CurrentTick));
        field.Controller.SelectBuilding(position);
        field.PointAt(field.Start);
        field.Press();
        field.Release();
        Assert.Equal(1, field.SubmitRequests());
        field.Match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        EntityRegistry entities = field.Match.Simulation.Entities;
        // The work waits for engineers, so it is finished here.
        EntityId[] sites = [.. entities.Query<ConstructionSite, Fortification>()];
        foreach (EntityId site in sites) entities.SetComponent(site, entities.GetComponent<ConstructionSite>(site).Advance(finish: true));
        field.Match.Simulation.RunTicks(4, TestContext.Current.CancellationToken);

        EntityId gun = default;
        foreach (EntityId building in entities.Query<CompletedBuilding>())
            if (entities.GetComponent<CompletedBuilding>(building).BuildingId == position) gun = building;
        WorldTransform source = entities.GetComponent<WorldTransform>(gun);
        EntityId enemy = field.Match.GetBase(new PlayerId(2)).StartingUnits.First(unit => entities.HasComponent<SuppressionProfile>(unit));
        var sight = new TerrainLineOfFirePolicy(field.Match.Terrain);
        Vector3 place = Enumerable.Range(0, 16)
            .Select(step => source.Position + new Vector3(MathF.Sin(step * MathF.PI / 8), 0, MathF.Cos(step * MathF.PI / 8)) * 40)
            .Select(position => field.Match.Terrain.TrySampleHeight(position.X, position.Z, out float ground) ? position with { Y = ground + .9f } : position)
            .First(position => sight.HasLineOfFire(gun, enemy, source.Position, position));
        entities.SetComponent(enemy, entities.GetComponent<WorldTransform>(enemy) with { Position = place });
        // The twin gun needs time to turn, and the squad has to survive that.
        entities.SetComponent(enemy, new HealthState(100_000, 100_000));
        field.Match.Simulation.RunTicks(position == BuildingIds.AirDefencePosition ? 70UL : 12, TestContext.Current.CancellationToken);

        RenderInstance instance = field.Instance(gun);
        Vector3 aim = Vector3.Transform(entities.GetComponent<WorldTransform>(enemy).Position - source.Position, Quaternion.Inverse(source.Rotation));
        Assert.Equal(enemy, entities.GetComponent<WeaponState>(gun).Target);
        Assert.Equal(MathF.Atan2(aim.X, aim.Z), instance.BuildingFeature.AimYawRadians, precision: 3);
        Assert.Equal(0, instance.UnitFeature.AimYawRadians);

        PlayerSupplyActionReadModel supply = field.Select(gun);
        Assert.True(supply.IsFixedGun);
        Assert.InRange(supply.AmmunitionFraction, .01, .99);
        Assert.DoesNotContain("TANK", LogisticsStatusCatalog.FieldSupply(supply), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en-US", "NO POWER / HALF RANGE", "NO AMMUNITION")]
    [InlineData("de-DE", "KEIN STROM / HALBE REICHWEITE", "KEINE MUNITION")]
    public void AnAirDefencePositionSaysThatPowerOrAmmunitionIsMissing(string culture, string power, string ammunition)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            using var field = new Field();
            EntityRegistry entities = field.Match.Simulation.Entities;
            entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(Field.Player, TechnologyCapabilityIds.FieldEngineering,
                TechnologyIds.IndustrialStandardization, field.Match.Simulation.CurrentTick));
            field.Controller.SelectBuilding(BuildingIds.AirDefencePosition);
            field.PointAt(field.Start);
            field.Press();
            field.Release();
            Assert.Equal(1, field.SubmitRequests());
            field.Match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
            EntityId[] sites = [.. entities.Query<ConstructionSite, Fortification>()];
            foreach (EntityId site in sites)
                entities.SetComponent(site, entities.GetComponent<ConstructionSite>(site).Advance(finish: true));
            field.Match.Simulation.RunTicks(4, TestContext.Current.CancellationToken);
            EntityId gun = default;
            foreach (EntityId building in entities.Query<CompletedBuilding>())
                if (entities.GetComponent<CompletedBuilding>(building).BuildingId == BuildingIds.AirDefencePosition) gun = building;

            // The base has no spare power for it.
            PowerConsumer consumer = entities.GetComponent<PowerConsumer>(gun);
            entities.SetComponent(gun, new PowerConsumer(consumer.Demand, consumer.Priority, false, 0, consumer.State));
            field.Tick();
            Assert.Contains(field.Snapshot.FieldWork.Work, work => FieldWorkText.Status(work) == power);

            // Without ammunition the gun is silent, and that matters more.
            InventoryId magazine = entities.GetComponent<AmmunitionState>(gun).InventoryId, stock = entities.GetComponent<InventoryStorage>(field.Core).InventoryId;
            foreach (InventoryId store in new[] { stock, magazine })
                field.Match.Inventories.Remove(store, ResourceIds.Ammunition, field.Match.Inventories.GetQuantity(store, ResourceIds.Ammunition));
            field.Tick();
            field.Tick();
            Assert.Contains(field.Snapshot.FieldWork.Work, work => FieldWorkText.Status(work) == ammunition);
            Assert.DoesNotContain(field.Snapshot.FieldWork.Work, work => FieldWorkText.Status(work) == power);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void ANewAirDefencePositionShowsItsReachAndWhatNobodyProtects()
    {
        using var field = new Field();
        EntityRegistry entities = field.Match.Simulation.Entities;
        field.Controller.SelectBuilding(BuildingIds.BarrierWall);
        field.PointAt(field.Start);
        field.Tick();
        Assert.Null(field.Snapshot.PlacementPreview!.Value.AirCover);

        field.Controller.SelectBuilding(BuildingIds.AirDefencePosition);
        field.PointAt(field.Start);
        field.Tick();
        Assert.Contains("TECH REQUIRED", $"{field.View}", StringComparison.Ordinal);
        PlayerActionSnapshot actions = field.Snapshot.PlayerActions!;
        int index = Enumerable.Range(0, actions.Construction.Count).First(item => actions.Construction[item].BuildingId == BuildingIds.AirDefencePosition);
        Assert.Equal(TechnologyCapabilityIds.FieldEngineering, actions.Construction[index].MissingCapability);
        Assert.Equal("TECH REQUIRED", PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Construction, index, actions).DisabledReason);

        entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(Field.Player, TechnologyCapabilityIds.FieldEngineering,
            TechnologyIds.IndustrialStandardization, field.Match.Simulation.CurrentTick));
        field.Tick();
        Assert.Empty(field.Snapshot.PlayerActions!.Construction[index].MissingTechnology);
        AirCover cover = field.Snapshot.PlacementPreview!.Value.AirCover!;
        Assert.NotNull(cover);
        Assert.Equal(320, Assert.Single(cover.Planned).RangeMeters);
        Assert.Equal(160, cover.RangeBySightMeters);
        Assert.Empty(cover.Guards);
        // The base lies open. What the new position would reach is no gap any more.
        Assert.NotEmpty(cover.Gaps);
        Assert.All(cover.Gaps, gap => Assert.Equal(cover.Planned[0].Covers(gap.Position), gap.CoveredByNew));

        // A flak tank next to the core protects it. Without ammunition it does not.
        Vector3 home = entities.GetComponent<WorldTransform>(field.Core).Position;
        EntityId flak = new UnitFactory(entities, field.Match.Inventories, field.Match.CargoTransport, field.Match.Terrain)
            .Create(field.Match.Services.UnitDefinitions[UnitIds.FlakTank], home + new Vector3(40, 0, 0), Field.Player);
        field.Tick();
        cover = field.Snapshot.PlacementPreview!.Value.AirCover!;
        Assert.Equal(350, Assert.Single(cover.Guards).RangeMeters);
        Assert.DoesNotContain(cover.Gaps, gap => Vector3.Distance(gap.Position, home) < 1);
        var draw = new DebugDraw { Enabled = true };
        cover.Draw(draw, field.Match.Terrain);
        Assert.Contains(draw.Labels, label => label.Text == FieldWorkText.AirRange(320));

        // The core would fill it up again.
        foreach (InventoryId stock in new[] { entities.GetComponent<InventoryStorage>(field.Core).InventoryId, entities.GetComponent<AmmunitionState>(flak).InventoryId })
            field.Match.Inventories.Remove(stock, ResourceIds.Ammunition, field.Match.Inventories.GetQuantity(stock, ResourceIds.Ammunition));
        field.Tick();
        field.Tick();
        Assert.Empty(field.Snapshot.PlacementPreview!.Value.AirCover!.Guards);
    }

    private sealed class Field : IDisposable
    {
        public static readonly PlayerId Player = new(1);
        private readonly InputState _input = new();
        private readonly PresentationInteractionState _interaction = new();
        private readonly PresentationSnapshotBuffer _buffer = new();
        private readonly RtsCamera _camera = SameTypeSelectionTests.Camera();
        private readonly PlayerCommandGateway _gateway;
        private PresentationSnapshot? _snapshot;

        public Field()
        {
            Match = WorldHoverExtractionTests.CreateScenario();
            Core = Match.GetBase(Player).CommandCore;
            _gateway = new PlayerCommandGateway(Match.Simulation, Match.Services.BuildingCommands, Match.BattlefieldRuntime.MatchStateEntity);
            Match.Simulation.RegisterTickObserver(_gateway);
            Match.Simulation.RegisterTickObserver(new PresentationExtractor(_buffer,
                new PresentationExtractionContext(Match, Player, _interaction, _gateway)));
            Match.Simulation.AdvanceOneTick();
            (Start, End) = FindLine();
            Controller.SelectBuilding(BuildingIds.BarrierWall);
        }

        public MatchRuntime Match { get; }
        public EntityId Core { get; }
        public PresentationSnapshot Snapshot => _snapshot!;
        public RtsBuildingPlacementController Controller { get; } = new(Player);
        public Vector3 Start { get; }
        public Vector3 End { get; }
        public PlacementContextFeedbackView View => PlacementContextFeedback.Resolve(Controller, _snapshot);

        /// <summary>Moves the pointer without waiting for the simulation.</summary>
        public void Aim(Vector3 target)
        {
            _camera.CenterOn(target);
            _input.BeginFrame();
            _input.Apply(PlatformInputEvent.PointerMoved(800, 450));
            Update();
        }

        public void PointAt(Vector3 target)
        {
            Aim(target);
            Tick();
        }

        public void Tick()
        {
            Match.Simulation.AdvanceOneTick();
            Assert.True(_buffer.TryReadLatest(out _snapshot));
            _input.BeginFrame();
            Update();
        }

        public RenderInstance Instance(EntityId entity)
        {
            Assert.True(_buffer.TryReadLatest(out _snapshot));
            return _snapshot!.Instances.ToArray().Single(candidate => candidate.Entity == entity);
        }

        public PlayerSupplyActionReadModel Select(EntityId entity)
        {
            _interaction.SetSelection([entity]);
            Tick();
            return Assert.NotNull(_snapshot!.PlayerActions!.Supply);
        }

        public void Press() => Button(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left);
        public void Release() => Button(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Left);

        public void CancelWith(PlatformKey key)
        {
            if (key == PlatformKey.Unknown)
            {
                Button(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Right);
                Button(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Right);
                return;
            }
            foreach (var kind in new[] { PlatformInputEventKind.KeyDown, PlatformInputEventKind.KeyUp })
            {
                _input.BeginFrame();
                _input.Apply(PlatformInputEvent.KeyChanged(kind, key));
                Update();
            }
        }

        public int SubmitRequests()
        {
            int count = 0;
            while (Controller.TryTakePlacementRequest(out var request))
            {
                Assert.True(_gateway.SubmitBuild(Player, request.BuildingId, request.Position, request.Orientation,
                    Core, Match.Simulation.CurrentTick, playerGrid: true).Accepted);
                count++;
            }
            return count;
        }

        public void Dispose() => Match.Dispose();

        private void Button(PlatformInputEventKind kind, PlatformMouseButton button)
        {
            _input.BeginFrame();
            _input.Apply(PlatformInputEvent.MouseButtonChanged(kind, button, 800, 450));
            Update();
        }

        private void Update() => Controller.Update(_input, _camera, Match.Terrain, _snapshot, _interaction, 1600, 900);

        private (Vector3 Start, Vector3 End) FindLine()
        {
            Vector3 home = Match.Simulation.Entities.GetComponent<WorldTransform>(Core).Position;
            BuildingDefinition wall = Match.Services.BuildingDefinitions[BuildingIds.BarrierWall];
            var check = new FortificationRouteCheck();
            for (int z = -6; z <= 6; z++)
                for (int x = -6; x <= 6; x++)
                {
                    Vector3 start = home + new Vector3(x * 16, 0, z * 16), end = start + new Vector3(32, 0, 0);
                    var line = Match.Services.BuildingPlacement.CreateLinePreview(Match.Simulation.Entities, Player, wall.Id, start, end, default);
                    if (line.Count == 3 && line.All(static segment => segment.IsValid) &&
                        !check.Evaluate(Match.Simulation.Entities, Player, Core, Match.Services.Navigation.World.Grid, Match.Logistics, line, wall).HasWarning)
                        return (start, end);
                }
            throw new InvalidOperationException("No room for a wall in the base.");
        }
    }
}
