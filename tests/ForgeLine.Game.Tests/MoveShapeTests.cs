using System.Numerics;
using System.Text.Json.Nodes;
using ForgeLine.Core;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Game.DirectorateContent;

namespace ForgeLine.Game.Tests;

public sealed class MoveShapeTests
{
    private const float AngleTolerance = MathF.PI / 90;
    private const float GroupDistance = 2.1f;
    private static readonly PlayerId LocalPlayer = new(1);
    private static readonly UnitDefinitionCatalog Units = CreateUnitCatalog();

    [Theory]
    [InlineData(1, -MathF.PI / 2)]
    [InlineData(1, 3)]
    [InlineData(3, MathF.PI / 2)]
    [InlineData(4, MathF.PI)]
    public void SingleUnitStopsWithTheOrderedFacing(int unitId, float heading)
    {
        var match = new Field();
        EntityId unit = match.Add(UnitOf(unitId), new(60, 0, 60));
        Vector3 target = new(110, 0, 90);

        match.Order([unit], target, new MoveShape(heading));
        match.RunUntilIdle();

        AssertPose(match, unit, target, heading, match.Movement(unit).StopRadius + .02f);
    }

    [Theory]
    [InlineData(5, 40)]
    [InlineData(9, 24)]
    [InlineData(6, 0.5f)]
    public void GroupTakesUpTheDrawnLineAndFacesTheSameWay(int count, float width)
    {
        var match = new Field();
        EntityId[] units = match.AddBlock(UnitIds.MainBattleTank, count, new(50, 0, 50));
        Vector3 target = new(150, 0, 170);
        const float heading = -.6f;

        match.Order(units, target, new MoveShape(heading, width));
        match.RunUntilIdle();

        float spacing = FormationLayout.Spacing(match.Movement(units[0]).Radius);
        var slots = new Vector2[count];
        FormationLayout.GenerateDrawnLine(slots, spacing, FormationLayout.Spacing(3.6f), width);
        List<Vector3> expected = [.. slots.Select(slot => FormationLayout.ToWorld(slot, target, MoveShape.Forward(heading)))];
        foreach (EntityId unit in units)
        {
            Vector3 position = match.Position(unit);
            int nearest = Enumerable.Range(0, expected.Count).MinBy(index => Distance(expected[index], position));
            AssertPose(match, unit, expected[nearest], heading, GroupDistance);
            expected.RemoveAt(nearest);
        }
        Assert.Empty(expected);
        Assert.Equal(0, match.Entities.GetComponentCount<MovementGroupOrder>());
    }

    [Theory]
    [InlineData(5, 40, 5, 10)]
    [InlineData(9, 24, 4, 8)]
    [InlineData(6, 0.5f, 1, 6.3f)]
    [InlineData(3, 400, 3, 25.2f)]
    public void DrawnWidthSetsTheFrontRankAndItsGaps(int count, float width, int files, float gap)
    {
        var slots = new Vector2[count];
        FormationLayout.GenerateDrawnLine(slots, 6.3f, 8.7f, width);

        Assert.Equal(files, slots.Count(slot => slot.Y == 0));
        Assert.Equal(count, slots.Distinct().Count());
        if (files > 1) Assert.Equal(gap, slots[1].X - slots[0].X, 3);
        Assert.Equal(0, slots.Where(slot => slot.Y == 0).Average(slot => slot.X), 3);
    }

