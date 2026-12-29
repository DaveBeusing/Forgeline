using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class FortificationTests
{
    private static readonly PlayerId Blue = new(1);
    private static readonly PlayerId Red = new(2);

    [Fact]
    public void ALineFollowsTheLongerAxisAndEndsAtTheLimit()
    {
        BuildingDefinition wall = DirectorateContent.CreateBuildingCatalog()[BuildingIds.BarrierWall];

        FortificationLine point = FortificationLine.Between(wall, new(3, 0, 1), new(4, 0, 2), BuildingOrientation.East);
        Assert.Equal(new Vector3(0, 0, 8), Assert.Single(point.Segments));
        Assert.Equal(BuildingOrientation.East, point.Orientation);

        FortificationLine left = FortificationLine.Between(wall, new(3, 0, 1), new(-40, 0, 9), BuildingOrientation.East);
        Assert.Equal(BuildingOrientation.North, left.Orientation);
        Assert.Equal([new(8, 0, 0), new(-8, 0, 0), new(-24, 0, 0), new(-40, 0, 0)], left.Segments);

        FortificationLine longest = FortificationLine.Between(wall, Vector3.Zero, new(0, 0, 900), BuildingOrientation.North);
        Assert.Equal(Fortification.MaximumLineSegments, longest.Segments.Count);
        Assert.Equal(BuildingOrientation.East, longest.Orientation);
    }

    [Fact]
    public void ATrenchOnlyCostsTimeCoversInfantryAndLetsEveryonePass()
    {
        using var field = new Field();
        double steel = field.Steel;
        NavigationVersion before = field.Match.Services.Navigation.World.Version;
        EntityId trench = field.Build(BuildingIds.Trench, field.Center);

        Assert.Equal(steel, field.Steel);
        Assert.Equal(before, field.Match.Services.Navigation.World.Version);
        Assert.True(field.IsOpen(field.Center));
        Assert.Equal(Fortification.TrenchDamageMultiplier, field.Match.Services.Cover.ProtectionAt(field.Center).DamageMultiplier);
        Assert.Equal(1, field.Match.Services.Cover.ProtectionAt(field.Center + new Vector3(0, 0, 8)).DamageMultiplier);

        field.Entities.DestroyEntity(trench);
        field.Run(1);
        Assert.Equal(1, field.Match.Services.Cover.ProtectionAt(field.Center).DamageMultiplier);
    }

    [Fact]
    public void AnIdleSquadUnderFireRunsIntoATrench()
    {
        using var field = new Field();
        field.Build(BuildingIds.Trench, field.Center);
        EntityId squad = field.Place(Blue, field.Center + new Vector3(0, 0, -16));
        for (int tick = 0; tick < 200; tick++)
        {
            SimulationTick now = field.Match.Simulation.CurrentTick;
            field.Entities.SetComponent(squad, new SuppressionState(.05, SuppressionLevel.Normal, now, now) { FireDirection = Vector3.UnitZ });
            field.Run(1);
        }
        Assert.Equal(CoverReactionStatus.InCover, field.Entities.GetComponent<CoverReaction>(squad).Status);
        Assert.True(field.Match.Services.Cover.ProtectionAt(field.Position(squad)).DamageMultiplier < 1);
    }

    [Fact]
    public void AWallClosesOnlyItsOwnBorderAndAGapOfOneSegmentStaysOpen()
    {
        using var field = new Field();
        double steel = field.Steel;
        EntityId left = field.Build(BuildingIds.BarrierWall, field.Center + new Vector3(-16, 0, 0));
        field.Build(BuildingIds.BarrierWall, field.Center + new Vector3(16, 0, 0));

        Assert.Equal(steel - 40, field.Steel);
        Assert.False(field.CanCross(-16));
        Assert.True(field.CanCross(0));
        Assert.False(field.CanCross(16));
        // The ground on both sides stays usable, so that troops can stand behind the wall.
        Assert.True(field.IsOpen(field.Center + new Vector3(-16, 0, 4)));
        Assert.True(field.IsOpen(field.Center + new Vector3(-16, 0, -4)));

        // Demolition opens the way again and returns the usual share of the material.
        field.Submit(new DemolishBuildingsCommand(Blue, [left], field.Match.Simulation.CurrentTick));
        field.Run(3);
        Assert.True(field.CanCross(-16));
        Assert.Equal(steel - 32, field.Steel, 6);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATankDrivesAroundAWallAndInfantryStopsDirectlyBehindIt(bool tank)
    {
        using var field = new Field();
        foreach (int offset in new[] { -32, -16, 16, 32 }) field.Build(BuildingIds.BarrierWall, field.Center + new Vector3(offset, 0, 0));
        Vector3 start = field.Center + new Vector3(-16, 0, -24), goal = field.Center + new Vector3(-16, 0, 5);
        EntityId unit = tank ? field.Unit(UnitIds.MainBattleTank, start, Blue) : field.Place(Blue, start);
        field.Submit(new MoveEntitiesCommand(Blue, [unit], goal, field.Match.Simulation.CurrentTick));
        bool usedGap = false;
        for (int step = 0; step < 60; step++)
        {
            Vector3 before = field.Position(unit);
            field.Run(10);
            Vector3 after = field.Position(unit);
            if (before.Z < field.Center.Z == after.Z < field.Center.Z) continue;
            usedGap = MathF.Abs(after.X - field.Center.X) < 9;
        }
        Assert.True(usedGap);
        Assert.InRange(Flat(field.Position(unit) - goal).Length(), 0, 3);
    }

    [Fact]
    public void AClosedRingIsReportedBeforeItIsBuilt()
    {
        using var field = new Field();
        field.Place(Blue, field.Center + new Vector3(0, 0, 20));
        field.Run(1);
        // Three sides of a yard of 48 x 32 m around the squad.
        foreach ((Vector3 from, Vector3 to) in new[]
        {
            (new Vector3(-24, 0, 8), new Vector3(-24, 0, 24)), (new Vector3(24, 0, 8), new Vector3(24, 0, 24)),
            (new Vector3(-16, 0, 32), new Vector3(16, 0, 32))
        })
            foreach (BuildingPlacementPreview segment in field.Preview(BuildingIds.BarrierWall, field.Center + from, field.Center + to))
                field.Build(BuildingIds.BarrierWall, segment.GroundPosition, segment.Orientation);

        IReadOnlyList<BuildingPlacementPreview> gate = field.Preview(BuildingIds.BarrierWall, field.Center + new Vector3(-16, 0, 0), field.Center);
        Assert.Equal(2, gate.Count);
        Assert.False(field.Impact(gate, BuildingIds.BarrierWall).HasWarning);

        IReadOnlyList<BuildingPlacementPreview> closed = field.Preview(BuildingIds.BarrierWall, field.Center + new Vector3(-16, 0, 0), field.Center + new Vector3(16, 0, 0));
        Assert.All(closed, segment => Assert.True(segment.IsValid, segment.Failure.ToString()));
        Assert.Equal(1, field.Impact(closed, BuildingIds.BarrierWall).EnclosedUnits);
        // Units walk through trenches, so the same line of trenches needs no warning.
        Assert.False(field.Impact(field.Preview(BuildingIds.Trench, field.Center + new Vector3(-16, 0, 0), field.Center + new Vector3(16, 0, 0)), BuildingIds.Trench).HasWarning);
    }

    [Fact]
    public void AnAttackerFindsTheWallThatClosesItsWay()
    {
        using var field = new Field();
        Vector3 outside = field.Center + new Vector3(0, 0, 64);
        // A chamber of one cell. The tank beside it is needed to build there.
        EntityId crew = field.Unit(UnitIds.MainBattleTank, field.Center + new Vector3(30, 0, 8), Blue);
        field.Entities.SetComponent(crew, new FirePolicyState(FirePolicy.HoldFire));
        field.Run(1);
        EntityId north = field.Build(BuildingIds.BarrierWall, field.Center + new Vector3(0, 0, 16));
        EntityId east = field.Build(BuildingIds.BarrierWall, field.Center + new Vector3(8, 0, 8), BuildingOrientation.East);
        EntityId other = field.Build(BuildingIds.BarrierWall, field.Center + new Vector3(-8, 0, 8), BuildingOrientation.East);
        Vector3 inside = field.Center + new Vector3(0, 0, 8);
        Assert.False(Breach(Red, outside, inside).IsValid);

        EntityId south = field.Build(BuildingIds.BarrierWall, field.Center);
        EntityId obstacle = Breach(Red, inside, field.Center + new Vector3(0, 0, 400));
        Assert.Contains(obstacle, new[] { north, east, other, south });
        // Nobody shoots at its own walls.
        Assert.False(Breach(Blue, inside, field.Center + new Vector3(0, 0, 400)).IsValid);

        EntityId Breach(PlayerId player, Vector3 from, Vector3 to)
        {
            bool found = FortificationBreachPlanner.TryFind(field.Entities, field.Match.Services.Navigation.World.Grid, player, from, to,
                NavigationCapabilities.For(NavigationMovementClass.Tracked), out FortificationBreach breach);
            Assert.Equal(found, breach.Obstacle.IsValid);
            return breach.Obstacle;
        }
    }

    [Fact]
    public void AWallAcrossARoadIsReported()
    {
        using var field = new Field();
        var edge = field.Match.Logistics.GetEdges().First(edge => edge.Enabled);
        Assert.True(field.Match.Logistics.TryGetNode(edge.Source, out var source));
        Assert.True(field.Match.Logistics.TryGetNode(edge.Destination, out var destination));
        Vector3 middle = (source.WorldPosition + destination.WorldPosition) / 2;
        Assert.True(field.Impact(field.Preview(BuildingIds.BarrierWall, middle, middle), BuildingIds.BarrierWall).CutsRoad);
    }

    [Fact]
    public void AWeaponPositionFiresUntilItsAmmunitionIsGone()
    {
        using var field = new Field();
        EntityId position = field.Build(BuildingIds.WeaponPosition, field.Center);
        InventoryId ammunition = field.Entities.GetComponent<AmmunitionState>(position).InventoryId;
        Assert.Equal(40, field.Match.Inventories.GetQuantity(ammunition, ResourceIds.Ammunition));

        EntityId enemy = field.Place(Red, field.VisibleFrom(position, 40));
        double health = field.Entities.GetComponent<HealthState>(enemy).Current;
        field.Run(80);
        Assert.True(!field.Entities.IsAlive(enemy) || field.Entities.GetComponent<HealthState>(enemy).Current < health);
        double left = field.Match.Inventories.GetQuantity(ammunition, ResourceIds.Ammunition);
        Assert.InRange(left, 0, 39);

        // Demolition returns the rest of the magazine but not the ammunition that was fired.
        double stock = field.Stock(ResourceIds.Ammunition);
        field.Submit(new DemolishBuildingsCommand(Blue, [position], field.Match.Simulation.CurrentTick));
        field.Run(2);
        Assert.False(field.Match.Inventories.Contains(ammunition));
        Assert.InRange(field.Stock(ResourceIds.Ammunition), stock, stock + left);
    }

    [Fact]
    public void WallsDrawNoFireButFallToAnAttackOrder()
    {
        using var field = new Field();
        EntityId wall = field.Build(BuildingIds.BarrierWall, field.Center);
        field.Entities.DestroyEntity(field.Guard);
        EntityId tank = field.Unit(UnitIds.MainBattleTank, field.Center + new Vector3(0, 0, -60), Red);
        EntityId second = field.Unit(UnitIds.MainBattleTank, field.Center + new Vector3(14, 0, -60), Red);
        field.Run(60);
        Assert.False(field.Entities.GetComponent<WeaponState>(tank).Target.IsValid);
        // A group shares its targets, but it does not pick the wall either.
        field.Submit(new AttackMoveCommand(Red, [tank, second], field.Center + new Vector3(8, 0, -40), field.Match.Simulation.CurrentTick));
        field.Run(60);
        Assert.False(field.Entities.GetComponent<WeaponState>(tank).Target.IsValid);
        Assert.False(field.Entities.GetComponent<WeaponState>(second).Target.IsValid);

        field.Submit(new AttackCommand(Red, [tank], wall, field.Match.Simulation.CurrentTick));
        field.Run(400);
        Assert.False(field.Entities.IsAlive(wall));
        Assert.True(field.IsOpen(field.Center));
    }

    [Fact]
    public void TroopsCannotDigInOnGroundThatNoUnitCanEnter()
    {
        using var field = new Field();
        AxisAlignedBounds blocker = field.Match.Battlefield.StaticNavigationObstacles[0];
        Vector3 inside = field.Ground(new(blocker.Center.X, 0, 400)), outside = field.Ground(new(blocker.Minimum.X - 8, 0, 400));
        field.Entities.SetComponent(field.Guard, field.Entities.GetComponent<WorldTransform>(field.Guard) with { Position = outside });
        field.Run(1);
        Assert.Equal(BuildingPlacementFailureReason.Obstructed, field.Preview(BuildingIds.Trench, inside, inside)[0].Failure);
    }

    [Fact]
    public void OutsideTheBuildingAreasOnlyTroopsCanDigIn()
    {
        using var field = new Field();
        Assert.True(field.Preview(BuildingIds.Trench, field.Center, field.Center)[0].IsValid);
        field.Entities.SetComponent(field.Guard, field.Entities.GetComponent<WorldTransform>(field.Guard) with { Position = field.Position(field.Match.GetBase(Blue).CommandCore) + new Vector3(0, 0, 40) });
        field.Run(1);
        Assert.Equal(BuildingPlacementFailureReason.TroopsRequired, field.Preview(BuildingIds.Trench, field.Center, field.Center)[0].Failure);

        // Troops in an enemy base cannot fortify it.
        Vector3 enemy = field.Position(field.Match.GetBase(Red).CommandCore) + new Vector3(0, 0, 40);
        field.Entities.SetComponent(field.Guard, field.Entities.GetComponent<WorldTransform>(field.Guard) with { Position = enemy });
        field.Run(1);
        Assert.Equal(BuildingPlacementFailureReason.OutsideBuildableArea, field.Preview(BuildingIds.BarrierWall, enemy, enemy)[0].Failure);
    }

    [Fact]
    public void APlayerOwnsALimitedNumberOfSegments()
    {
        using var field = new Field();
        for (int index = 0; index < Fortification.MaximumPerPlayer - 1; index++)
        {
            EntityId segment = field.Entities.CreateEntity();
            field.Entities.AddComponent(segment, new Fortification(FortificationKind.Trench));
            field.Entities.AddComponent(segment, new ControllableEntity(Blue, ControllableEntityCategory.Building));
        }
        IReadOnlyList<BuildingPlacementPreview> line = field.Preview(BuildingIds.Trench, field.Center, field.Center + new Vector3(16, 0, 0));
        Assert.True(line[0].IsValid, line[0].Failure.ToString());
        Assert.All(line.Skip(1), segment => Assert.Equal(BuildingPlacementFailureReason.FortificationLimitReached, segment.Failure));
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);

    /// <summary>A real match with an open field that is far from both bases.</summary>
    internal sealed class Field : IDisposable
    {
        public Field()
        {
            Center = FindOpenGround();
            // Field defences need own troops nearby. This tank stands outside every drawn line.
            Guard = Unit(UnitIds.MainBattleTank, Center + new Vector3(-8, 0, -48), Blue);
            Entities.SetComponent(Guard, new FirePolicyState(FirePolicy.HoldFire));
            Run(1);
        }

        public MatchRuntime Match { get; } = EngagementPolicyTests.Create();
        public EntityRegistry Entities => Match.Simulation.Entities;
        public Vector3 Center { get; }
        public EntityId Guard { get; }
        public double Steel => Stock(ResourceIds.Steel);
        private EntityId Core => Match.GetBase(Blue).CommandCore;

        public double Stock(ResourceId resource) =>
            Match.Inventories.GetQuantity(Entities.GetComponent<InventoryStorage>(Core).InventoryId, resource);

        public EntityId Build(BuildingId building, Vector3 position, BuildingOrientation orientation = BuildingOrientation.North)
        {
            BuildingDefinition definition = Match.Services.BuildingDefinitions[building];
            position = ConstructionGrid.Snap(position, definition, orientation);
            Submit(new BuildCommand(Blue, building, position, orientation, Core, Match.Simulation.CurrentTick, playerGrid: true));
            Run(1);
            Assert.True(Match.Services.BuildingCommands.TryGetLastResult(Blue, out BuildCommandResult result));
            Assert.True(result.Accepted, $"{result.RejectionReason} {result.PlacementFailure}");
            // Most tests are not about the builders, so the site grows by itself like any other building.
            if (Entities.HasComponent<SiteCrew>(result.CreatedSite)) Entities.RemoveComponent<SiteCrew>(result.CreatedSite);
            Run((int)definition.ConstructionTicks + 2);
            Assert.True(Entities.HasComponent<CompletedBuilding>(result.CreatedSite));
            return result.CreatedSite;
        }

        public IReadOnlyList<BuildingPlacementPreview> Preview(BuildingId building, Vector3 start, Vector3 end) =>
            Match.Services.BuildingPlacement.CreateLinePreview(Entities, Blue, building, start, end, BuildingOrientation.North);

        public FortificationRouteImpact Impact(IReadOnlyList<BuildingPlacementPreview> line, BuildingId building) =>
            new FortificationRouteCheck().Evaluate(Entities, Blue, Core, Match.Services.Navigation.World.Grid, Match.Logistics, line,
                Match.Services.BuildingDefinitions[building]);

        public EntityId Place(PlayerId player, Vector3 position)
        {
            EntityId squad = Match.GetBase(player).StartingUnits.First(unit => Entities.HasComponent<SuppressionProfile>(unit));
            WorldTransform transform = Entities.GetComponent<WorldTransform>(squad);
            float height = transform.Position.Y - Ground(transform.Position).Y;
            Entities.SetComponent(squad, transform with { Position = Ground(position) + new Vector3(0, height, 0) });
            return squad;
        }

        public EntityId Unit(UnitId unit, Vector3 position, PlayerId player) =>
            new UnitFactory(Entities, Match.Inventories, Match.CargoTransport, Match.Terrain)
                .Create(Match.Services.UnitDefinitions[unit], Ground(position), player);

        /// <summary>A place around the entity with a free line of fire.</summary>
        public Vector3 VisibleFrom(EntityId entity, float distance)
        {
            var policy = new TerrainLineOfFirePolicy(Match.Terrain);
            for (int step = 0; step < 16; step++)
            {
                (float x, float z) = MathF.SinCos(step * MathF.PI / 8);
                Vector3 place = Ground(Position(entity) + new Vector3(x, 0, z) * distance) + new Vector3(0, .9f, 0);
                if (policy.HasLineOfFire(entity, Core, Position(entity), place)) return place;
            }
            throw new InvalidOperationException("No free line of fire.");
        }

        public bool IsOpen(Vector3 position)
        {
            NavigationGrid grid = Match.Services.Navigation.World.Grid;
            return grid.TryWorldToCell(position, out NavigationCellCoordinate cell) &&
                grid.IsTraversable(cell, NavigationCapabilities.For(NavigationMovementClass.Wheeled));
        }

        /// <summary>Whether the way across the line of the walls is open at this distance from the centre.</summary>
        public bool CanCross(float offset, NavigationMovementClass movement = NavigationMovementClass.Wheeled)
        {
            NavigationGrid grid = Match.Services.Navigation.World.Grid;
            Assert.True(grid.TryWorldToCell(Center + new Vector3(offset, 0, -8), out NavigationCellCoordinate near));
            Assert.True(grid.TryWorldToCell(Center + new Vector3(offset, 0, 8), out NavigationCellCoordinate far));
            return grid.CanCross(near, far, NavigationCapabilities.For(movement));
        }

        public Vector3 Position(EntityId entity) => Entities.GetComponent<WorldTransform>(entity).Position;
        public void Submit(ISimulationCommand command) => Match.Simulation.SubmitCommand(command, Match.Simulation.CurrentTick.Next());
        public void Run(int ticks) => Match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        public void Dispose() => Match.Dispose();

        public Vector3 Ground(Vector3 position)
        {
            Assert.True(Match.Terrain.TrySampleHeight(position.X, position.Z, out position.Y));
            return position;
        }

        private Vector3 FindOpenGround()
        {
            Vector3 home = Position(Core), enemy = Position(Match.GetBase(Red).CommandCore);
            for (float z = 208; z < 2800; z += 32)
                for (float x = 208; x < 2800; x += 32)
                {
                    var center = new Vector3(x + 8, 0, z);
                    if (Flat(center - home).Length() < 300 || Flat(center - enemy).Length() < 300) continue;
                    bool open = true;
                    for (int dz = -72; dz <= 72 && open; dz += 8)
                        for (int dx = -56; dx <= 56 && open; dx += 8)
                            open = IsOpen(center + new Vector3(dx, 0, dz)) &&
                                Match.Terrain.TrySampleNormal(center.X + dx, center.Z + dz, out Vector3 normal) && normal.Y > .995f &&
                                Match.Services.Cover.ProtectionAt(center + new Vector3(dx, 0, dz)).DamageMultiplier >= 1;
                    if (open) return Ground(center);
                }
            throw new InvalidOperationException("The map has no open field.");
        }
    }
}
