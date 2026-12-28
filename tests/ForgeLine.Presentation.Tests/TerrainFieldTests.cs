using System.Numerics;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class TerrainFieldTests
{
    [Theory]
    [InlineData(0f)] [InlineData(.7f)] [InlineData(2.6f)] [InlineData(4.1f)]
    public void RowsFollowTheFieldAndEndAtItsHeadland(float yaw)
    {
        var rows = new TerrainFieldRows([new(new(new(300, 200), 30, 50, yaw), true)]);
        Vector3 middle = rows.Sample(new(300, 200));
        // Crops stand in rows across this direction too, see GroundCover.vs.hlsl.
        Vector2 across = new(MathF.Cos(yaw), -MathF.Sin(yaw));
        Assert.Equal(across.X * across.X - across.Y * across.Y, middle.X, .0001f);
        Assert.Equal(2 * across.X * across.Y, middle.Y, .0001f);
        Assert.Equal(1, middle.Z, .0001f);

        Vector3 headland = rows.Sample(new Vector2(300, 200) + across * (30 - TerrainFieldRows.HeadlandMeters / 2));
        Assert.Equal(.5f, new Vector2(headland.X, headland.Y).Length(), .001f);
        Assert.Equal(Vector3.Zero, rows.Sample(new Vector2(300, 200) + across * 30.1f));
        Assert.Equal(Vector3.Zero, TerrainFieldRows.Empty.Sample(new(300, 200)));
    }

    [Fact]
    public void OppositeDirectionsAgreeAndCrossingOnesCancelOut()
    {
        var field = new GroundFootprint(new(100, 100), 40, 40, .3f);
        Vector3 single = new TerrainFieldRows([new(field, false)]).Sample(new(100, 100));
        Vector3 opposite = new TerrainFieldRows([new(field with { Yaw = .3f + MathF.PI }, false)]).Sample(new(100, 100));
        Vector3 crossed = new TerrainFieldRows([new(field, false), new(field with { Yaw = .3f + MathF.PI / 2 }, false)]).Sample(new(100, 100));
        Assert.Equal(0, Vector3.Distance(single, opposite), .0001f);
        Assert.Equal(0, crossed.Length(), .0001f);
        Assert.Equal(0, single.Z);
    }

    [Fact]
    public void FieldsReachTheVerticesAndKeepTheirChunkInFullDetail()
    {
        var world = new TerrainWorld(new(), [new(new(0, 0), new TerrainHeightfield(65, 256, new float[65 * 65].Select(_ => 20f).ToArray()))]);
        var plain = new TerrainPreparedSource(world, new(), new([]), new()).Build(0, CancellationToken.None);
        Assert.False(plain.ProtectedSurface);
        Assert.All(plain.Vertices, v => Assert.Equal(Vector3.Zero, new(v.Ground.Y, v.Ground.Z, v.Ground.W)));

        var profile = new TerrainPresentationProfile([]) { FieldRows = new([new(new(new(128, 128), 40, 40, 0), true)]) };
        var worked = new TerrainPreparedSource(world, new(), profile, new()).Build(0, CancellationToken.None);
        Assert.True(worked.ProtectedSurface);
        Assert.Equal(new Vector3(1, 0, -1), worked.Vertices.Where(v => v.Position is { X: 128, Z: 128 }).Select(v => new Vector3(v.Ground.Y, v.Ground.Z, v.Ground.W)).Single());
        Assert.Equal(plain.Vertices.Select(v => v.Ground.X), worked.Vertices.Select(v => v.Ground.X));
    }

    [Fact]
    public void WaterGathersInHollowsAndNotOnSlopesOrHills()
    {
        // A round hollow of 2 m at the left, the same shape as a hill at the right, and a steady slope behind them.
        var heights = new float[65 * 65];
        for (int z = 0; z < 65; z++)
            for (int x = 0; x < 65; x++)
            {
                Vector2 point = new(x * 4, z * 4);
                heights[z * 65 + x] = 30 - 2 * MathF.Exp(-Vector2.DistanceSquared(point, new(64, 64)) / 400)
                    + 2 * MathF.Exp(-Vector2.DistanceSquared(point, new(192, 64)) / 400) + MathF.Max(0, point.Y - 160) * .4f;
            }
        var world = new TerrainWorld(new(), [new(new(0, 0), new TerrainHeightfield(65, 256, heights))]);
        var vertices = new TerrainPreparedSource(world, new(), new([]), new()).Build(0, CancellationToken.None).Vertices;
        Assert.True(Wet(64, 64) > .7f);
        Assert.Equal(0, Wet(192, 64));
        Assert.Equal(0, Wet(128, 208));

        float Wet(float x, float z) => vertices.Single(v => v.Position.X == x && v.Position.Z == z).Ground.W;
    }
}