    [Fact]
    public void LostAndDetachedUnitsDoNotShiftTheLine()
    {
        var match = new Field();
        EntityId[] tanks = match.AddBlock(UnitIds.MainBattleTank, 4, new(50, 0, 50));
        Vector3 target = new(150, 0, 150);
        match.Order(tanks, target, new MoveShape(0, 54));
        for (int tick = 0; tick < 20; tick++) match.Tick();
        Vector3[] places = [.. tanks.Select(tank => match.Entities.GetComponent<FormationPlace>(tank).Position)];
        Assert.Equal([123, 141, 159, 177], places.Select(place => (int)MathF.Round(place.X)).Order());

        match.Entities.DestroyEntity(tanks[0]);
        GroundMovementState state = match.Entities.GetComponent<GroundMovementState>(tanks[1]);
        match.Entities.SetComponent(tanks[1], state with { Status = GroundMovementStatus.Stuck });
        match.Tick();
        Assert.False(match.Entities.HasComponent<MovementGroupMember>(tanks[1]));
        match.RunUntilIdle();

        for (int index = 1; index < tanks.Length; index++) AssertPose(match, tanks[index], places[index], 0, GroupDistance);
    }

    [Fact]
    public void LineAssignmentKeepsTheOrderAlongTheFront()
    {
        Vector3[] positions = [new(30, 0, 0), new(10, 0, 5), new(20, 0, -40), new(0, 0, 0), new(5, 0, -40)];

        // Two ranks of three and two places. The numbers below are places in this order.
        Assert.Equal([2, 1, 4, 0, 3], FormationLayout.Assign(positions,
            [new(-9, 0), new(0, 0), new(9, 0), new(-4.5f, -8), new(4.5f, -8)], Vector3.UnitZ));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(35)]
    [InlineData(-40)]
    public void ReversingTankKeepsItsFrontArmorTowardTheOriginalDirection(float degreesOffTheRear)
    {
        var match = new Field();
        const float heading = .7f;
        EntityId tank = match.Add(UnitIds.MainBattleTank, new(128, 0, 128), heading);
        Vector3 target = match.Position(tank) - MoveShape.Forward(heading + degreesOffTheRear * MathF.PI / 180) * 60;

        match.Order([tank], target, new MoveShape(Reverse: true));
        float worst = 0, fastest = 0;
        match.RunUntilIdle(() =>
        {
            worst = MathF.Max(worst, MathF.Abs(GroundMovementState.NormalizeAngle(match.Heading(tank) - heading)));
            fastest = MathF.Max(fastest, match.Entities.GetComponent<GroundMovementState>(tank).Velocity.Length());
        });

        Assert.InRange(worst, 0, ReverseMovement.MaximumHullTurnRadians + .001f);
        Assert.InRange(fastest, 1, match.Movement(tank).MaximumSpeed * ReverseMovement.SpeedFactor + .01f);
        AssertPose(match, tank, target, heading, match.Movement(tank).StopRadius + .02f);
        Assert.False(match.Entities.HasComponent<ReverseMovement>(tank));
    }

    [Fact]
    public void ReverseEndsAtTheMaximumDistance()
    {
        var match = new Field();
        EntityId tank = match.Add(UnitIds.MainBattleTank, new(128, 0, 200));

        match.Order([tank], new(128, 0, 20), new MoveShape(Reverse: true));
        match.RunUntilIdle();

        AssertPose(match, tank, new(128, 0, 200 - ReverseMovement.MaximumDistanceMeters), 0, 1.3f);
    }

    [Fact]
    public void ReversingLineStaysTogetherAndTakesUpTheDrawnFacing()
    {
        var match = new Field();
        EntityId[] tanks = match.AddBlock(UnitIds.MainBattleTank, 4, new(110, 0, 160));

        match.Order(tanks, new(120, 0, 100), new MoveShape(.3f, 30, Reverse: true));
        float worst = 0;
        match.RunUntilIdle(() => worst = MathF.Max(worst, tanks.Max(tank => MathF.Abs(match.Heading(tank)))));

        Assert.InRange(worst, 0, ReverseMovement.MaximumHullTurnRadians + .001f);
        Assert.All(tanks, tank => Assert.Equal(.3f, match.Heading(tank), AngleTolerance));
        Assert.All(tanks, tank => Assert.InRange(match.Position(tank).Z, 90, 112));
    }

