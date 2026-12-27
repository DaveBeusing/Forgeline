using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ReversedDepthTests
{
    [Fact]
    public void DepthFallsFromOneAtTheNearPlaneToZeroFarAway()
    {
        Matrix4x4 projection = GraphicsDepth.CreatePerspectiveFieldOfView(1, 1.6f, .5f, 40_000);
        Assert.Equal(GraphicsDepth.Near, Depth(projection, .5f), 5);
        Assert.Equal(GraphicsDepth.Background, Depth(projection, 40_000), 7);
        float previous = 2;
        for (float distance = .5f; distance < 40_000; distance *= 1.1f)
        {
            float depth = Depth(projection, distance);
            Assert.InRange(depth, 0, previous);
            // The same formula as ViewDistance in Depth.hlsli.
            Assert.Equal(distance, projection.M43 / (depth + projection.M33), distance * 1e-4f);
            previous = depth;
        }
    }

    [Theory]
    [InlineData(1_000)]
    [InlineData(8_000)]
    [InlineData(20_000)]
    public void SurfacesOneHandApartStayApartAtLargeDistance(float distance)
    {
        const float nearPlane = .25f, farPlane = 40_000, gap = .1f;
        Matrix4x4 reversed = GraphicsDepth.CreatePerspectiveFieldOfView(1, 1.6f, nearPlane, farPlane);
        Matrix4x4 usual = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, nearPlane, farPlane);
        int lost = 0;
        for (int i = 0; i < 1000; i++)
        {
            float near = distance + i * .37f, far = near + gap;
            Assert.True(Depth(reversed, near) > Depth(reversed, far), $"Lost at {near} m.");
            if (Depth(usual, near) >= Depth(usual, far)) lost++;
        }
        // The former direction could not tell most of them apart.
        Assert.True(lost > 500, $"{lost} of 1000");
    }

    [Theory]
    [InlineData(2_048)]
    [InlineData(8_192)]
    public void NoCornerOfTheMapWithItsSurroundingsIsCutOff(float size)
    {
        const float belt = 1_500;
        var map = new AxisAlignedBounds(Vector3.Zero, new Vector3(size, 120, size));
        RtsCameraSettings settings = new RtsCameraSettings().WithOverviewOf(map);
        foreach (float distance in new[] { settings.MinimumDistance, 1_000, settings.MaximumDistance })
        {
            var camera = new RtsCamera(settings with { InitialTarget = Vector3.Zero, InitialDistance = Math.Min(distance, settings.MaximumDistance) });
            var corner = new Vector3(size + belt, 0, size + belt);
            Assert.True(Vector3.Distance(camera.Position, corner) < camera.FarPlane);
        }
    }

    [Fact]
    public void RaysThroughAScreenPointMeetThePointAgain()
    {
        var map = new AxisAlignedBounds(Vector3.Zero, new Vector3(8_192, 120, 8_192));
        RtsCameraSettings settings = new RtsCameraSettings().WithOverviewOf(map);
        foreach (float distance in new[] { 40f, 400f, 1_000f, settings.MaximumDistance })
        {
            var camera = new RtsCamera(settings with { InitialTarget = new Vector3(4_096, 0, 4_096), InitialDistance = distance });
            foreach (Vector2 screen in new Vector2[] { new(960, 540), new(200, 900), new(1_700, 300) })
            {
                Assert.True(camera.TryScreenPointToWorldOnHorizontalPlane(screen, 0, 1920, 1080, out Vector3 world));
                ScreenProjection back = camera.WorldToScreen(world, 1920, 1080);
                Assert.True(back.IsVisible);
                Assert.InRange(Vector2.Distance(screen, back.Position), 0, .5f);
            }
        }
    }

    private static float Depth(Matrix4x4 projection, float distance)
    {
        Vector4 clip = Vector4.Transform(new Vector4(0, 0, -distance, 1), projection);
        return clip.Z / clip.W;
    }
}
