using System.Numerics;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class LocalLightClusterTests
{
    /// <summary>A camera over a wide field, and lights of all sizes in front of it, around it and behind it.</summary>
    internal static (GraphicsLocalLightFrame Frame, Matrix4x4 View) Create(int count, int seed, float height = 90)
    {
        var random = new Random(seed);
        Matrix4x4 view = Matrix4x4.CreateLookAt(new(12, height, 80), new(0, 0, 0), Vector3.UnitY) *
            GraphicsDepth.CreatePerspectiveFieldOfView(.8f, 16 / 9f, .5f, 4000);
        var frame = new GraphicsLocalLightFrame();
        frame.Begin(view);
        for (int i = 0; i < count; i++)
            frame.Add(new(i == 0 ? Vector3.Zero : new(Between(-500, 500), Between(-5, 40), Between(-900, 140)), MathF.Exp(Between(0, 4.2f)),
                new(Between(.1f, 5), Between(.1f, 5), Between(.1f, 5))));
        return (frame, view);
        float Between(float low, float high) => low + random.NextSingle() * (high - low);
    }

    /// <summary>Places inside of the lights that can be seen, up to their edge.</summary>
    internal static List<Vector3> VisiblePlaces(GraphicsLocalLightFrame frame, Matrix4x4 view, int perLight, int seed)
    {
        var random = new Random(seed);
        var places = new List<Vector3>();
        foreach (GraphicsLocalLight light in frame.Lights)
        for (int i = 0; i < perLight; i++)
        {
            Vector3 way = Vector3.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f));
            Vector3 place = light.Position + way * (light.Radius * (i % 2 == 0 ? .9999f : random.NextSingle()));
            Vector4 seen = Vector4.Transform(new Vector4(place, 1), view);
            if (seen.W > .5f && MathF.Abs(seen.X) <= seen.W && MathF.Abs(seen.Y) <= seen.W) places.Add(place);
        }
        return places;
    }

    [Theory]
    [InlineData(1, 1, 90)]
    [InlineData(60, 2, 12)]
    [InlineData(1024, 3, 90)]
    [InlineData(1024, 4, 600)]
    public void EveryLightThatReachesAPlaceIsInItsCluster(int count, int seed, float height)
    {
        var (frame, view) = Create(count, seed, height);
        uint[] clusters = new uint[GraphicsLocalLightFrame.ClusterCount * GraphicsLocalLightFrame.WordsPerCluster];
        frame.WriteClusters(clusters);
        List<Vector3> places = VisiblePlaces(frame, view, 12, seed);
        Assert.True(places.Count >= Math.Min(count, 40));
        long listed = 0;
        foreach (Vector3 place in places)
        {
            int cluster = frame.ClusterAt(place);
            for (int i = 0; i < count; i++)
            {
                GraphicsLocalLight light = frame.Lights[i];
                bool reaches = Vector3.DistanceSquared(place, light.Position) < light.Radius * light.Radius;
                bool found = cluster >= 0 && Has(cluster, i);
                if (found) listed++;
                Assert.True(found || !reaches, $"Light {i} is missing at {place}.");
            }
        }
        // The lists have to spare work as well: most lights stand in few clusters.
        if (count == 1024) Assert.InRange(listed / (double)places.Count, 1, 200);
        bool Has(int cluster, int light)
        {
            int start = cluster * GraphicsLocalLightFrame.WordsPerCluster;
            return (clusters[start] >> (light / 32) & 1) != 0 && (clusters[start + 1 + light / 32] >> (light % 32) & 1) != 0;
        }
    }

    [Fact]
    public void AFullFrameRejectsMoreLightsAndShadows()
    {
        var (frame, _) = Create(GraphicsLocalLightSettings.MaximumLights, 5);
        Assert.Throws<InvalidOperationException>(() => frame.Add(new(Vector3.Zero, 1, Vector3.One)));
        Assert.Equal(GraphicsLocalLightSettings.MaximumLights, frame.Count);
        GraphicsLightBlocker[] boxes = [new(Vector3.Zero, 1, Vector2.UnitX, Vector2.One)];
        for (int i = 0; i < GraphicsLocalLightSettings.MaximumShadows; i++) frame.AddShadow(i, 1, boxes);
        Assert.Throws<InvalidOperationException>(() => frame.AddShadow(20, 1, boxes));
        Assert.Throws<ArgumentOutOfRangeException>(() => frame.AddShadow(20, 1, new GraphicsLightBlocker[GraphicsLocalLightFrame.BlockersPerLight + 1]));
        Assert.Equal(GraphicsLocalLightSettings.MaximumShadows, frame.ShadowCount);
        frame.Begin(Matrix4x4.Identity);
        Assert.Equal((0, 0), (frame.Count, frame.ShadowCount));
        frame.Add(new(Vector3.Zero, 1, Vector3.One, Shadow: 3));
        Assert.Equal(0, frame.Lights[0].Shadow);
        Assert.Throws<ArgumentException>(() => frame.Begin(new Matrix4x4 { M11 = float.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsLocalLightSettings(GraphicsLocalLightSettings.MaximumLights + 1).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsLocalLightSettings(1, GraphicsLocalLightSettings.MaximumShadows + 1).Validate());
    }
}
