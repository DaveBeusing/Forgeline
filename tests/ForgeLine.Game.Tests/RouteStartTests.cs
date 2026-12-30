using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class RouteStartTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    public void ATruckNeverDrivesBackToTheMiddleOfItsCell(int east, int south)
    {
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 610), TestContext.Current.CancellationToken);
        NavigationGrid grid = match.Services.Navigation.World.Grid;
        NavigationCapabilities wheels = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
        NavigationCellCoordinate cell = Enumerable.Range(0, grid.Width * grid.Height)
            .Select(index => new NavigationCellCoordinate(index % grid.Width, index / grid.Width))
            .First(from => from.X > 0 && from.Z > 0 && from.X + 5 < grid.Width && from.Z + 5 < grid.Height &&
                Enumerable.Range(0, 25).All(step => grid.IsTraversable(new(from.X + step % 5, from.Z + step / 5), wheels)));
        // The truck has already left the middle of its cell in the direction of its target.
        var direction = new Vector3(east, 0, south);
        Vector3 start = grid.GetCellCenter(cell) + direction * 6, target = grid.GetCellCenter(new(cell.X + 4 * east, cell.Z + 4 * south));
        var owner = new PlayerId(1);
        EntityId truck = match.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.CargoTruck], start, owner);
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(owner, [truck], target, SimulationTick.Zero), new SimulationTick(1));

        float reached = Vector3.Dot(start, direction);
        bool drove = false;
        for (int tick = 0; tick < 100; tick++)
        {
            match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
            Vector3 position = match.Simulation.Entities.GetComponent<WorldTransform>(truck).Position;
            Assert.True(Vector3.Dot(position, direction) >= reached - .5f, $"The truck went back at tick {tick}.");
            drove |= Vector3.Dot(position, direction) > reached + 10;
        }
        Assert.True(drove);
    }
}
