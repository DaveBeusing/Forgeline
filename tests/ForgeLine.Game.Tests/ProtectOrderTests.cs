using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Game.DirectorateContent;

namespace ForgeLine.Game.Tests;

public sealed class ProtectOrderTests
{
    private static readonly PlayerId LocalPlayer = new(1);
    private static readonly UnitDefinitionCatalog Units = CreateUnitCatalog();

    [Theory]
    [InlineData(-40, "directorate.unit.scout_vehicle")]
    [InlineData(0, "directorate.unit.scout_vehicle")]
    [InlineData(40, "directorate.unit.scout_vehicle")]
    [InlineData(0, "directorate.unit.patrol_vehicle")]
    public void AProtectorKeepsUpWithAColumnOverTwoKilometersWithoutBlockingIt(float ahead, string protector)
    {
        Vector3 end = new(2160, 0, 64);
        int alone = Drive(null, out _, out _);
        int guarded = Drive(ahead, out float worst, out float last);

        Assert.InRange(guarded, 0, (int)(alone * 1.02f));
        Assert.InRange(worst, 0, 60);
        Assert.InRange(last, 8, 60);

        int Drive(float? place, out float lag, out float final)
        {
            var road = new Field();
            EntityId[] tanks = [.. Enumerable.Range(0, 8).Select(index => road.Add(UnitIds.MainBattleTank, new(130 - index * 12, 0, 64), MathF.PI / 2))];
            EntityId? guard = place is { } offset ? road.Add(Units.Definitions.First(unit => unit.Key == protector).Id, new(88 + offset, 0, 72), MathF.PI / 2) : null;
            road.Move(tanks, end, FormationTemplate.Column);
            road.Tick();
            if (guard is { } unit) road.Protect([unit], tanks[3]);
            lag = final = 0;
            int ticks = 0;
            // A large group shuffles for a while at its goal, so the arrival counts and not the end of the order.
            while (tanks.Any(tank => ProtectRules.HorizontalDistance(road.Position(tank), end) > 30))
            {
                road.Tick();
                Assert.True(++ticks < 6000);
                if (guard is null || ticks < 1000) continue;
                lag = MathF.Max(lag, road.Nearest(guard.Value, tanks));
            }

            for (int tick = 0; tick < 300; tick++) road.Tick();
            if (guard is not { } rest) return ticks;
            final = road.Nearest(rest, tanks);
            Vector3 parked = road.Position(rest);
            for (int tick = 0; tick < 100; tick++) road.Tick();
            Assert.InRange(ProtectRules.HorizontalDistance(parked, road.Position(rest)), 0, 3);
            Assert.True(road.Entities.HasComponent<ProtectOrder>(rest));
            return ticks;
        }
    }

    [Fact]
    public void ItFollowsTheNextOrderOfTheGroupAndTakesAnotherLeaderAfterALoss()
    {
        var field = new Field();
        EntityId[] tanks = [.. Enumerable.Range(0, 3).Select(index => field.Add(UnitIds.MainBattleTank, new(100, 0, 40 + index * 12)))];
        EntityId guard = field.Add(UnitIds.ScoutVehicle, new(60, 0, 60));
        EntityId stranger = field.Add(UnitIds.MainBattleTank, new(180, 0, 60));
        field.Protect([guard, tanks[0]], tanks[0]);
        field.Tick();
        ProtectOrder order = field.Entities.GetComponent<ProtectOrder>(guard);
        Assert.Equal(tanks[0], order.Company[0]);
        Assert.DoesNotContain(stranger, order.Company);
        Assert.False(field.Entities.HasComponent<ProtectOrder>(tanks[0]));

        field.Protect([guard], tanks[1]);
        field.Tick();
        Assert.Equal(3, field.Entities.GetComponent<ProtectOrder>(guard).Company.Count);
        Vector3 before = field.Position(guard);
        for (int tick = 0; tick < 100; tick++) field.Tick();
        Assert.InRange(Vector3.Distance(before, field.Position(guard)), 0, 1);

        field.Entities.DestroyEntity(tanks[1]);
        field.Move([tanks[0], tanks[2]], new(600, 0, 60), FormationTemplate.Compact);
        for (int tick = 0; tick < 1600; tick++) field.Tick();
        Assert.InRange(field.Nearest(guard, [tanks[0], tanks[2]]), 0, 50);

        field.Entities.DestroyEntity(tanks[0]);
        field.Entities.DestroyEntity(tanks[2]);
        field.Tick();
        Assert.False(field.Entities.HasComponent<ProtectOrder>(guard));
    }

