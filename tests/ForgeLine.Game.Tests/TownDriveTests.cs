using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class TownDriveTests
{
    private static readonly Lazy<GeneratedMapPackage> Town = new(() =>
        GeneratedMapCompiler.Compile(new() { SettlementProfileId = SettlementGenerator.TownProfile }, new('a', 64)));

    [Theory]
    [InlineData("cargo")]
    [InlineData("supply")]
    [InlineData("tank")]
    public void VehiclesDriveThroughAGeneratedTown(string vehicle) => Drive(Town.Value.CreateComposition(), vehicle);

    [Fact]
    public void OnlyObstaclesNearAUnitAreSelected()
    {
        var random = new Random(5);
        var obstacles = Enumerable.Range(0, 900).Select(_ =>
        {
            var corner = new Vector3(random.Next(0, 3000), 0, random.Next(0, 3000));
            return new AxisAlignedBounds(corner, corner + new Vector3(random.Next(5, 40), 8, random.Next(5, 40)));
        }).ToArray();
        Vector3[] units = [new(40, 0, 2900), new(1500, 0, 1500), new(1530, 0, 1490)];
        int[] Select(IEnumerable<Vector3> positions)
        {
            var nearby = new NearbyObstacles(obstacles);
            foreach (var position in positions) nearby.Add(position);
            return [.. nearby.Collect()];
        }
        var selected = Select(units);
        Assert.Equal(selected, Select(units.Reverse()));
        Assert.Equal(selected.Order(), selected);
        Assert.InRange(selected.Length, 1, 100);
        for (int i = 0; i < obstacles.Length; i++)
            if (units.Any(u => Vector3.Distance(u, Vector3.Clamp(u, obstacles[i].Minimum, obstacles[i].Maximum)) < NearbyObstacles.ReachMeters))
                Assert.Contains(i, selected);
    }

    /// <summary>Sends one vehicle through each of the first two towns, from one street corner to another.</summary>
    internal static void Drive(MatchComposition composition, string vehicle)
    {
        var settlement = composition.Battlefield.Settlement;
        var routes = settlement.Places.Where(p => p.Kind == SettlementKind.Town).Take(2).Select(town =>
        {
            var corners = settlement.Streets.SelectMany(s => new[] { s.Start, s.End })
                .Where(p => Vector2.Distance(p, new(town.X / 1000f, town.Z / 1000f)) < 260).Distinct().ToArray();
            return corners.SelectMany(a => corners.Select(b => (From: a, To: b)))
                .Where(x => Vector2.Distance(x.From, x.To) < 330).MaxBy(x => Vector2.Distance(x.From, x.To));
        }).ToArray();
        Assert.NotEmpty(routes);
        Assert.All(routes, route => Assert.True(Vector2.Distance(route.From, route.To) > 150));
        var units = new List<EntityId>();
        var createBase = composition.CreateStartingBase;
        composition = composition with
        {
            CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
            {
                var result = createBase(entities, inventories, factory, terrain, start, content, stock);
                if (start.Player.Value != 1) return result;
                var id = vehicle switch { "cargo" => UnitIds.CargoTruck, "supply" => UnitIds.SupplyTruck, _ => UnitIds.MainBattleTank };
                foreach (var route in routes) units.Add(factory.Create(content.Units[id], new(route.From.X, 0, route.From.Y), start.Player));
                return result with { StartingUnits = [.. result.StartingUnits, .. units] };
            }
        };
        using var runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, composition: composition) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var world = runtime.Simulation.Entities;
        for (int i = 0; i < units.Count; i++)
        {
            Assert.True(runtime.Terrain.TrySampleHeight(routes[i].To.X, routes[i].To.Y, out float height));
            world.AddComponent(units[i], new MovementOrder(new PlayerId(1), new(routes[i].To.X, height, routes[i].To.Y),
                runtime.Simulation.CurrentTick, new((ulong)i + 1)));
        }
        // A street end beside a house can lie in a closed navigation cell of 16 m. The vehicle then stops in the next open one.
        bool Arrived(int i)
        {
            var position = world.GetComponent<WorldTransform>(units[i]).Position;
            return Vector2.Distance(new(position.X, position.Z), routes[i].To) < 24;
        }
        for (int tick = 0; tick < 2000 && !Enumerable.Range(0, units.Count).All(Arrived); tick += 20)
            runtime.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        Assert.All(Enumerable.Range(0, units.Count), i => Assert.True(Arrived(i),
            $"{vehicle} {i} stands at {world.GetComponent<WorldTransform>(units[i]).Position}, start {routes[i].From}, target {routes[i].To}."));
    }
}
