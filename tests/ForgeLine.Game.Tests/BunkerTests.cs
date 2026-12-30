using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class BunkerTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void OneSquadEntersThroughTheDoorBehind()
    {
        using var field = new FortificationTests.Field();
        EntityId bunker = field.Build(BuildingIds.Bunker, field.Center);
        EntityId first = field.Unit(UnitIds.RifleSquad, field.Center + new Vector3(0, 0, -20), Blue), second = field.Unit(UnitIds.RifleSquad, field.Center + new Vector3(8, 0, -30), Blue);
        Enter(field, bunker, first, second);
        field.Run(500);
        EntityId inside = Assert.Single(new[] { first, second }, field.Entities.HasComponent<Garrison>);
        EntityId outside = inside == first ? second : first;
        // Whoever finds no place stays at the door, on the side away from the slits.
        Assert.True(field.Position(outside).Z < field.Center.Z - 2, field.Position(outside).ToString());
        Assert.True(GarrisonRules.CanAim(field.Entities, inside, field.Center + new Vector3(50, 0, 20)));
        Assert.False(GarrisonRules.CanAim(field.Entities, inside, field.Center + new Vector3(50, 0, -5)));
        Assert.True(GarrisonRules.CanAim(field.Entities, outside, field.Center + new Vector3(50, 0, -5)));
    }

    [Theory]
    [InlineData(BuildingOrientation.North, 0, 1, true)]
    [InlineData(BuildingOrientation.North, 0, -1, false)]
    [InlineData(BuildingOrientation.East, 1, 0, true)]
    [InlineData(BuildingOrientation.East, 0, 1, false)]
    public void TheSquadInsideOnlyFiresThroughItsSlits(BuildingOrientation orientation, float x, float z, bool fires)
    {
        using var field = new FortificationTests.Field();
        EntityId squad = Garrisoned(field, orientation, out _);
        field.Entities.DestroyEntity(field.Guard);
        EntityId enemy = field.Unit(UnitIds.RifleSquad, field.Center + new Vector3(x, 0, z) * 60, Red);
        field.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        field.Run(200);
        Assert.Equal(fires, !field.Entities.IsAlive(enemy) || field.Entities.GetComponent<HealthState>(enemy) is var health && health.Current < health.Maximum);
    }

    [Theory]
    [InlineData(60, 1, false)]
    [InlineData(-60, 1, true)]
    public void TheBunkerHoldsInFrontAndFallsFromBehind(float distance, int side, bool falls)
    {
        using var field = new FortificationTests.Field();
        EntityId squad = Garrisoned(field, BuildingOrientation.North, out EntityId bunker);
        field.Entities.DestroyEntity(field.Guard);
        EntityId[] attackers = [.. Enumerable.Range(0, 2).Select(i => field.Unit(UnitIds.RifleSquad, field.Center + new Vector3((i * 12 - 6) * side, 0, distance), Red))];
        field.Submit(new AttackMoveCommand(Red, attackers, field.Center + new Vector3(0, 0, MathF.Sign(distance) * 25), field.Match.Simulation.CurrentTick));
        field.Run(2400);
        Assert.Equal(!falls, field.Entities.IsAlive(squad));
        Assert.Equal(falls, attackers.Any(field.Entities.IsAlive));
        Assert.True(field.Entities.IsAlive(bunker));
    }

    [Fact]
    public void AnAntiTankTeamBreaksItOpen()
    {
        using var field = new FortificationTests.Field();
        EntityId squad = Garrisoned(field, BuildingOrientation.North, out EntityId bunker);
        field.Entities.DestroyEntity(field.Guard);
        EntityId team = field.Unit(UnitIds.AntiTankTeam, field.VisibleFrom(bunker, 150), Red);
        double before = field.Entities.GetComponent<HealthState>(squad).Current;
        field.Submit(new AttackCommand(Red, [team], bunker, field.Match.Simulation.CurrentTick));
        field.Run(2400);
        Assert.False(field.Entities.IsAlive(bunker));
        Assert.True(!field.Entities.IsAlive(squad) || field.Entities.GetComponent<HealthState>(squad).Current < before * .5);
    }

    private static EntityId Garrisoned(FortificationTests.Field field, BuildingOrientation orientation, out EntityId bunker)
    {
        bunker = field.Build(BuildingIds.Bunker, field.Center, orientation);
        Vector3 behind = Vector3.Transform(-Vector3.UnitZ, field.Entities.GetComponent<WorldTransform>(bunker).Rotation) * 9;
        EntityId squad = field.Unit(UnitIds.RifleSquad, field.Center + behind, Blue);
        Enter(field, bunker, squad);
        field.Run(200);
        Assert.True(field.Entities.HasComponent<Garrison>(squad));
        return squad;
    }

    private static void Enter(FortificationTests.Field field, EntityId bunker, params EntityId[] squads) =>
        field.Submit(new MoveEntitiesCommand(Blue, squads, field.Position(bunker), field.Match.Simulation.CurrentTick, shape: new() { Enter = GarrisonPlace.OfBuilding(bunker) }));
}
