using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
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
