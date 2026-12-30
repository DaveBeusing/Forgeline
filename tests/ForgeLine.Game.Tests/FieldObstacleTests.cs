using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class FieldObstacleTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AVehicleDrivesAroundTankTrapsAndInfantryWalksThroughThem(bool tank)
    {
        using var field = new FortificationTests.Field();
        double steel = field.Steel;
        foreach (int offset in new[] { -32, -16, 0, 16 }) field.Build(BuildingIds.TankTraps, field.Center + new Vector3(offset, 0, 0));
        Assert.Equal(steel - 120, field.Steel);
        Assert.False(field.CanCross(0));
        Assert.False(field.CanCross(0, NavigationMovementClass.Tracked));
        Assert.True(field.CanCross(0, NavigationMovementClass.Infantry));

        Vector3 start = field.Center + new Vector3(-8, 0, -24), goal = field.Center + new Vector3(-8, 0, 24);
        EntityId unit = tank ? field.Unit(UnitIds.MainBattleTank, start, Blue) : field.Place(Blue, start);
        Move(field, Blue, unit, goal);
        float detour = 0;
        for (int step = 0; step < 80 && Flat(field.Position(unit) - goal).Length() > 3; step++)
        {
            field.Run(10);
            detour = MathF.Max(detour, MathF.Abs(field.Position(unit).X - start.X));
        }
        Assert.InRange(Flat(field.Position(unit) - goal).Length(), 0, 3);
        if (tank) Assert.True(detour > 20, $"{detour}"); else Assert.True(detour < 6, $"{detour}");
    }

    [Fact]
    public void WireSlowsInfantryDownAndTracksFlattenIt()
    {
        using var field = new FortificationTests.Field();
        foreach (int offset in new[] { -32, -16, 16, 32 }) field.Build(BuildingIds.BarbedWire, field.Center + new Vector3(offset, 0, 0));
        EntityId wire = field.Build(BuildingIds.BarbedWire, field.Center);
        Assert.True(field.CanCross(0, NavigationMovementClass.Infantry));
        EntityId squad = field.Place(Blue, field.Center + new Vector3(0, 0, -12));
        Move(field, Blue, squad, field.Center + new Vector3(0, 0, 16));
        AxisAlignedBounds bounds = field.Entities.GetComponent<SpatialPresence>(wire).CreateEntry(wire, field.Entities.GetComponent<WorldTransform>(wire)).Bounds;
        float inside = 0, outside = 0;
        for (int tick = 0; tick < 300; tick++)
        {
            Vector3 before = field.Position(squad);
            field.Run(1);
            float step = Flat(field.Position(squad) - before).Length();
            if (MathF.Abs(before.Z - bounds.Center.Z) < 1.5f && MathF.Abs(before.X - bounds.Center.X) < 7) inside = MathF.Max(inside, step);
            else outside = MathF.Max(outside, step);
        }
        Assert.InRange(inside / outside, .25f, .35f);
        Assert.InRange(Flat(field.Position(squad) - field.Center).Length(), 13, 19);
        Assert.True(field.Entities.IsAlive(wire));

        EntityId tank = field.Unit(UnitIds.MainBattleTank, field.Center + new Vector3(0, 0, -24), Red);
        Quiet(field, tank);
        Move(field, Red, tank, field.Center + new Vector3(0, 0, 12));
        field.Run(200);
        Assert.False(field.Entities.IsAlive(wire));
    }

    [Fact]
    public void ALongWayThroughWireIsAvoidedAndAShortOneIsNot()
    {
        using var field = new FortificationTests.Field();
        field.Build(BuildingIds.BarbedWire, field.Center);
        NavigationGrid grid = field.Match.Services.Navigation.World.Grid;
        Assert.True(grid.TryWorldToCell(field.Center + new Vector3(0, 0, -8), out NavigationCellCoordinate near));
        Assert.True(grid.TryWorldToCell(field.Center + new Vector3(0, 0, 8), out NavigationCellCoordinate far));
        Assert.Equal(NavigationGrid.WireDetourMeters / grid.Settings.CellSizeMeters, grid.CrossingCost(near, far, NavigationCapabilities.For(NavigationMovementClass.Infantry)));
        Assert.Equal(0, grid.CrossingCost(near, far, NavigationCapabilities.For(NavigationMovementClass.Tracked)));
        Assert.Equal(0, grid.CrossingCost(near, near with { X = near.X + 1 }, NavigationCapabilities.For(NavigationMovementClass.Infantry)));
    }

    [Fact]
    public void MinesHitTheFirstEnemyAndOnlyWhoeverCameCloseKnowsThem()
    {
        using var field = new FortificationTests.Field();
        EntityId mines = field.Build(BuildingIds.Minefield, field.Center);
        // The own tank knows the lanes.
        Move(field, Blue, field.Guard, field.Center + new Vector3(0, 0, 40));
        field.Run(250);
        Assert.Equal(Minefield.MinesPerSegment, field.Entities.GetComponent<Minefield>(mines).Remaining);

        EntityId tank = field.Unit(UnitIds.MainBattleTank, field.Center + new Vector3(0, 0, -40), Red);
        Quiet(field, tank);
        field.Run(30);
        Assert.True(Minefield.IsHiddenFrom(field.Entities, mines, Red));
        Assert.False(field.Match.Intelligence.IsEntityCurrentlyDetected(new FactionId((uint)Red.Value), mines));
        // Building there gives nothing away.
        Assert.NotEqual(BuildingPlacementFailureReason.Obstructed, Place(field, Red).Failure);

        double health = field.Entities.GetComponent<HealthState>(tank).Current;
        Move(field, Red, tank, field.Center + new Vector3(0, 0, 24));
        field.Run(150);
        Assert.Equal(health - Minefield.VehicleDamage, field.Entities.GetComponent<HealthState>(tank).Current);
        Assert.Equal(Minefield.MinesPerSegment - 1, field.Entities.GetComponent<Minefield>(mines).Remaining);
        Assert.False(Minefield.IsHiddenFrom(field.Entities, mines, Red));
        Assert.True(field.Match.Intelligence.IsEntityCurrentlyIdentified(new FactionId((uint)Red.Value), mines));
        Assert.Equal(BuildingPlacementFailureReason.Obstructed, Place(field, Red).Failure);
    }

    [Theory]
    [InlineData(false, 11, 24)]
    [InlineData(true, 36, 48)]
    public void EngineersSeeMinesFromFartherAway(bool engineer, float near, float far)
    {
        using var field = new FortificationTests.Field();
        EntityId mines = field.Build(BuildingIds.Minefield, field.Center);
        UnitId kind = engineer ? UnitIds.CombatEngineer : UnitIds.RifleSquad;
        EntityId unit = field.Unit(kind, field.Center + new Vector3(0, 0, far), Red);
        Quiet(field, unit);
        field.Run(20);
        Assert.True(Minefield.IsHiddenFrom(field.Entities, mines, Red));
        WorldTransform pose = field.Entities.GetComponent<WorldTransform>(unit);
        field.Entities.SetComponent(unit, pose with { Position = field.Ground(field.Center + new Vector3(0, 0, near)) + new Vector3(0, .9f, 0) });
        field.Run(20);
        Assert.False(Minefield.IsHiddenFrom(field.Entities, mines, Red));
    }

    [Fact]
    public void AnEngineerClearsOneSegmentAfterTheOther()
    {
        using var field = new FortificationTests.Field();
        EntityId[] line = [field.Build(BuildingIds.Minefield, field.Center + new Vector3(-16, 0, 0)), field.Build(BuildingIds.Minefield, field.Center), field.Build(BuildingIds.BarbedWire, field.Center + new Vector3(16, 0, 0))];
        EntityId engineer = field.Unit(UnitIds.CombatEngineer, field.Center + new Vector3(-16, 0, -30), Red), squad = field.Unit(UnitIds.RifleSquad, field.Center + new Vector3(-24, 0, -36), Red);
        Quiet(field, engineer);
        Quiet(field, squad);
        field.Run(20);
        field.Submit(new MoveEntitiesCommand(Red, [engineer, squad], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Clear = line[0] }));
        field.Run(2);
        Assert.True(field.Entities.HasComponent<ClearObstacleOrder>(engineer));
        Assert.False(field.Entities.HasComponent<ClearObstacleOrder>(squad));
        double health = field.Entities.GetComponent<HealthState>(engineer).Current;
        int first = Until(line[0]);
        Assert.InRange(first, (int)ObstacleClearing.MineTicks, 300);
        Assert.True(field.Entities.IsAlive(line[1]));
        Until(line[1]);
        Until(line[2]);
        field.Run(2);
        Assert.False(field.Entities.HasComponent<ClearObstacleOrder>(engineer));
        Assert.Equal(health, field.Entities.GetComponent<HealthState>(engineer).Current);

        int Until(EntityId segment)
        {
            int ticks = 0;
            for (; field.Entities.IsAlive(segment); ticks += 5)
            {
                Assert.True(ticks < 500);
                field.Run(5);
            }
            return ticks;
        }
    }

    [Fact]
    public void AnyOtherOrderEndsTheClearing()
    {
        using var field = new FortificationTests.Field();
        EntityId wire = field.Build(BuildingIds.BarbedWire, field.Center);
        EntityId engineer = field.Unit(UnitIds.CombatEngineer, field.Center + new Vector3(0, 0, -30), Red);
        Quiet(field, engineer);
        field.Submit(new MoveEntitiesCommand(Red, [engineer], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Clear = wire }));
        field.Run(20);
        Move(field, Red, engineer, field.Center + new Vector3(0, 0, -40));
        field.Run(300);
        Assert.False(field.Entities.HasComponent<ClearObstacleOrder>(engineer));
        Assert.True(field.Entities.IsAlive(wire));
        Assert.InRange(Flat(field.Position(engineer) - field.Center).Length(), 36, 44);
    }

    [Fact]
    public void AShellRemovesWireAndMinesButLeavesTankTraps()
    {
        using var field = new FortificationTests.Field();
        EntityId wire = field.Build(BuildingIds.BarbedWire, field.Center + new Vector3(-16, 0, 0)), mines = field.Build(BuildingIds.Minefield, field.Center), traps = field.Build(BuildingIds.TankTraps, field.Center + new Vector3(16, 0, 0));
        ArtilleryWeaponDefinition howitzer = field.Match.Services.ArtilleryWeapons.Definitions.OrderByDescending(weapon => weapon.Damage.Amount).First();
        foreach (EntityId target in new[] { wire, mines, traps })
            field.Match.Services.CombatRuntime.QueueDamage(field.Guard, target, EntityId.Invalid, howitzer.Id, field.Position(target), -Vector3.UnitY, howitzer.Damage);
        field.Run(3);
        Assert.False(field.Entities.IsAlive(wire));
        Assert.False(field.Entities.IsAlive(mines));
        Assert.True(field.Entities.IsAlive(traps));
        Assert.Null(field.Match.Services.Navigation.World.Grid.Wire);
    }

    [Fact]
    public void TheRouteWarningCountsOnlyWhomTheObstacleStops()
    {
        using var field = new FortificationTests.Field();
        field.Place(Blue, field.Center + new Vector3(0, 0, 20));
        field.Unit(UnitIds.MainBattleTank, field.Center + new Vector3(0, 0, 14), Blue);
        field.Run(1);
        foreach ((Vector3 from, Vector3 to) in new[] { (new Vector3(-24, 0, 8), new Vector3(-24, 0, 24)), (new Vector3(24, 0, 8), new Vector3(24, 0, 24)), (new Vector3(-16, 0, 32), new Vector3(16, 0, 32)) })
            foreach (BuildingPlacementPreview segment in field.Preview(BuildingIds.TankTraps, field.Center + from, field.Center + to))
                field.Build(BuildingIds.TankTraps, segment.GroundPosition, segment.Orientation);
        Vector3 left = field.Center + new Vector3(-16, 0, 0), right = field.Center + new Vector3(16, 0, 0);
        // The squad walks between the traps.
        Assert.Equal(1, field.Impact(field.Preview(BuildingIds.TankTraps, left, right), BuildingIds.TankTraps).EnclosedUnits);
        Assert.Equal(1, field.Impact(field.Preview(BuildingIds.BarrierWall, left, right), BuildingIds.BarrierWall).EnclosedUnits);
        Assert.False(field.Impact(field.Preview(BuildingIds.BarbedWire, left, right), BuildingIds.BarbedWire).HasWarning);
        Assert.False(field.Impact(field.Preview(BuildingIds.Minefield, left, right), BuildingIds.Minefield).HasWarning);
    }

    private static BuildingPlacementResult Place(FortificationTests.Field field, PlayerId player) =>
        field.Match.Services.BuildingPlacement.Evaluate(field.Entities, player, BuildingIds.BarrierWall,
            ConstructionGrid.Snap(field.Center, field.Match.Services.BuildingDefinitions[BuildingIds.BarrierWall], BuildingOrientation.North), BuildingOrientation.North, playerGrid: true);

    private static void Move(FortificationTests.Field field, PlayerId player, EntityId unit, Vector3 goal) =>
        field.Submit(new MoveEntitiesCommand(player, [unit], goal, field.Match.Simulation.CurrentTick));

    // Nobody shoots, so that only the obstacles do damage.
    private static void Quiet(FortificationTests.Field field, EntityId unit) => field.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
