using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class CoverAdvanceTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void ABalancedAttackThroughAVillageLosesFewerSoldiersThanAFastOneAndEverybodyArrives()
    {
        using var village = new Village();
        double balanced = 0, fast = 0;
        for (int seed = 0; seed < 50; seed++)
        {
            Result careful = village.Attack(seed, AdvanceBehaviour.Balanced), quick = village.Attack(seed, AdvanceBehaviour.Fast);
            Assert.Equal((0, 0), (careful.Unfinished, quick.Unfinished));
            // Nobody runs to and fro between two places.
            Assert.True(careful.LongestWay < 600, $"Seed {seed}: a squad walked {careful.LongestWay:0} m.");
            balanced += careful.Lost;
            fast += quick.Lost;
        }
        Assert.True(balanced < fast, $"Balanced lost {balanced:0}, fast {fast:0}.");
    }

    [Fact]
    public void ASquadWithAnEnemyInSightRunsToCoverAndFiresFromThere()
    {
        using var village = new Village();
        (EntityId squad, EntityId enemy) = village.Meeting(AdvanceBehaviour.Balanced);
        village.Until(() => village.Advance(squad) is { Status: CoverAdvanceStatus.Running });
        CoverAdvance stage = village.Advance(squad)!.Value;
        Vector3 start = village.Position(squad);
        Assert.InRange(Vector3.Distance(stage.Spot, start), 1, CoverAdvanceSystem.BalancedStageMeters + 1);
        village.Until(() => village.Advance(squad) is { Status: CoverAdvanceStatus.Firing });
        Assert.True(Vector3.Distance(village.Position(squad), stage.Spot) < 3);
        Vector3 fire = Vector3.Normalize((village.Position(squad) - village.Position(enemy)) with { Y = 0 });
        Assert.True(village.Match.Services.Cover.ProtectionAt(village.Position(squad), fire).DamageMultiplier < 1);
    }

    [Fact]
    public void ANearlyPinnedSquadRunsBackToItsLastCover()
    {
        using var village = new Village();
        (EntityId squad, _) = village.Meeting(AdvanceBehaviour.Balanced);
        village.Until(() => village.Advance(squad) is { Status: CoverAdvanceStatus.Running });
        CoverAdvance stage = village.Advance(squad)!.Value;
        Vector3 position = village.Position(squad), last = position + Vector3.Normalize(position - stage.Spot) * 3;
        village.Entities.SetComponent(squad, stage with { LastCover = last, Spot = position - Vector3.Normalize(position - stage.Spot) * 12 });
        SimulationTick now = village.Match.Simulation.CurrentTick;
        village.Entities.SetComponent(squad, village.Entities.GetComponent<SuppressionState>(squad) with { Value = .7, Level = SuppressionLevel.Suppressed, LastImpactTick = now });
        village.Match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.Equal((CoverAdvanceStatus.FallingBack, last), (village.Advance(squad)!.Value.Status, village.Advance(squad)!.Value.Spot));
    }

    [Fact]
    public void AFastSquadDoesNotStopForEnemies()
    {
        using var village = new Village();
        (EntityId squad, _) = village.Meeting(AdvanceBehaviour.Fast);
        village.Until(() => village.HasTarget(squad));
        Vector3 start = village.Position(squad);
        village.Match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        Assert.Null(village.Advance(squad));
        Assert.True(Vector3.Distance(village.Position(squad), start) > 3);
    }

    [Fact]
    public void APlainMoveOrderDoesNotDependOnTheSetting()
    {
        Vector3 fast = Walk(AdvanceBehaviour.Fast);
        Assert.Equal(fast, Walk(AdvanceBehaviour.Balanced));
        Assert.Equal(fast, Walk(AdvanceBehaviour.Careful));

        static Vector3 Walk(AdvanceBehaviour behaviour)
        {
            using var village = new Village();
            (EntityId squad, _) = village.Meeting(behaviour);
            Vector3 start = village.Position(squad), end = start + new Vector3(village.Ahead.X, 0, village.Ahead.Y) * 15;
            village.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [squad], end, village.Match.Simulation.CurrentTick), village.Match.Simulation.CurrentTick.Next());
            for (int tick = 0; tick < 100; tick++)
            {
                village.Match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
                Assert.Null(village.Advance(squad));
            }
            Assert.True(Vector3.Distance(start, village.Position(squad)) > 8);
            return village.Position(squad);
        }
    }

    [Fact]
    public void ACarefulSquadLaysSmokeWhenItIsFiredAtInTheOpen()
    {
        using var village = new Village();
        EntityId squad = village.Unit(Blue, village.Middle - new Vector2(150, 0));
        village.Entities.AddComponent(squad, new AdvanceStyle(AdvanceBehaviour.Careful));
        village.Match.Simulation.SubmitCommand(new AttackMoveCommand(Blue, [squad], village.Ground(village.Middle), village.Match.Simulation.CurrentTick), village.Match.Simulation.CurrentTick.Next());
        village.Match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        Assert.Equal(0, village.Clouds);
        village.Entities.SetComponent(squad, new SuppressionState(.3, SuppressionLevel.Normal, village.Match.Simulation.CurrentTick, village.Match.Simulation.CurrentTick) { FireDirection = -Vector3.UnitX });
        village.Match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        Assert.Equal(1, village.Clouds);
    }

    [Fact]
    public void TheSettingAndAnAttackUnderWaySurviveSaveAndReplay()
    {
        using var runtime = EngagementPolicyTests.Create();
        var gateway = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands,
            runtime.BattlefieldRuntime.MatchStateEntity, 8, intelligence: runtime.Intelligence,
            weapons: runtime.Services.Weapons, artilleryWeapons: runtime.Services.ArtilleryWeapons);
        runtime.Simulation.RegisterTickObserver(gateway);
        EntityRegistry entities = runtime.Simulation.Entities;
        EntityId squad = runtime.GetBase(Blue).StartingUnits.First(entities.HasComponent<SuppressionProfile>);
        Assert.True(gateway.SubmitAdvance(Blue, [squad], AdvanceBehaviour.Fast, runtime.Simulation.CurrentTick).Accepted);
        Assert.True(gateway.SubmitAdvance(Blue, [squad], AdvanceBehaviour.Careful, runtime.Simulation.CurrentTick).Accepted);
        Assert.True(gateway.SubmitAttackMove(Blue, [squad], entities.GetComponent<WorldTransform>(squad).Position + new Vector3(60, 0, 0), runtime.Simulation.CurrentTick, FormationTemplate.Compact).Accepted);
        runtime.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        Assert.Equal(AdvanceBehaviour.Careful, CoverAdvanceSystem.BehaviourOf(entities, squad));

        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(
            MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(runtime)));
        using var restored = MatchPersistenceService.Restore(save);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(runtime));
        Assert.Equal(AdvanceBehaviour.Careful, CoverAdvanceSystem.BehaviourOf(restored.Simulation.Entities, squad));
        string expected = MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256();
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
        Assert.Throws<MatchPersistenceException>(() => MatchPersistenceService.Restore(save with { SchemaVersion = 16 }));
    }

    internal readonly record struct Result(double Lost, double EnemiesLost, int Unfinished, int Ticks, float LongestWay);

    internal sealed class Village : IDisposable
    {
        internal Village()
        {
            MatchComposition original = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey);
            BattlefieldDefinition map = original.Battlefield;
            // Without the drawn cover areas, only houses, walls and trees protect.
            var open = new BattlefieldDefinition(map.Metadata, map.Starts.ToArray(), map.Resources.ToArray(), map.WorldObjects.ToArray(), map.Sites.ToArray(),
                map.RoadNodes.ToArray(), map.RoadEdges.ToArray(), map.Crossings.ToArray(), map.Objectives.ToArray(),
                map.StaticNavigationObstacles.ToArray(), map.TerrainVisual) { Settlement = map.Settlement };
            Match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026,
                composition: original with { Key = "test.open.village.v1", Battlefield = open, Identity = null }) with
                { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
            SettlementPlan plan = Match.Battlefield.Settlement;
            Middle = plan.Places.Where(place => place.Kind == SettlementKind.Village).Select(place => new Vector2(place.X, place.Z) / 1000)
                .MaxBy(place => plan.Objects.Count(item => Vector2.Distance(new Vector2(item.X, item.Z) / 1000, place) < 90 && SettlementCatalog.Models[item.Model].Role == SettlementRole.Building));
        }

        internal MatchRuntime Match { get; }
        internal int Clouds { get { int count = 0; foreach (EntityId _ in Entities.Query<SmokeCloud>()) count++; return count; } }
        internal EntityRegistry Entities => Match.Simulation.Entities;
        internal Vector2 Middle { get; }
        /// <summary>From the squad of a meeting to its enemy.</summary>
        internal Vector2 Ahead { get; private set; }

        internal Result Attack(int seed, AdvanceBehaviour behaviour)
        {
            var random = new SimulationRandom((ulong)seed * 7919 + 17);
            float angle = Next() * MathF.Tau;
            Vector2 ahead = new(MathF.Sin(angle), MathF.Cos(angle)), across = new(ahead.Y, -ahead.X);
            EntityId[] squads = [.. Enumerable.Range(0, 8).Select(i => Unit(Blue, Middle - ahead * (150 + i / 4 * 8) + across * (i % 4 * 9 - 13)))];
            // The defenders sit in cover between the houses and look towards the attack.
            var spots = new List<CoverSpot>();
            Match.Services.Cover.FindSpots(Ground(Middle + ahead * 20), 70, spots);
            CoverSpot[] places = [.. spots.Where(spot => Vector2.Dot(spot.Facing, -ahead) > .7f && spot.IsHeavy).OrderBy(_ => Next()).Take(6)];
            EntityId[] enemies = [.. places.Select(spot => Unit(Red, new(spot.Position.X, spot.Position.Z)))];
            foreach (EntityId unit in squads) Entities.AddComponent(unit, new AdvanceStyle(behaviour));
            Vector3 destination = Ground(Middle + ahead * 150);
            Match.Simulation.SubmitCommand(new AttackMoveCommand(Blue, squads, destination, Match.Simulation.CurrentTick), Match.Simulation.CurrentTick.Next());
            float[] ways = new float[squads.Length];
            Vector3[] last = [.. squads.Select(Position)];
            int ticks = 0;
            for (; ticks < 6000; ticks += 5)
            {
                Match.Simulation.RunTicks(5, TestContext.Current.CancellationToken);
                for (int i = 0; i < squads.Length; i++)
                {
                    if (!Entities.IsAlive(squads[i])) continue;
                    ways[i] += Vector3.Distance(last[i], Position(squads[i]));
                    last[i] = Position(squads[i]);
                }
                if (squads.All(unit => !Entities.IsAlive(unit) || Near(unit))) break;
            }
            double Left(EntityId[] units) => units.Sum(unit => Entities.IsAlive(unit) && Entities.TryGetComponent(unit, out HealthState health) ? health.Current : 0);
            var result = new Result(8 * 95 - Left(squads), enemies.Length * 95 - Left(enemies), squads.Count(unit => Entities.IsAlive(unit) && !Near(unit)), ticks, ways.Max());
            foreach (EntityId unit in (EntityId[])[.. squads, .. enemies]) if (Entities.IsAlive(unit)) Entities.DestroyEntity(unit);
            Match.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
            return result;

            bool Near(EntityId unit) => Vector3.Distance(Entities.GetComponent<WorldTransform>(unit).Position, destination) < 30;
            float Next() => random.NextUInt32() / (float)uint.MaxValue;
        }

        /// <summary>One squad in the open between a place in cover and an enemy, on an attack move past it.</summary>
        internal (EntityId Squad, EntityId Enemy) Meeting(AdvanceBehaviour behaviour)
        {
            var spots = new List<CoverSpot>();
            Match.Services.Cover.FindSpots(Ground(Middle), 90, spots);
            NavigationGrid grid = Match.Services.Navigation.World.Grid;
            NavigationCapabilities feet = NavigationCapabilities.For(NavigationMovementClass.Infantry);
            var sight = new TerrainLineOfFirePolicy(Match.Terrain, solid: Match.Services.Obstacles);
            foreach (CoverSpot spot in spots.Where(spot => spot.IsHeavy).OrderBy(spot => spot.Position.X).ThenBy(spot => spot.Position.Z))
            {
                Vector2 ahead = Vector2.Normalize(new(spot.Facing.X, spot.Facing.Y)), place = new Vector2(spot.Position.X, spot.Position.Z);
                Vector3 enemyPlace = Ground(place + ahead * 70), start = Ground(place + new Vector2(ahead.Y, -ahead.X) * 9);
                if (!sight.HasLineOfFire(start with { Y = start.Y + 1.5f }, enemyPlace with { Y = enemyPlace.Y + 1.5f }) ||
                    Match.Services.Cover.ProtectionAt(start, new Vector3(-ahead.X, 0, -ahead.Y)).DamageMultiplier < 1 ||
                    !InfantryCoverSystem.IsDirect(grid, start, spot.Position, 9, feet) || !InfantryCoverSystem.IsDirect(grid, start, start + new Vector3(ahead.X, 0, ahead.Y) * 20, 20, feet)) continue;
                EntityId squad = Unit(Blue, place + new Vector2(ahead.Y, -ahead.X) * 9), enemy = Unit(Red, place + ahead * 70);
                Ahead = ahead;
                Entities.AddComponent(squad, new AdvanceStyle(behaviour));
                Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
                Match.Simulation.SubmitCommand(new AttackMoveCommand(Blue, [squad], Ground(place + ahead * 120), Match.Simulation.CurrentTick), Match.Simulation.CurrentTick.Next());
                return (squad, enemy);
            }
            throw new InvalidOperationException("The village has no such place.");
        }

        internal void Until(Func<bool> done)
        {
            for (int tick = 0; tick < 300; tick++)
            {
                Match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
                if (done()) return;
            }
            Assert.Fail("It never happened.");
        }

        internal CoverAdvance? Advance(EntityId unit) => Entities.TryGetComponent(unit, out CoverAdvance advance) ? advance : null;
        internal bool HasTarget(EntityId unit) => Entities.GetComponent<WeaponState>(unit).Target is { IsValid: true } target && Entities.IsAlive(target);
        internal Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;

        internal EntityId Unit(PlayerId owner, Vector2 place)
        {
            NavigationGrid grid = Match.Services.Navigation.World.Grid;
            NavigationCapabilities feet = NavigationCapabilities.For(NavigationMovementClass.Infantry);
            for (int i = 0; ; i++)
            {
                (float sine, float cosine) = MathF.SinCos(i * 2.4f);
                Vector3 spot = Ground(place + new Vector2(sine, cosine) * i * .7f);
                if (grid.TryWorldToCell(spot, out NavigationCellCoordinate cell) && grid.IsTraversable(cell, feet))
                {
                    EntityId unit = Match.UnitFactory.Create(Match.Services.UnitDefinitions[UnitIds.RifleSquad], spot, owner);
                    // Nobody leaves the fight to fetch supplies.
                    if (Entities.HasComponent<AutomaticResupplyPolicy>(unit)) Entities.RemoveComponent<AutomaticResupplyPolicy>(unit);
                    return unit;
                }
            }
        }

        internal Vector3 Ground(Vector2 place)
        {
            Assert.True(Match.Terrain.TrySampleHeight(place.X, place.Y, out float height));
            return new(place.X, height, place.Y);
        }

        public void Dispose() => Match.Dispose();
    }
}
