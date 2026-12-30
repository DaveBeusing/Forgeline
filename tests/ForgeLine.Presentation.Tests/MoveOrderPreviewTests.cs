using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Navigation;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class MoveOrderPreviewTests
{
    private const float CellSize = 8;
    private static readonly PlayerId Player = new(1);
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();

    [Fact]
    public void GroupEndsOnThePreviewedPlaces()
    {
        TerrainWorld terrain = Terrain(static (_, _) => 0);
        var simulation = new SimulationCoordinator(ticksPerSecond: 20);
        var pathfinder = new HierarchicalPathfinder(NavigationWorld.Build(terrain,
            gridSettings: new() { CellSizeMeters = CellSize }, sectorSettings: new() { SectorSizeCells = 4 }));
        simulation.RegisterSystem(new FormationMovementSystem(pathfinder));
        simulation.RegisterSystem(new HierarchicalNavigationSystem(pathfinder));
        simulation.RegisterSystem(new GroundMovementSystem(terrain));
        // Mixed units: the largest radius and body set the spacing on both sides.
        UnitId[] kinds = [UnitIds.MainBattleTank, UnitIds.RifleSquad, UnitIds.ScoutVehicle, UnitIds.MainBattleTank, UnitIds.MobileArtillery];
        EntityId[] units = [.. kinds.Select((kind, index) => AddUnit(simulation, kind, new(40 + index * 9, 0, 40)))];
        (Vector3 target, MoveShape shape) = MoveOrderPreview.FromDrag(new(120, 0, 150), new(140, 0, 135), units.Length, reverse: false);
        var preview = new MoveOrderPreview(terrain, [], CellSize);
        RenderWorld world = World([.. units.Select((unit, index) => Instance(unit, kinds[index], new(40 + index * 9, 0, 40)))]);

        Assert.True(preview.Update(units, world, 1, target, shape, FormationTemplate.Compact));
        simulation.SubmitCommand(new MoveEntitiesCommand(Player, units, target, SimulationTick.Zero, shape: shape), new SimulationTick(1));
        simulation.RunTicks(900, TestContext.Current.CancellationToken);

        List<MovePreviewSlot> open = [.. preview.Slots];
        Assert.Equal(units.Length, open.Count);
        foreach (EntityId unit in units)
        {
            Vector3 position = simulation.Entities.GetComponent<WorldTransform>(unit).Position;
            MovePreviewSlot slot = open.MinBy(candidate => Flat(candidate.Position - position));
            Assert.InRange(Flat(slot.Position - position), 0, 2.1f);
            Assert.True(slot.Reachable);
            Assert.Equal(slot.HeadingRadians, simulation.Entities.GetComponent<GroundMovementState>(unit).HeadingRadians, .035f);
            open.Remove(slot);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeavyVehicleSeesWhichBridgesAreTooWeakForIt(bool heavy)
    {
        TerrainWorld terrain = Terrain(static (_, _) => 0);
        UnitId kind = heavy ? UnitIds.AssaultTank : UnitIds.MainBattleTank;
        var unit = new EntityId(1, 1);
        var preview = new MoveOrderPreview(terrain, [], CellSize) { WeakBridges = [new(new(100, -1, 100), new(140, 5, 140))] };
        RenderWorld world = World([Instance(unit, kind, new(40, 0, 40))]);
        preview.Update([unit], world, 1, new Vector3(120, 0, 120), new MoveShape(0), FormationTemplate.Compact);
        Assert.Equal(heavy, preview.ShowsWeakBridges);
        Assert.Equal(!heavy, Assert.Single(preview.Slots).Reachable);
        Assert.Equal(heavy, preview.Hint.Contains("BRIDGE TOO WEAK", StringComparison.Ordinal));
        preview.Update([unit], world, 1, new Vector3(60, 0, 60), new MoveShape(0), FormationTemplate.Compact);
        Assert.True(Assert.Single(preview.Slots).Reachable);
    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(-60, true)]
    [InlineData(-200, true)]
    public void ReversePreviewShowsWhatTheCommandDoes(float distance, bool reverses)
    {
        TerrainWorld terrain = Terrain(static (_, _) => 0);
        var simulation = new SimulationCoordinator();
        Vector3 start = new(128, 0, 230);
        EntityId tank = AddUnit(simulation, UnitIds.MainBattleTank, start);
        var preview = new MoveOrderPreview(terrain, [], CellSize);
        var shape = new MoveShape(Reverse: true);

        preview.Update([tank], World([Instance(tank, UnitIds.MainBattleTank, start)]), 1, start + Vector3.UnitZ * distance, shape, FormationTemplate.Compact);
        simulation.SubmitCommand(new MoveEntitiesCommand(Player, [tank], start + Vector3.UnitZ * distance, SimulationTick.Zero, shape: shape), new SimulationTick(1));
        simulation.AdvanceOneTick();

        Assert.Equal(reverses, preview.IsReversing);
        Assert.Equal(reverses, simulation.Entities.HasComponent<ReverseMovement>(tank));
        Assert.NotEmpty(preview.Hint);
        if (!reverses) { Assert.Empty(preview.Slots); return; }
        Vector3 ordered = simulation.Entities.GetComponent<MovementOrder>(tank).WorldTarget;
        Assert.InRange(Flat(Assert.Single(preview.Slots).Position - ordered), 0, .01f);
        Assert.InRange(Flat(start - ordered), 0, ReverseMovement.MaximumDistanceMeters + .01f);
    }

    [Fact]
    public void BlockedPlacesMatchTheNavigationGrid()
    {
        // A steep bank on one side, an authored obstacle and a visible building on the other.
        TerrainWorld terrain = Terrain(static (x, _) => x < 60 ? 0 : MathF.Min((x - 60) * 1.4f, 45));
        AxisAlignedBounds rock = new(new(20, 0, 60), new(30, 5, 90)), building = new(new(20, 0, 130), new(44, 8, 154));
        NavigationGrid grid = NavigationGridBuilder.Build(terrain, [rock, building], new() { CellSizeMeters = CellSize });
        var preview = new MoveOrderPreview(terrain, [rock], CellSize);
        var tank = new EntityId(1, 1);
        RenderInstance house = new(new(2, 1), new((building.Minimum + building.Maximum) / 2, Quaternion.Identity, building.Maximum - building.Minimum),
            new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, 2, new(Player, ControllableEntityCategory.Building),
            BuildingFeature: new(BuildingIds.PowerPlant, BuildingPresentationState.Operational));
        RenderWorld world = World([Instance(tank, UnitIds.MainBattleTank, new(5, 0, 5)), house]);
        NavigationCapabilities capabilities = NavigationCapabilities.For(NavigationMovementClass.Tracked);
        int open = 0, blocked = 0;
        for (float x = 1.5f; x < 256; x += 5)
            for (float z = 1.5f; z < 256; z += 5)
            {
                preview.Update([tank], world, 1, new(x, 0, z), new MoveShape(0), FormationTemplate.Compact);
                Assert.True(grid.TryWorldToCell(new(x, 0, z), out NavigationCellCoordinate cell));
                bool expected = grid.IsTraversable(cell, capabilities);
                Assert.Equal(expected, Assert.Single(preview.Slots).Reachable);
                if (expected) open++; else blocked++;
            }
        Assert.True(open > 200 && blocked > 200);

        preview.Update([tank], world, 1, new(-20, 0, 40), new MoveShape(0), FormationTemplate.Compact);
        Assert.False(Assert.Single(preview.Slots).Reachable);
        Assert.Contains("1 OF 1", preview.Hint, StringComparison.Ordinal);
        var draw = new DebugDraw { Enabled = true };
        preview.Draw(draw);
        Assert.Equal(6, draw.Lines.Length);
        Assert.True(preview.Update([tank], world, 1, null, default, FormationTemplate.Compact));
        Assert.False(preview.Update([tank], world, 1, null, default, FormationTemplate.Compact));
    }

    [Theory]
    [InlineData(-1, 0, 1, 0)]
    [InlineData(1, 0, -1, 0)]
    [InlineData(0, 1, 0, 1)]
    public void DragSetsTheMiddleTheWidthAndTheFrontOfALine(float x, float z, float forwardZ, float forwardX)
    {
        (Vector3 target, MoveShape shape) = MoveOrderPreview.FromDrag(new(100, 0, 100), new(100 + x * 30, 0, 100 + z * 30), 4, reverse: false);

        Assert.Equal(new Vector3(100 + x * 15, 0, 100 + z * 15), target);
        Assert.Equal(30, shape.WidthMeters, 3);
        Vector3 forward = MoveShape.Forward(shape.HeadingRadians!.Value);
        Assert.Equal(forwardZ, forward.Z, 3);
        Assert.Equal(forwardX, forward.X, 3);
    }

    [Fact]
    public void RightButtonGivesTheOrderOnRelease()
    {
        var hand = new Hand(units: 1);
        hand.Press(800, 450);
        Assert.False(hand.Controller.TryTakeMovementRequest(out _));
        hand.Release(806, 455);
        Assert.True(hand.Controller.TryTakeMovementRequest(out MovementOrderRequest plain));
        Assert.Null(plain.Shape);

        hand.Press(800, 450);
        hand.Move(900, 450);
        Assert.True(hand.Controller.IsMoveDragging);
        hand.Release(900, 450);
        Assert.False(hand.Controller.IsMoveDragging);
        Assert.True(hand.Controller.TryTakeMovementRequest(out MovementOrderRequest faced));
        Assert.Equal(plain.WorldTarget, faced.WorldTarget);
        Assert.Equal(0, faced.Shape!.Value.WidthMeters);
        Assert.Equal(MathF.Atan2(hand.Camera.GroundRight.X, hand.Camera.GroundRight.Z), faced.Shape.Value.HeadingRadians!.Value, 2);

        hand.Press(800, 450);
        hand.Release(800, 450, reverse: true);
        Assert.True(hand.Controller.TryTakeMovementRequest(out MovementOrderRequest reverse));
        Assert.Equal(new MoveShape(Reverse: true), reverse.Shape);
    }

    [Fact]
    public void GroupDragDrawsALineAndLeftClickTakesItBack()
    {
        var hand = new Hand(units: 3);
        hand.Press(700, 450);
        hand.Move(900, 450);
        hand.Release(900, 450);
        Assert.True(hand.Controller.TryTakeMovementRequest(out MovementOrderRequest line));
        // The front points away from the camera, which looks along +Z.
        Assert.Equal(0, line.Shape!.Value.HeadingRadians!.Value, 2);
        Assert.InRange(line.Shape.Value.WidthMeters, 5, 100);
        Assert.Equal(0, line.WorldTarget.X, 1);

        hand.Press(700, 450);
        hand.Move(900, 450);
        hand.Left(900, 450);
        hand.Release(900, 450);
        Assert.False(hand.Controller.TryTakeMovementRequest(out _));
        Assert.Equal(3, hand.Controller.Selection.Count);

        hand.Input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.LeftControl));
        hand.Press(700, 450);
        hand.Release(900, 450);
        Assert.True(hand.Controller.TryTakeMovementRequest(out MovementOrderRequest patrol));
        Assert.True(patrol.Patrol);
        Assert.Null(patrol.Shape);
    }

    [Fact]
    public void ReverseKeyKeepsSavedBindings()
    {
        Assert.Equal(PlatformKey.X, GameplayBindingRegistry.Default.Key(GameplayAction.ReverseMove));
        var saved = new GameplayBindingRegistry(new GameplayBindings().With(GameplayAction.Stop, PlatformKey.X));
        Assert.Equal(PlatformKey.X, saved.Key(GameplayAction.Stop));
        Assert.Equal(PlatformKey.Unknown, saved.Key(GameplayAction.ReverseMove));
    }

    private static float Flat(Vector3 value) => new Vector2(value.X, value.Z).Length();

    private static EntityId AddUnit(SimulationCoordinator simulation, UnitId id, Vector3 position)
    {
        UnitDefinition definition = Units[id];
        EntityId entity = simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(entity, new WorldTransform(position, Quaternion.Identity, definition.VisualScale));
        simulation.Entities.AddComponent(entity, new ControllableEntity(Player, ControllableEntityCategory.Unit));
        simulation.Entities.AddComponent(entity, new UnitIdentity(id, definition.Faction));
        simulation.Entities.AddComponent(entity, definition.Movement);
        simulation.Entities.AddComponent(entity, GroundMovementState.Stationary());
        simulation.Entities.AddComponent(entity, new NavigationAgent(definition.MovementClass));
        return entity;
    }

    private static RenderInstance Instance(EntityId entity, UnitId unit, Vector3 position) =>
        new(entity, new(position, Quaternion.Identity, Units[unit].VisualScale), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, entity.Index, new(Player, ControllableEntityCategory.Unit),
            UnitFeature: new(unit, UnitPresentationDamageState.Intact));

    private static RenderWorld World(RenderInstance[] instances)
    {
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), instances.Length, instances));
        var world = new RenderWorld();
        Assert.True(world.Update(buffer));
        return world;
    }

    private static TerrainWorld Terrain(Func<float, float, float> height)
    {
        var settings = new WorldGridSettings { ChunkSizeMeters = 32, HeightSamplesPerSide = 9 };
        var chunks = from cx in Enumerable.Range(0, 8) from cz in Enumerable.Range(0, 8)
                     select new TerrainChunk(new(cx, cz), new TerrainHeightfield(9, 32,
                         [.. from z in Enumerable.Range(0, 9) from x in Enumerable.Range(0, 9) select height(cx * 32 + x * 4, cz * 32 + z * 4)]));
        return new TerrainWorld(settings, chunks);
    }

    /// <summary>Moves a pointer over flat ground with selected tanks.</summary>
    private sealed class Hand
    {
        public RtsCamera Camera { get; } = new(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = Vector3.Zero, InitialDistance = 100 });
        private readonly RenderWorld _world;
        private readonly FlatGround _ground = new();

        public Hand(int units)
        {
            EntityId[] entities = [.. Enumerable.Range(1, units).Select(index => new EntityId((uint)index, 1))];
            _world = World([.. entities.Select(entity => Instance(entity, UnitIds.MainBattleTank, new(entity.Index * 9, 0, 60)))]);
            Controller.Selection.Replace(entities);
        }

        public InputState Input { get; } = new();
        public RtsSelectionController Controller { get; } = new(new SelectionFilter(Player, ControllableEntityCategory.Unit));

        public void Press(int x, int y) => Send(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Right, x, y));
        public void Left(int x, int y) => Send(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, x, y));
        public void Move(int x, int y) => Send(PlatformInputEvent.PointerMoved(x, y));
        public void Release(int x, int y, bool reverse = false) =>
            Send(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Right, x, y), reverse);

        private void Send(PlatformInputEvent input, bool reverse = false)
        {
            Input.BeginFrame();
            Input.Apply(input);
            Controller.Update(Input, Camera, _world, _ground, 1600, 900, 1, reverse: reverse);
        }
    }

    private sealed class FlatGround : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => new(new(-10_000, -100, -10_000), new(10_000, 100, 10_000));
        public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = 0; return true; }
        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
    }
}
