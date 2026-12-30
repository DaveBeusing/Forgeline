using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class CloseCombatTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void SuppressedDefendersLoseClearlyMoreOftenAndTheEstimateIsRight()
    {
        double ready = Wins(2, 2, 1), suppressed = Wins(2, 2, CloseCombatRules.ReadinessOf(SuppressionLevel.Suppressed)), pinned = Wins(2, 2, CloseCombatRules.ReadinessOf(SuppressionLevel.Pinned));
        Assert.True(suppressed > ready + .25 && pinned >= suppressed, $"{ready} {suppressed} {pinned}");
        for (int attackers = 1; attackers <= 4; attackers++)
            for (int defenders = 1; defenders <= 4; defenders++)
                foreach (double readiness in (double[])[1, .6, .35])
                    Assert.InRange(CloseCombatRules.Estimate(Squads(attackers, 1), Squads(defenders, readiness), 6) - Wins(attackers, defenders, readiness), -.1, .1);
        // More squads are better, and one squad of equal strength is a risk.
        Assert.True(Wins(2, 1, 1) > .8 && Wins(1, 2, 1) < .2);
        Assert.InRange(Wins(1, 1, 1), .25, .6);
        Assert.Equal((0, 1), (CloseCombatRules.Estimate([], Squads(1, 1), 2), CloseCombatRules.Estimate(Squads(1, 1), [], 2)));

        static double Wins(int attackers, int defenders, double readiness)
        {
            int won = 0;
            for (ulong seed = 0; seed < 500; seed++)
                if (CloseCombatRules.Play(Squads(attackers, 1), Squads(defenders, readiness), 6, new SimulationRandom(seed * 7919 + 1))) won++;
            return won / 500d;
        }
    }

    [Fact]
    public void TheEstimateFitsRealFights()
    {
        using var town = new SolidObstacleTests.Town("house_row", 0, reach: 10);
        const int fights = 100;
        int room = town.Match.Services.Garrisons.TryDescribe(town.Entities, GarrisonPlace.OfHouse(0), out Stronghold home) ? home.Capacity : 0, won = 0;
        double estimate = CloseCombatRules.Estimate(Squads(1, 1), Squads(1, 1), room);
        Vector2 door = home.Door + home.Outward * 3 - new Vector2(town.Ground(default).X, town.Ground(default).Z);
        for (int fight = 0; fight < fights; fight++)
        {
            EntityId defender = Unit(town, Red, new(door.X, 0, door.Y));
            Send(defender, assault: false);
            town.Run(5);
            EntityId squad = Unit(town, Blue, new(door.X, 0, door.Y));
            Send(squad, assault: true);
            for (int tick = 0; tick < 800 && !(town.Entities.HasComponent<Garrison>(squad) && !town.Entities.HasComponent<CloseCombat>(squad)); tick++)
            {
                town.Run(1);
                if (!town.Entities.IsAlive(squad) || !town.Entities.HasComponent<GarrisonOrder>(squad) && !town.Entities.HasComponent<Garrison>(squad)) break;
            }
            if (town.Entities.IsAlive(squad) && town.Entities.HasComponent<Garrison>(squad)) won++;
            foreach (EntityId unit in (EntityId[])[squad, defender]) if (town.Entities.IsAlive(unit)) town.Entities.DestroyEntity(unit);
            town.Run(2);
        }
        Assert.True(Math.Abs(won / (double)fights - estimate) <= .1, $"{won} of {fights}, expected {estimate}");

        void Send(EntityId unit, bool assault) => town.Entities.AddComponent(unit, new GarrisonOrder(GarrisonPlace.OfHouse(0),
            town.Entities.GetComponent<ControllableEntity>(unit).Owner, town.Match.Simulation.CurrentTick, default, default) { Assault = assault });
    }

    [Theory]
    [InlineData(3, 1, true)]
    [InlineData(1, 3, false)]
    public void AnAssaultEndsWithOneSideInTheHouseAndTheOtherOneOutside(int attacking, int defending, bool wins)
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 0, reach: 10);
        EntityId[] defenders = [.. Enumerable.Range(0, defending).Select(i => Unit(town, Red, new(i * 4 - 4, 0, 30)))];
        Order(town, defenders, Red, assault: false);
        town.Run(400);
        Assert.All(defenders, squad => Assert.True(town.Entities.HasComponent<Garrison>(squad)));
        EntityId[] attackers = [.. Enumerable.Range(0, attacking).Select(i => Unit(town, Blue, new(i * 4 - 4, 0, 30)))];
        Order(town, attackers, Blue, assault: true);
        int first = 0, last = 0;
        for (int tick = 1; tick < 1600 && last == 0; tick++)
        {
            town.Run(1);
            bool fights = attackers.Concat(defenders).Any(unit => town.Entities.IsAlive(unit) && town.Entities.HasComponent<CloseCombat>(unit));
            if (fights && first == 0) first = tick;
            if (!fights && first > 0) last = tick;
        }
        Assert.InRange(last - first, 20, 30 * 20);
        EntityId[] losers = wins ? defenders : attackers, winners = wins ? attackers : defenders;
        Assert.All(losers, squad => Assert.False(town.Entities.IsAlive(squad) && town.Entities.HasComponent<Garrison>(squad)));
        Assert.Contains(winners, squad => town.Entities.IsAlive(squad) && town.Entities.HasComponent<Garrison>(squad));
        // Whoever gave up ran away through the door on the other side and can walk on.
        foreach (EntityId squad in losers.Where(town.Entities.IsAlive))
        {
            Assert.True(town.Match.Services.Navigation.World.Grid.IsOpenGround(town.Position(squad), NavigationCapabilities.For(NavigationMovementClass.Infantry)));
            Assert.InRange(town.Health(squad), 0, town.FullHealth(squad) * CloseCombatRules.BreakingPoint);
        }
        int slot = -1;
        foreach (int place in winners.Where(town.Entities.IsAlive).Where(squad => town.Entities.HasComponent<Garrison>(squad)).Select(squad => town.Entities.GetComponent<Garrison>(squad).Slot).Order())
        {
            Assert.InRange(place, slot + 1, 5);
            slot = place;
        }
    }

    [Fact]
    public void AnAssaultCanBeCalledOffUntilTheSquadIsInside()
    {
        using var town = new SolidObstacleTests.Town("house_row", 0, reach: 10);
        EntityId defender = Unit(town, Red, new(0, 0, 30));
        Order(town, [defender], Red, assault: false);
        town.Run(400);
        EntityId squad = Unit(town, Blue, new(0, 0, 30));
        Order(town, [squad], Blue, assault: true);
        for (int tick = 0; tick < 600 && !(town.Entities.TryGetComponent(squad, out GarrisonOrder order) && order.BreachAtTick != default); tick++) town.Run(1);
        Assert.NotEqual(default, town.Entities.GetComponent<GarrisonOrder>(squad).BreachAtTick);
        Move(town, squad, new(0, 0, 45));
        town.Run(60);
        Assert.False(town.Entities.HasComponent<Garrison>(squad) || town.Entities.HasComponent<GarrisonOrder>(squad) || town.Entities.HasComponent<CloseCombat>(defender));

        // Inside it is too late.
        Order(town, [squad], Blue, assault: true);
        for (int tick = 0; tick < 600 && !town.Entities.HasComponent<CloseCombat>(squad); tick++) town.Run(1);
        Move(town, squad, new(0, 0, 45));
        town.Run(3);
        Assert.True(town.Entities.HasComponent<CloseCombat>(squad) && town.Entities.HasComponent<CloseCombat>(defender));
    }

    [Fact]
    public void ALateSquadJoinsTheFightAndReadinessStaysAsItWas()
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 0, reach: 10);
        EntityId[] defenders = [Unit(town, Red, new(0, 0, 30)), Unit(town, Red, new(4, 0, 30))];
        Order(town, defenders, Red, assault: false);
        town.Run(400);
        EntityId first = Unit(town, Blue, new(0, 0, 25)), late = Unit(town, Blue, new(0, 0, 32));
        Order(town, [first], Blue, assault: true);
        Order(town, [late], Blue, assault: true);
        for (int tick = 0; tick < 1000 && !town.Entities.HasComponent<CloseCombat>(first); tick++) town.Run(1);
        CloseCombat fight = town.Entities.GetComponent<CloseCombat>(first);
        Assert.False(town.Entities.HasComponent<CloseCombat>(late));
        for (int tick = 0; tick < 300 && !town.Entities.HasComponent<CloseCombat>(late); tick++) town.Run(1);
        Assert.Equal(fight.StartedAtTick, town.Entities.GetComponent<CloseCombat>(late).StartedAtTick);
        Assert.All(defenders, squad => Assert.Equal(1, town.Entities.GetComponent<CloseCombat>(squad).Readiness));
    }

    [Fact]
    public void TheSquadTakesTheDoorThatTheDefendersDoNotFireOutOf()
    {
        using var town = new SolidObstacleTests.Town("house_row", 0, reach: 10);
        EntityId defender = Unit(town, Red, new(0, 0, 30));
        Order(town, [defender], Red, assault: false);
        town.Run(400);
        // Someone in front of the house keeps the defenders busy.
        EntityId bait = town.Unit(UnitIds.RifleSquad, Blue, new(0, 0, 30)), squad = Unit(town, Blue, new(40, 0, -20));
        town.Entities.SetComponent(defender, new FirePolicyState(FirePolicy.FireAtWill));
        town.Run(20);
        Assert.Equal(bait, town.Entities.GetComponent<WeaponState>(defender).Target);
        Order(town, [squad], Blue, assault: true);
        town.Run(3);
        Assert.Equal(1, town.Entities.GetComponent<GarrisonOrder>(squad).Side);
        Assert.True(town.Entities.GetComponent<GarrisonOrder>(squad).Door.Z < town.Ground(default).Z);
    }

    [Fact]
    public void AMatchContinuesTheSameAfterSavingDuringAnAssault()
    {
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026,
            composition: ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey)) with
            { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: match.Intelligence, weapons: match.Services.Weapons, artilleryWeapons: match.Services.ArtilleryWeapons);
        match.Simulation.RegisterTickObserver(gateway);
        EntityId[] Infantry(PlayerId player) => [.. match.GetBase(player).StartingUnits.Where(unit => GarrisonRules.CanEnter(match.Simulation.Entities, unit))];
        int house = match.Services.Garrisons.Houses.Where(index => match.Services.Garrisons.TryDescribe(match.Simulation.Entities, GarrisonPlace.OfHouse(index), out _))
            .MinBy(index => Math.Abs(match.Battlefield.Settlement.Objects[index].X - 1_300_000));
        SettlementObject item = match.Battlefield.Settlement.Objects[house];
        var target = new Vector3(item.X * .001f, item.Y * .001f, item.Z * .001f);
        foreach (PlayerId player in (PlayerId[])[Red, Blue])
        {
            // Without holding fire they would fight in front of the house.
            Assert.True(gateway.SubmitFirePolicy(player, Infantry(player), FirePolicy.HoldFire, match.Simulation.CurrentTick).Accepted);
            Assert.True(gateway.SubmitMovement(player, Infantry(player), target, match.Simulation.CurrentTick, FormationTemplate.Compact,
                shape: new MoveShape { Enter = GarrisonPlace.OfHouse(house), Assault = true }).Accepted);
        }
        int ticks = 0;
        while (ticks < 20_000 && !match.Simulation.Entities.Query<CloseCombat>(QueryIterationOrder.StableByEntityIndex).GetEnumerator().MoveNext())
        {
            match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
            ticks += 20;
        }
        Assert.True(ticks < 20_000, "Nobody met in the house.");
        match.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(match)));
        using MatchRuntime restored = MatchPersistenceService.Restore(save);
        match.Simulation.RunTicks(600, TestContext.Current.CancellationToken);
        restored.Simulation.RunTicks(600, TestContext.Current.CancellationToken);
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(match).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
    }

    private static CloseCombatant[] Squads(int count, double readiness) => [.. Enumerable.Repeat(new CloseCombatant(95, 95, 1, readiness), count)];

    private static EntityId Unit(SolidObstacleTests.Town town, PlayerId owner, Vector3 place)
    {
        EntityId squad = town.Unit(UnitIds.RifleSquad, owner, place);
        // Only the fight inside counts here.
        town.Entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
        return squad;
    }

    private static void Order(SolidObstacleTests.Town town, EntityId[] units, PlayerId owner, bool assault) => town.Match.Simulation.SubmitCommand(
        new MoveEntitiesCommand(owner, units, town.Ground(default), town.Match.Simulation.CurrentTick,
            shape: new MoveShape { Enter = GarrisonPlace.OfHouse(0), Assault = assault }), town.Match.Simulation.CurrentTick.Next());

    private static void Move(SolidObstacleTests.Town town, EntityId squad, Vector3 place) => town.Match.Simulation.SubmitCommand(
        new MoveEntitiesCommand(Blue, [squad], town.Ground(place), town.Match.Simulation.CurrentTick), town.Match.Simulation.CurrentTick.Next());
}
