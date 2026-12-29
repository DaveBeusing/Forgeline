using System.Numerics;
using ForgeLine.Ecs;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class RoadCorridorIndexTests
{
    [Fact]
    public void FindsTheSameRoadsAsALookAtEveryRoad()
    {
        var random = new Random(610);
        var entities = new EntityRegistry();
        var roads = new List<RoadTrafficCorridor>();
        var index = new RoadCorridorIndex();
        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < 200; i++)
            {
                Vector3 start = Place(random, 2000);
                var road = new RoadTrafficCorridor(start, start + Place(random, 150), 2 + random.NextSingle() * 6);
                entities.AddComponent(entities.CreateEntity(), road);
                roads.Add(road);
            }

            index.Refresh(entities);
            for (int query = 0; query < 200; query++)
            {
                Vector3 from = Place(random, 2100), to = query % 2 == 0 ? from : from + Place(random, 120);
                float radius = 1 + random.NextSingle() * 5;
                var found = new List<RoadTrafficCorridor>();
                index.Collect(from, to, radius, found);
                Assert.Equal(roads.Where(road => road.MayTouch(from, to, radius)).OrderBy(Key), found.OrderBy(Key));
            }
        }
    }

    [Fact]
    public void ObstaclesAroundUnitsFollowEveryMove()
    {
        var random = new Random(611);
        AxisAlignedBounds[] obstacles = [.. Enumerable.Range(0, 400).Select(_ =>
        {
            Vector3 center = Place(random, 3000);
            return new AxisAlignedBounds(center - new Vector3(5), center + new Vector3(5));
        })];
        var moving = new NearbyObstacles(obstacles);
        Vector3[] units = [.. Enumerable.Range(0, 6).Select(_ => Place(random, 4000))];
        for (int step = 0; step < 60; step++)
        {
            units[step % units.Length] += Place(random, 90);
            // A selection without a memory must agree with the one that has followed the units.
            var once = new NearbyObstacles(obstacles);
            moving.Clear();
            foreach (Vector3 unit in units) { moving.Add(unit); once.Add(unit); }
            Assert.Equal(once.Collect(), moving.Collect());
            foreach (Vector3 unit in units)
                Assert.All(Enumerable.Range(0, obstacles.Length).Where(i =>
                    Vector2.Distance(new(obstacles[i].Center.X, obstacles[i].Center.Z), new(unit.X, unit.Z)) < NearbyObstacles.ReachMeters),
                    i => Assert.Contains(i, moving.Collect()));
        }
    }

    private static string Key(RoadTrafficCorridor road) => road.ToString();

    private static Vector3 Place(Random random, float range) =>
        new((random.NextSingle() - .5f) * range, 0, (random.NextSingle() - .5f) * range);
}
