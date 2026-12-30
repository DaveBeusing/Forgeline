using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AssaultSquadTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly MatchContent Content = CentralDivideScenario.CreateContent();
    private static readonly UnitDefinition Assault = Content.Units[UnitIds.AssaultSquad], Rifles = Content.Units[UnitIds.RifleSquad];
    private static readonly ArtilleryWeaponDefinition Grenade = Content.Artillery.GetRequired(DirectorateContent.WeaponIds.HandGrenade);

    [Fact]
    public void ItCostsMoreThanARifleSquadAndNeedsResearch()
    {
        Assert.Equal(TechnologyCapabilityIds.MechanizedSystems, Assault.RequiredTechnologyCapability);
        Assert.InRange(Price(Assault) / Price(Rifles), 1.55, 1.65);
        Assert.Throws<InvalidOperationException>(() => (Assault with { Assault = Assault.Assault! with { Skill = 0 } }).Validate());
        Assert.Throws<InvalidOperationException>(() => (Content.Units[UnitIds.ScoutVehicle] with { Assault = Assault.Assault }).Validate());
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 5)]
    [InlineData(5, 8)]
    public void AtEqualCostItTakesAHouseThatRiflemenHoldAndRiflemenDoNot(int assault, int defenders)
    {
        // CloseCombatTests shows that these rules match the fights in a real house.
        double equal = Price(Assault) * assault / (Price(Rifles) * defenders);
        Assert.InRange(equal, .9, 1.1);
        int won = Wins(Assault, assault), rifles = Wins(Rifles, defenders);
        Assert.True(won >= 33 && rifles < 25, $"assault {won}, rifles {rifles} of 50");

        int Wins(UnitDefinition unit, int squads)
        {
            int wins = 0;
            for (ulong seed = 0; seed < 50; seed++)
                if (CloseCombatRules.Play(Squads(unit, squads), Squads(Rifles, defenders), 6, new SimulationRandom(seed * 7919 + 1))) wins++;
            return wins;
        }

        static CloseCombatant[] Squads(UnitDefinition unit, int count) => [.. Enumerable.Repeat(unit.Assault is { } kit
            ? new CloseCombatant(unit.MaximumHealth, unit.MaximumHealth, kit.Skill, 1) { Grenades = kit.StormDamage } : new(unit.MaximumHealth, unit.MaximumHealth, 1, 1), count)];
    }

    [Fact]
    public void AMatchUsesTheKitInAFightInsideAHouse()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        CloseCombatant squad = GarrisonSystem.DescribeFighter(town.Entities, town.Unit(UnitIds.AssaultSquad, Blue, new(-60, 0, 0))),
            rifles = GarrisonSystem.DescribeFighter(town.Entities, town.Unit(UnitIds.RifleSquad, Blue, new(-60, 0, 10)));
        Assert.Equal((Assault.Assault!.Skill, Assault.Assault.StormDamage), (squad.Skill, squad.Grenades));
        Assert.Equal((1, CloseCombatRules.GrenadeDamage), (rifles.Skill, rifles.Grenades));
    }

    [Fact]
    public void AGrenadeReachesASquadInATrenchAndTheNextOneFollowsAfterAPause()
    {
        using var field = new FortificationTests.Field();
        field.Build(BuildingIds.Trench, field.Center);
        EntityId enemy = field.Place(Blue, field.Center), squad = Squad(field, field.Center + new Vector3(0, 0, -24));
        field.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        List<(ulong Tick, double Damage)> hits = Hits(field, squad, enemy, 450);
        Assert.InRange(hits.Count, 2, 3);
        Assert.All(hits.Zip(hits.Skip(1)), pair => Assert.True(pair.Second.Tick - pair.First.Tick >= (ulong)Grenade.FireIntervalTicks - 30));
        // The trench takes nothing away.
        Assert.All(hits, hit => Assert.InRange(hit.Damage, Grenade.Damage.Amount * .6, Grenade.Damage.Amount));
    }

    [Fact]
    public void NobodyThrowsAtSquadsInTheOpenOrWhenToldToHoldFire()
    {
        using var field = new FortificationTests.Field();
        EntityId enemy = field.Place(Blue, field.Center + new Vector3(0, 0, 30)), squad = Squad(field, field.Center + new Vector3(0, 0, 6));
        field.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        Assert.Empty(Hits(field, squad, enemy, 100));
        field.Build(BuildingIds.Trench, field.Center);
        EntityId hidden = field.Place(Blue, field.Center), silent = Squad(field, field.Center + new Vector3(0, 0, -24));
        field.Entities.SetComponent(silent, new FirePolicyState(FirePolicy.HoldFire));
        field.Entities.RemoveComponent<AssaultKitState>(squad);
        Assert.Empty(Hits(field, silent, hidden, 100));
    }

    [Fact]
    public void AGrenadeNeverHitsOwnSquadsNotEvenThoseThatRunTowardTheEnemy()
    {
        // The rule itself: whoever stands just outside of the distance cannot reach the burst in time.
        for (float flight = Grenade.MinimumRangeMeters; flight <= Grenade.MaximumRangeMeters; flight++)
        {
            float distance = 0;
            while (GrenadeRules.CouldHit(Grenade, distance, flight)) distance += .1f;
            double time = Math.Ceiling(flight / Grenade.ProjectileSpeedMetersPerSecond * 20) / 20;
            Assert.True(distance - Grenade.DispersionRadiusMeters - time * Content.Units.Definitions.Where(static unit => unit.TargetClass == TargetClass.Infantry).Max(static unit => unit.Movement.MaximumSpeed) > Grenade.AreaRadiusMeters);
            // The thrower may run after its own grenade.
            if (flight >= 14) Assert.False(GrenadeRules.CouldHit(Grenade, flight, flight));
        }

        // Squads run past an enemy in a trench from all sides while others throw.
        using var field = new FortificationTests.Field();
        field.Build(BuildingIds.Trench, field.Center);
        EntityId enemy = field.Place(Blue, field.Center);
        field.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        field.Entities.SetComponent(enemy, new HealthState(90000, 90000));
        var random = new Random(693);
        EntityId[] squads = [.. Enumerable.Range(0, 6).Select(i => Squad(field, field.Center + new Vector3(MathF.Sin(i) * 26, 0, MathF.Cos(i) * 26)))];
        int bursts = 0, own = 0;
        for (int tick = 0; tick < 3000; tick++)
        {
            if (tick % 60 == 0)
                foreach (EntityId squad in squads)
                {
                    float angle = random.NextSingle() * MathF.Tau, away = random.NextSingle() * 28;
                    field.Submit(new MoveEntitiesCommand(Red, [squad], field.Center + new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * away, field.Match.Simulation.CurrentTick));
                }
            field.Run(1);
            foreach (CombatEvent item in field.Match.Services.CombatRuntime.Events)
            {
                if (item.Weapon != Grenade.Id) continue;
                if (item.Type == CombatEventType.Impact) bursts++;
                if (item.Type == CombatEventType.DamageApplied && squads.Contains(item.Target)) own++;
            }
        }
        Assert.True(bursts >= 5, $"{bursts}");
        Assert.Equal(0, own);
    }

    [Theory]
    [InlineData("wall")]
    [InlineData("bunker")]
    [InlineData("traps")]
    [InlineData("wire")]
    [InlineData("mines")]
    public void AChargeOpensAnObstacleFiveSecondsAfterTheSquadGotThere(string obstacle)
    {
        BuildingId building = obstacle switch
        {
            "wall" => BuildingIds.BarrierWall, "bunker" => BuildingIds.Bunker, "traps" => BuildingIds.TankTraps, "wire" => BuildingIds.BarbedWire, _ => BuildingIds.Minefield
        };
        using var field = new FortificationTests.Field();
        EntityId target = field.Build(building, field.Center), other = field.Build(building, field.Center + new Vector3(16, 0, 0));
        if (field.Entities.TryGetComponent(target, out Minefield mines)) field.Entities.SetComponent(target, mines.FoundBy(Red));
        EntityId squad = Squad(field, field.Center + new Vector3(0, 0, -30));
        field.Entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
        double before = Ammunition(field, squad);
        field.Submit(new MoveEntitiesCommand(Red, [squad], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Clear = target }));
        ulong began = 0;
        for (int tick = 0; tick < 700 && Stands(target); tick++)
        {
            field.Run(1);
            if (began == 0 && field.Entities.TryGetComponent(squad, out ClearObstacleOrder order) && order.Working) began = field.Match.Simulation.CurrentTick.Value;
        }
        Assert.False(Stands(target));
        Assert.InRange(field.Match.Simulation.CurrentTick.Value - began, Assault.Assault!.ChargeTicks - 2, Assault.Assault.ChargeTicks + 5);
        Assert.Equal(before - Assault.Assault.ChargeAmmunition, Ammunition(field, squad), 6);
        // One order, one charge.
        field.Run(200);
        Assert.True(Stands(other));
        Assert.False(field.Entities.HasComponent<ClearObstacleOrder>(squad));

        bool Stands(EntityId entity) => field.Entities.IsAlive(entity) && !(field.Entities.TryGetComponent(entity, out HealthState health) && health.IsDepleted);
    }

    [Fact]
    public void WithoutAmmunitionNothingHappensAndRiflemenCannotDoIt()
    {
        using var field = new FortificationTests.Field();
        EntityId wall = field.Build(BuildingIds.BarrierWall, field.Center), squad = Squad(field, field.Center + new Vector3(0, 0, -12)), rifles = field.Place(Red, field.Center + new Vector3(6, 0, -12));
        foreach (EntityId unit in (EntityId[])[squad, rifles]) field.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        InventoryId stock = field.Entities.GetComponent<AmmunitionState>(squad).InventoryId;
        field.Match.Inventories.Remove(stock, ResourceIds.Ammunition, Ammunition(field, squad));
        field.Submit(new MoveEntitiesCommand(Red, [squad, rifles], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Clear = wall }));
        field.Run(2);
        Assert.False(field.Entities.HasComponent<ClearObstacleOrder>(rifles));
        field.Run(300);
        Assert.Equal(800, field.Entities.GetComponent<HealthState>(wall).Current);
        Assert.False(field.Entities.HasComponent<ClearObstacleOrder>(squad));
    }

    [Fact]
    public void AcrossOpenGroundItLosesToRiflemenOfTheSameCost()
    {
        MatchComposition map = ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey);
        IReadOnlyList<DuelBattle> battles = UnitDuels.Attack(map, UnitIds.AssaultSquad, 3, UnitIds.RifleSquad, 5, DuelPlace.Open, 150, 20, TestContext.Current.CancellationToken);
        Assert.True(battles.Count(static battle => battle is { AttackerLeft: <= 0, DefenderLeft: > 0 }) >= 18,
            string.Join("; ", battles.Select(static battle => $"{battle.AttackerLeft:0.00}/{battle.DefenderLeft:0.00} {battle.Seconds:0}s")));
    }

    [Fact]
    public void ARunningChargeSurvivesASave()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7693);
        MatchComposition basis = settings.Composition;
        EntityId squad = default, engineer = default;
        Vector3 place = default;
        MatchComposition composition = basis with { Key = "assault-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 24);
            engineer = factory.Create(content.Units[UnitIds.CombatEngineer], place + new Vector3(0, 0, -8), Blue);
            squad = factory.Create(content.Units[UnitIds.AssaultSquad], place + new Vector3(0, 0, 14), Red);
            foreach (EntityId unit in result.StartingUnits.Append(engineer).Append(squad))
                if (entities.HasComponent<FirePolicyState>(unit)) entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        EntityRegistry entities = original.Simulation.Entities;
        Vector3 site = ConstructionGrid.Snap(place, original.Services.BuildingDefinitions[BuildingIds.BarrierWall], BuildingOrientation.North);
        Assert.True(gateway.SubmitBuild(Blue, BuildingIds.BarrierWall, site, BuildingOrientation.North, original.GetBase(Blue).CommandCore, original.Simulation.CurrentTick, playerGrid: true).Accepted);
        EntityId wall = default;
        for (int tick = 0; tick < 1500 && !wall.IsValid; tick++)
        {
            original.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
            foreach (EntityId entity in entities.Query<Fortification, CompletedBuilding>()) wall = entity;
        }
        Assert.True(wall.IsValid, "The wall was not finished.");
        Assert.True(gateway.SubmitMovement(Red, [squad], site, original.Simulation.CurrentTick, FormationTemplate.Compact, new() { Clear = wall }).Accepted);
        for (int tick = 0; tick < 300 && !(entities.TryGetComponent(squad, out ClearObstacleOrder order) && order.Working); tick++) original.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using MatchRuntime restored = MatchPersistenceService.Restore(save, Resolve);
        Assert.True(restored.Simulation.Entities.GetComponent<ClearObstacleOrder>(squad).Working);
        foreach (MatchRuntime match in (MatchRuntime[])[original, restored])
        {
            match.Simulation.RunTicks(50, TestContext.Current.CancellationToken);
            Assert.True(match.Simulation.Entities.IsAlive(wall));
            match.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
            Assert.False(match.Simulation.Entities.IsAlive(wall));
        }
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
    }

    private static double Price(UnitDefinition unit) => unit.Costs.Sum(static cost => cost.Quantity);

    private static EntityId Squad(FortificationTests.Field field, Vector3 place) => field.Unit(UnitIds.AssaultSquad, place, Red);

    private static double Ammunition(FortificationTests.Field field, EntityId unit) =>
        field.Match.Inventories.GetQuantity(field.Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition);

    private static List<(ulong, double)> Hits(FortificationTests.Field field, EntityId squad, EntityId enemy, int ticks)
    {
        var hits = new List<(ulong, double)>();
        field.Entities.SetComponent(enemy, new HealthState(90000, 90000));
        for (int tick = 0; tick < ticks; tick++)
        {
            field.Run(1);
            foreach (CombatEvent item in field.Match.Services.CombatRuntime.Events)
                if (item.Type == CombatEventType.DamageApplied && item.Source == squad && item.Target == enemy && item.Weapon == Grenade.Id) hits.Add((field.Match.Simulation.CurrentTick.Value, item.Amount));
        }
        return hits;
    }
}