    [Fact]
    public void AnyOtherOrderEndsIt()
    {
        var field = new Field();
        EntityId tank = field.Add(UnitIds.MainBattleTank, new(100, 0, 60)), guard = field.Add(UnitIds.ScoutVehicle, new(60, 0, 60));
        ISimulationCommand[] orders =
        [
            new MoveEntitiesCommand(LocalPlayer, [guard], new(300, 0, 60), default), new StopMovementCommand(LocalPlayer, [guard], default),
            new StopCombatCommand(LocalPlayer, [guard], default), new HoldPositionCommand(LocalPlayer, [guard], default),
            new AttackMoveCommand(LocalPlayer, [guard], new(300, 0, 60), default)
        ];
        foreach (ISimulationCommand order in orders)
        {
            field.Protect([guard], tank);
            field.Tick();
            Assert.True(field.Entities.HasComponent<ProtectOrder>(guard));
            field.Submit(order);
            field.Tick();
            Assert.False(field.Entities.HasComponent<ProtectOrder>(guard));
        }
    }

    [Fact]
    public void ItSurvivesSavingAndReplay()
    {
        using MatchRuntime match = EngagementPolicyTests.Create();
        var entities = match.Simulation.Entities;
        EntityId first = match.GetBase(LocalPlayer).StartingUnits.First(entities.HasComponent<FirePolicyState>);
        Assert.True(match.Services.UnitDefinitions.TryGet(UnitIds.ScoutVehicle, out UnitDefinition? scout));
        Vector3 place = entities.GetComponent<WorldTransform>(first).Position;
        EntityId[] others = [.. match.GetBase(LocalPlayer).StartingUnits.Where(unit => unit != first && entities.HasComponent<GroundMovement>(unit))];
        Assert.NotNull(scout);
        Submit(new MoveEntitiesCommand(LocalPlayer, [first], place, match.Simulation.CurrentTick, shape: new MoveShape { Protect = others[0] }));
        match.Simulation.RunTicks(5, TestContext.Current.CancellationToken);
        Assert.Contains(others[0], entities.GetComponent<ProtectOrder>(first).Company);
        Submit(new MoveEntitiesCommand(LocalPlayer, [others[0]], place + new Vector3(80, 0, 60), match.Simulation.CurrentTick));
        match.Simulation.RunTicks(60, TestContext.Current.CancellationToken);

        MatchSaveData save = MatchPersistenceService.CaptureSave(match);
        using MatchRuntime restored = MatchPersistenceService.Restore(MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(save)));
        using MatchRuntime replayed = MatchPersistenceService.PlayReplay(MatchPersistenceSerializer.DeserializeReplay(
            MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(match))));
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
        Assert.False(new MoveShape(1) { Protect = first }.IsValid);

        void Submit(ISimulationCommand command) => match.Simulation.SubmitCommand(command, match.Simulation.CurrentTick.Next());
    }

    /// <summary>A long strip of open ground with the real movement data of the units.</summary>
    private sealed class Field
    {
        public Field()
        {
            var grid = new WorldGridSettings { ChunkSizeMeters = 32, HeightSamplesPerSide = 9 };
            var chunks = from x in Enumerable.Range(0, 70) from z in Enumerable.Range(0, 4)
                         select new TerrainChunk(new(x, z), new TerrainHeightfield(9, 32, new float[81]));
            var terrain = new TerrainWorld(grid, chunks);
            var pathfinder = new HierarchicalPathfinder(NavigationWorld.Build(terrain,
                gridSettings: new() { CellSizeMeters = 4 }, sectorSettings: new() { SectorSizeCells = 4 }));
            var spatial = new SpatialGridIndex(new SpatialGridSettings());
            Simulation.RegisterSystem(new ProtectSystem());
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
            Entities.AddComponent(entity, new Combatant(new(1)));
            Entities.AddComponent(entity, new UnitIdentity(id, definition.Faction));
            Entities.AddComponent(entity, definition.Movement);
            Entities.AddComponent(entity, GroundMovementState.Stationary(heading));
            Entities.AddComponent(entity, new NavigationAgent(definition.MovementClass));
            Entities.AddComponent(entity, new SpatialPresence(definition.VisualScale * .5f, new SpatialEntryMetadata(
                LocalPlayer.Value, (ulong)ControllableEntityCategory.Unit, SpatialMobility.Mobile)));
            return entity;
        }

        public void Submit(ISimulationCommand command) => Simulation.SubmitCommand(command, Simulation.CurrentTick.Next());
        public void Move(EntityId[] units, Vector3 target, FormationTemplate formation) =>
            Submit(new MoveEntitiesCommand(LocalPlayer, units, target, Simulation.CurrentTick, formation));
        public void Protect(EntityId[] units, EntityId target) =>
            Submit(new MoveEntitiesCommand(LocalPlayer, units, default, Simulation.CurrentTick, shape: new MoveShape { Protect = target }));
        public void Tick() => Simulation.AdvanceOneTick();
        public Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        public float Nearest(EntityId unit, EntityId[] others) => others.Min(other => ProtectRules.HorizontalDistance(Position(unit), Position(other)));
    }
}