    [Theory]
    [InlineData(4, 0, 60)]  // The target is ahead.
    [InlineData(4, 60, 0)]  // The target is beside the tank.
    [InlineData(1, 0, -60)] // Infantry turns instead.
    public void UnitsThatCannotReverseDriveNormally(int unitId, float x, float z)
    {
        var match = new Field();
        EntityId unit = match.Add(UnitOf(unitId), new(128, 0, 128));
        Vector3 target = new(128 + x, 0, 128 + z);

        match.Order([unit], target, new MoveShape(Reverse: true));
        match.Tick();
        Assert.False(match.Entities.HasComponent<ReverseMovement>(unit));
        match.RunUntilIdle();

        AssertPose(match, unit, target, MathF.Atan2(x, z), match.Movement(unit).StopRadius + .02f);
    }

    [Fact]
    public void LaterOrderForgetsFacingAndReverse()
    {
        var match = new Field();
        EntityId tank = match.Add(UnitIds.MainBattleTank, new(128, 0, 128));
        match.Order([tank], new(128, 0, 80), new MoveShape(1.2f, Reverse: true));
        for (int tick = 0; tick < 20; tick++) match.Tick();
        Assert.True(match.Entities.HasComponent<ReverseMovement>(tank));

        match.Order([tank], new(128, 0, 60), null);
        match.RunUntilIdle();
        AssertPose(match, tank, new(128, 0, 60), MathF.PI, 1.3f, angle: .2f);

        match.Order([tank], new(180, 0, 60), new MoveShape(0));
        match.Tick();
        match.Simulation.SubmitCommand(new StopMovementCommand(LocalPlayer, [tank], match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
        match.Tick();
        Assert.False(match.Entities.HasComponent<ArrivalFacing>(tank));
    }

    [Theory]
    [InlineData(float.NaN, 0)]
    [InlineData(0f, -1)]
    [InlineData(0f, 401)]
    [InlineData(null, 20)]
    public void InvalidShapesAreRejected(float? heading, float width) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new MoveEntitiesCommand(LocalPlayer, [new EntityId(1, 1)], Vector3.Zero,
            SimulationTick.Zero, shape: new MoveShape(heading, width)));

    [Fact]
    public void QueuedLineAndReverseSurviveSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 476);
        MatchComposition basis = settings.Composition;
        var tanks = new EntityId[3];
        Vector3 position = default;
        MatchComposition composition = basis with
        {
            Key = "move-shape-recovery",
            CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
            {
                SkirmishStartingBase result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
                if (start.Player != LocalPlayer) return result;
                position = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position;
                for (int index = 0; index < tanks.Length; index++)
                    tanks[index] = factory.Create(content.Units[UnitIds.MainBattleTank], position + new Vector3(index * 8, 0, 70), start.Player);
                return result;
            }
        };
        settings = settings with { Composition = composition,
            Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) };
        using MatchRuntime original = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        Vector3 middle = position + new Vector3(8, 0, 70);
        Vector3 line = middle + new Vector3(0, 0, 40);
        Submit(new MoveEntitiesCommand(LocalPlayer, tanks, line, original.Simulation.CurrentTick, shape: new MoveShape(1, 24)));
        original.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        Verify();
        Submit(Queue(line, new MoveShape(.5f, 24), QueuedOrderEdit.Replace));
        Submit(Queue(line - MoveShape.Forward(.5f) * 50, new MoveShape(.5f, 24, Reverse: true), QueuedOrderEdit.Append));
        original.Simulation.AdvanceOneTick();
        QueuedUnitOrder[] entries = [.. tanks.Select(tank => original.Simulation.Entities.GetComponent<QueuedUnitOrders>(tank).Entries[0])];
        Assert.Equal(3, entries.Select(entry => entry.Destination).Distinct().Count());
        Assert.All(entries, entry => Assert.Equal(.5f, entry.Shape!.Value.HeadingRadians));
        Verify();
        bool reversed = false;
        for (int tick = 0; tick < 1200 && tanks.Any(original.Simulation.Entities.HasComponent<QueuedUnitOrders>); tick++)
        {
            original.Simulation.AdvanceOneTick();
            if (reversed || !original.Simulation.Entities.HasComponent<ReverseMovement>(tanks[0])) continue;
            reversed = true;
            // The first leg ended with its facing before the second one started.
            Assert.Equal(.5f, original.Simulation.Entities.GetComponent<GroundMovementState>(tanks[0]).HeadingRadians, AngleTolerance);
            Verify();
        }
        Assert.True(reversed);
        Assert.DoesNotContain(tanks, original.Simulation.Entities.HasComponent<QueuedUnitOrders>);

        void Submit(ISimulationCommand command) => original.Simulation.SubmitCommand(command, original.Simulation.CurrentTick.Next());
        QueuedOrdersCommand Queue(Vector3 target, MoveShape shape, QueuedOrderEdit edit) => new(LocalPlayer, tanks,
            new(QueuedOrderKind.Move, target, EntityId.Invalid, FormationTemplate.Compact, original.Simulation.CurrentTick, shape),
            edit, patrol: false, original.Simulation.CurrentTick, original.Intelligence);
        void Verify()
        {
            MatchSaveData save = MatchPersistenceService.CaptureSave(original);
            MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
            using MatchRuntime restored = MatchPersistenceService.Restore(MatchPersistenceSerializer.DeserializeSave(
                MatchPersistenceSerializer.SerializeSave(save)), Resolve);
            using MatchRuntime playback = MatchPersistenceService.PlayReplay(MatchPersistenceSerializer.DeserializeReplay(
                MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(original))), Resolve);
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(playback).ComputeSha256());
        }
    }

    [Fact]
    public void OlderPayloadsLoadWithoutShapesAndRejectThem()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 477) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) };
        using MatchRuntime match = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        EntityId unit = match.GetBase(LocalPlayer).StartingUnits[0];
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(LocalPlayer, [unit], new(32, 0, 32), SimulationTick.Zero), new SimulationTick(1));
        match.Simulation.AdvanceOneTick();
        MatchSaveData plain = MatchPersistenceService.CaptureSave(match) with { SchemaVersion = 12 };
        Assert.DoesNotContain("Shape", JsonNode.Parse(MatchPersistenceSerializer.SerializeSave(plain))!["Payload"]!.GetValue<string>(), StringComparison.Ordinal);
        using (MatchPersistenceService.Restore(plain)) { }

        match.Simulation.SubmitCommand(new MoveEntitiesCommand(LocalPlayer, [unit], new(32, 0, 32), SimulationTick.Zero, shape: new MoveShape(1)), new SimulationTick(2));
        match.Simulation.AdvanceOneTick();
        MatchSaveData shaped = MatchPersistenceService.CaptureSave(match);
        using (MatchPersistenceService.Restore(shaped)) { }
        Assert.Equal(MatchPersistenceFailureReason.CorruptDocument, Assert.Throws<MatchPersistenceException>(() =>
            MatchPersistenceService.Restore(shaped with { SchemaVersion = 12 })).Reason);
    }

    private static UnitId UnitOf(int id) => id switch
    { 1 => UnitIds.RifleSquad, 3 => UnitIds.ScoutVehicle, _ => UnitIds.MainBattleTank };

    private static void AssertPose(Field match, EntityId unit, Vector3 position, float heading, float distance, float angle = AngleTolerance)
    {
        Assert.InRange(Distance(position, match.Position(unit)), 0, distance);
        Assert.InRange(MathF.Abs(GroundMovementState.NormalizeAngle(match.Heading(unit) - heading)), 0, angle);
    }

    private static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>Open ground with the real movement data of the units.</summary>
    private sealed class Field
    {
        public Field()
        {
            var grid = new WorldGridSettings { ChunkSizeMeters = 32, HeightSamplesPerSide = 9 };
            var chunks = from x in Enumerable.Range(0, 8) from z in Enumerable.Range(0, 8)
                         select new TerrainChunk(new(x, z), new TerrainHeightfield(9, 32, new float[81]));
            var terrain = new TerrainWorld(grid, chunks);
            var pathfinder = new HierarchicalPathfinder(NavigationWorld.Build(terrain,
                gridSettings: new() { CellSizeMeters = 4 }, sectorSettings: new() { SectorSizeCells = 4 }));
            var spatial = new SpatialGridIndex(new SpatialGridSettings());
            Simulation.RegisterSystem(new FormationMovementSystem(pathfinder));
            Simulation.RegisterSystem(new HierarchicalNavigationSystem(pathfinder));
            Simulation.RegisterSystem(new SpatialIndexSystem(new SpatialIndexSynchronizer(spatial)));
            Simulation.RegisterSystem(new GroundMovementSystem(terrain, spatial));
        }

        public SimulationCoordinator Simulation { get; } = new(ticksPerSecond: 20);
        public ForgeLine.Ecs.EntityRegistry Entities => Simulation.Entities;

        public EntityId Add(UnitId id, Vector3 position, float heading = 0)
        {
            UnitDefinition definition = Units[id];
            EntityId entity = Entities.CreateEntity();
            Entities.AddComponent(entity, new WorldTransform(position + Vector3.UnitY * definition.Movement.HeightOffset,
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading), definition.VisualScale));
            Entities.AddComponent(entity, new ControllableEntity(LocalPlayer, ControllableEntityCategory.Unit));
            Entities.AddComponent(entity, new UnitIdentity(id, definition.Faction));
            Entities.AddComponent(entity, definition.Movement);
            Entities.AddComponent(entity, GroundMovementState.Stationary(heading));
            Entities.AddComponent(entity, new NavigationAgent(definition.MovementClass));
            Entities.AddComponent(entity, new SpatialPresence(definition.VisualScale * .5f, new SpatialEntryMetadata(
                LocalPlayer.Value, (ulong)ControllableEntityCategory.Unit, SpatialMobility.Mobile)));
            return entity;
        }

        public EntityId[] AddBlock(UnitId id, int count, Vector3 corner) =>
            [.. Enumerable.Range(0, count).Select(index => Add(id, corner + new Vector3(index % 3 * 9, 0, index / 3 * 9)))];

        public void Order(EntityId[] units, Vector3 target, MoveShape? shape) => Simulation.SubmitCommand(
            new MoveEntitiesCommand(LocalPlayer, units, target, Simulation.CurrentTick, shape: shape), Simulation.CurrentTick.Next());

        public void Tick() => Simulation.AdvanceOneTick();

        public void RunUntilIdle(Action? observe = null)
        {
            for (int tick = 0; tick < 2400; tick++)
            {
                Tick();
                observe?.Invoke();
                if (tick > 5 && Entities.GetComponentCount<MovementOrder>() + Entities.GetComponentCount<MovementGroupMember>() +
                    Entities.GetComponentCount<ArrivalFacing>() + Entities.GetComponentCount<NavigationPendingPath>() +
                    Entities.GetComponentCount<NavigationRouteState>() == 0) return;
            }
            var left = new List<string>();
            foreach (EntityId unit in Entities.Query<GroundMovementState, WorldTransform>())
                left.Add($"{Position(unit)} {Entities.GetComponent<GroundMovementState>(unit).Status} -> {(Entities.TryGetComponent(unit, out MovementOrder order) ? order.WorldTarget : null)}");
            Assert.Fail("The units did not finish the order:\n" + string.Join('\n', left));
        }

        public GroundMovement Movement(EntityId unit) => Entities.GetComponent<GroundMovement>(unit);
        public Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        public float Heading(EntityId unit) => Entities.GetComponent<GroundMovementState>(unit).HeadingRadians;
    }
}
