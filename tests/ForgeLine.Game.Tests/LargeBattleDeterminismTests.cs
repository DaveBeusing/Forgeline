using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Jobs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class LargeBattleDeterminismTests
{
    [Fact]
    public void ABattleEndsTheSameWithAnyNumberOfWorkers()
    {
        (string State, int Lost) alone = Fight(workers: 0);
        Assert.True(alone.Lost > 0, "The two sides must have fought.");
        Assert.Equal(alone, Fight(workers: 1));
        Assert.Equal(alone, Fight(workers: 4));
    }

    private static (string State, int Lost) Fight(int workers)
    {
        using JobScheduler? scheduler = workers == 0 ? null : new JobScheduler(new JobSchedulerOptions { WorkerCount = workers });
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 610);
        if (scheduler is not null) settings = settings with { Scheduler = scheduler, SchedulerOwnership = MatchSchedulerOwnership.Host };
        using MatchRuntime match = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        UnitDefinitionCatalog catalog = DirectorateContent.CreateUnitCatalog();
        NavigationGrid grid = match.Services.Navigation.World.Grid;
        float width = match.Battlefield.Metadata.WidthMeters, height = match.Battlefield.Metadata.HeightMeters;
        UnitId[] kinds = [UnitIds.RifleSquad, UnitIds.MainBattleTank, UnitIds.RifleSquad, UnitIds.ScoutVehicle, UnitIds.SupplyTruck];
        var units = new List<EntityId>();
        for (int side = 0; side < 2; side++)
        {
            var owner = new PlayerId((ulong)side + 1);
            for (int group = 0; group < 3; group++)
            {
                var members = new List<EntityId>();
                var center = new Vector3(width * .5f + (side == 0 ? -70 : 70), 0, height * (.3f + .2f * group));
                for (int slot = 0; members.Count < 20 && slot < 200; slot++)
                {
                    Vector3 place = center + new Vector3((slot / 8) * (side == 0 ? -8 : 8), 0, (slot % 8 - 4) * 8);
                    if (!grid.TryWorldToCell(place, out NavigationCellCoordinate cell) ||
                        !grid.IsTraversable(cell, NavigationCapabilities.For(NavigationMovementClass.Wheeled))) continue;
                    members.Add(match.UnitFactory.Create(catalog[kinds[members.Count % kinds.Length]], place, owner));
                }

                units.AddRange(members);
                match.Simulation.SubmitCommand(
                    new AttackMoveCommand(owner, members.ToArray(), new Vector3(width * .5f, 0, center.Z), SimulationTick.Zero),
                    new SimulationTick(1));
            }
        }

        match.Simulation.RunTicks(240, TestContext.Current.CancellationToken);
        return (MatchAuthoritativeSnapshot.Capture(match).ComputeSha256(), units.Count(unit => !match.Simulation.Entities.IsAlive(unit)));
    }

}
