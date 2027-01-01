using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>The lessons about transport, air defence, drones and aircraft, finished with the orders of a player.</summary>
public sealed partial class PracticeScenarioTests
{
    private static readonly Vector3 Area = new(1020, 0, 1536);

    [Fact]
    public void ASquadRidesToTheTargetGetsOutAndAttacks()
    {
        using MatchRuntime match = Create(PracticeLessons.TransportKey);
        EntityId truck = Unit(match, 1, UnitIds.TroopTruck), squad = Unit(match, 1, UnitIds.AssaultSquad), target = Unit(match, 2, UnitIds.RifleSquad);
        // Driving there alone is not enough.
        Order(match, [squad], default, new MoveShape { Transport = TransportOrder.Board, Vehicle = truck });
        Until(match, () => Goal(match, 0));
        Order(match, [truck], Area - new Vector3(110, 0, 0));
        Until(match, () => Goal(match, 1));
        Assert.False(Goal(match, 2));
        Order(match, [truck], Area - new Vector3(90, 0, 0), new MoveShape { Transport = TransportOrder.Unload });
        Until(match, () => Goal(match, 2));
        Send(match, PlayerTacticalActionCommand.Attack(Player, [squad], target, match.Simulation.CurrentTick, match.Intelligence, match.Services.Weapons, match.Services.ArtilleryWeapons));
        Until(match, () => Snapshot(match).Status == PracticeStatus.Complete);
        CheckCompletedRecovery(match);
    }

    [Fact]
    public void ADroneFindsTheHelicopterTheJammerStopsTheOtherDroneAndAirDefenceHits()
    {
        using MatchRuntime match = Create(PracticeLessons.AirDefenceKey);
        EntityId team = Unit(match, 1, UnitIds.ReconTeam), jammer = Unit(match, 1, UnitIds.JammingVehicle);
        EntityId[] guns = [Unit(match, 1, UnitIds.FlakTank), Unit(match, 1, UnitIds.AirDefenceTeam)];
        Order(match, [team], Area, new MoveShape { Drone = DroneOrderKind.Watch });
        Until(match, () => Goal(match, 0) && Goal(match, 1));
        Order(match, [jammer], Area - new Vector3(120, 0, 0));
        Until(match, () => Flat(match, jammer, Area) < 135);
        Assert.False(Goal(match, 2));
        Send(match, new SwitchJammerCommand(Player, [jammer], true, match.Simulation.CurrentTick));
        Until(match, () => Goal(match, 2));
        Assert.False(Goal(match, 3));
        Order(match, guns, Area - new Vector3(60, 0, 0));
        Until(match, () => Snapshot(match).Status == PracticeStatus.Complete);
        CheckCompletedRecovery(match);
    }

    [Fact]
    public void TheGunshipAttacksLandsOnThePadAndTheAircraftFliesItsStrike()
    {
        using MatchRuntime match = Create(PracticeLessons.FlightKey);
        EntityId ship = Unit(match, 1, UnitIds.Gunship), aircraft = Unit(match, 1, UnitIds.GroundAttackAircraft);
        Order(match, [ship], Area - new Vector3(260, 0, 0));
        Until(match, () => Goal(match, 0));
        EntityId tank = Unit(match, 2, UnitIds.AssaultTank);
        Order(match, [ship], Area - new Vector3(180, 0, 0));
        Until(match, () => match.Intelligence.IsEntityCurrentlyIdentified(new(1), tank));
        Send(match, PlayerTacticalActionCommand.Attack(Player, [ship], tank, match.Simulation.CurrentTick, match.Intelligence, match.Services.Weapons, match.Services.ArtilleryWeapons));
        Until(match, () => Goal(match, 1));
        Assert.False(Goal(match, 2));
        Send(match, PlayerLogisticsActionCommand.RequestResupply(Player, ship, match.Simulation.CurrentTick));
        Until(match, () => Goal(match, 2));
        Order(match, [aircraft], Area, new MoveShape { Flight = FlightOrderKind.Strike });
        Until(match, () => Snapshot(match).Status == PracticeStatus.Complete);
        CheckCompletedRecovery(match);
    }

    [Theory]
    [InlineData(PracticeLessons.TransportKey, 5u)]
    [InlineData(PracticeLessons.FlightKey, 0u)]
    public void WithoutItsUnitsALessonFailsAndNothingCompletesOnItsOwn(string key, uint minutes)
    {
        using MatchRuntime match = Create(key);
        Step(match, (int)minutes * 60 * FixedTickClock.DefaultTicksPerSecond + 1);
        Assert.Equal(PracticeStatus.Active, Snapshot(match).Status);
        Assert.All(Snapshot(match).CompletedAtTicks, static tick => Assert.Null(tick));
        match.Simulation.Entities.DestroyEntity(Unit(match, 1, key == PracticeLessons.FlightKey ? UnitIds.Gunship : UnitIds.TroopTruck));
        Step(match);
        Assert.Equal(PracticeStatus.Failed, Snapshot(match).Status);
    }

    private static EntityId Unit(MatchRuntime match, uint player, UnitId unit) =>
        match.GetBase(new(player)).StartingUnits.Last(entity => match.Simulation.Entities.IsAlive(entity) && match.Simulation.Entities.GetComponent<UnitIdentity>(entity).UnitId == unit);

    private static bool Goal(MatchRuntime match, int index) => Snapshot(match).CompletedAtTicks[index].HasValue;

    private static float Flat(MatchRuntime match, EntityId unit, Vector3 place) =>
        Vector3.Distance(match.Simulation.Entities.GetComponent<WorldTransform>(unit).Position with { Y = 0 }, place with { Y = 0 });

    private static void Order(MatchRuntime match, EntityId[] units, Vector3 place, MoveShape shape = default) =>
        Send(match, new MoveEntitiesCommand(Player, units, place, match.Simulation.CurrentTick, shape: shape));

    private static void Send(MatchRuntime match, ISimulationCommand command) => match.Simulation.SubmitCommand(command, match.Simulation.CurrentTick.Next());
}
