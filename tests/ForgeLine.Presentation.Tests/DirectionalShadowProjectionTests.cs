using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class DirectionalShadowProjectionTests
{
    private const float FieldOfView = 55 * MathF.PI / 180;

    [Theory]
    [InlineData(DirectionalShadowQuality.Low, 1024, 1)]
    [InlineData(DirectionalShadowQuality.Medium, 2048, 3)]
    [InlineData(DirectionalShadowQuality.High, 2048, 4)]
    public void ProfilesHaveBoundedViewsThatStayWhereTheyAre(DirectionalShadowQuality quality, int resolution, int views)
    {
        var settings = new GraphicsDirectionalShadowSettings(quality);
        Assert.Equal((resolution, views), (settings.Resolution, settings.CascadeCount));
        Assert.Equal(4L * resolution * resolution * views, settings.PayloadBytes);
        foreach (float distance in new[] { 12f, 40, 120, 420, 1000, 2300, 9000 })
        {
            var camera = new RtsCameraState(new Vector3(120, 4, 130), 0.3f, -1, distance, false, default);
            GraphicsShadowCascades shadow = DirectionalShadowProjection.Create(camera, SceneLightingSettings.Default, settings);
            shadow.Validate();
            Assert.Equal(views, shadow.Count);
            Assert.Equal(shadow, DirectionalShadowProjection.Create(camera, SceneLightingSettings.Default, settings));
            for (int i = 0; i < views; i++)
            {
                Assert.Equal(i, shadow[i].Cascade);
                Assert.InRange(shadow[i].Radius, i == 0 ? 0 : shadow[i - 1].Radius, settings.MaximumRadius);
                Assert.InRange(shadow[i].DepthRange, 0, settings.MaximumDepthRange);
                Vector3 center = Vector3.Transform(shadow[i].Center, shadow[i].ViewProjection);
                Assert.InRange(center.Length() - center.Z, -0.001f, 0.001f);
                Assert.InRange(center.Z, 0.499f, 0.501f);
            }
        }
    }

    [Fact]
    public void DisabledProfileAllocatesNoTargetsAndInvalidProfilesAreRejected()
    {
        Assert.Equal(0, default(GraphicsDirectionalShadowSettings).PayloadBytes);
        Assert.Equal(0, default(GraphicsDirectionalShadowSettings).MaximumCasters);
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsDirectionalShadowSettings((DirectionalShadowQuality)99).Validate());
        Assert.Throws<ArgumentException>(() => new GraphicsDirectionalShadowFrame(default, default, 1, 1).Validate());
        Assert.Throws<ArgumentException>(() => new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, default, 1, 1, 0.9f).Validate());
        var invalid = Matrix4x4.Identity;
        invalid.M33 = float.NaN;
        Assert.Throws<ArgumentException>(() => new GraphicsDirectionalShadowFrame(invalid, default, 1, 1).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsDirectionalShadowSettings(DirectionalShadowQuality.Low).ConstantUploadPayloadBytes(0));
    }

    [Fact]
    public void ViewsOfOneFrameMustShareDirectionDepthAndStrength()
    {
        var near = new GraphicsDirectionalShadowFrame(Matrix4x4.CreateScale(0.1f, 0.1f, 0.001f), default, 10, 1000);
        var far = near with { ViewProjection = Matrix4x4.CreateScale(0.05f, 0.05f, 0.001f), Radius = 20 };
        new GraphicsShadowCascades([near, far]).Validate();
        Assert.Throws<ArgumentException>(() => new GraphicsShadowCascades([near, far with { Strength = 0.5f }]).Validate());
        Assert.Throws<ArgumentException>(() => new GraphicsShadowCascades([near, far with { DepthRange = 900 }]).Validate());
        Assert.Throws<ArgumentException>(() => new GraphicsShadowCascades([near, far with { Radius = 21 }]).Validate());
        Assert.Throws<ArgumentException>(() => new GraphicsShadowCascades([near,
            far with { ViewProjection = Matrix4x4.CreateRotationZ(0.01f) * far.ViewProjection }]).Validate());
        Assert.Throws<ArgumentException>(() => default(GraphicsShadowCascades).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsShadowCascades([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsShadowCascades([near, near, near, near, near]));
    }

    [Theory]
    [InlineData(DirectionalShadowQuality.Medium)]
    [InlineData(DirectionalShadowQuality.High)]
    public void ViewsCoverAllVisibleGroundAndTheNearestOnesHaveTheFinestTexels(DirectionalShadowQuality quality)
    {
        var settings = new GraphicsDirectionalShadowSettings(quality);
        foreach (float distance in new[] { 12f, 40, 120, 420, 1000 })
        foreach (float pitch in new[] { -0.8f, -1f, -1.3f })
        foreach (float yaw in new[] { 0f, 0.7f, 2.4f, 4 })
        {
            var camera = new RtsCamera(new() { InitialTarget = new(300, 12, -200), InitialDistance = distance, MaximumDistance = 2000,
                InitialPitchRadians = pitch, InitialYawRadians = yaw, VerticalFieldOfViewRadians = FieldOfView });
            GraphicsShadowCascades shadow = DirectionalShadowProjection.Create(camera, 1920, 1080, SceneLightingSettings.Default, settings);
            for (int y = 0; y <= 8; y++)
            for (int x = 0; x <= 8; x++)
            {
                Assert.True(camera.TryScreenPointToWorldOnHorizontalPlane(new(x * 240, y * 135), camera.Target.Y, 1920, 1080, out Vector3 point));
                int view = NearestView(shadow, point);
                Assert.True(view >= 0, $"{distance} m, pitch {pitch}, yaw {yaw}: no shadow at {x}, {y}");
                // One shadow texel may not be much larger than one pixel of the ground it falls on.
                float pixel = 2 * MathF.Tan(FieldOfView / 2) * Vector3.Distance(camera.Position, point) / 1080;
                Assert.InRange(2 * shadow[view].Radius / settings.Resolution / pixel, 0, 2.4f);
            }
        }
    }

    [Theory]
    [InlineData(DirectionalShadowQuality.Low)]
    [InlineData(DirectionalShadowQuality.High)]
    public void CameraMovementShiftsEveryViewByWholeTexels(DirectionalShadowQuality quality)
    {
        var settings = new GraphicsDirectionalShadowSettings(quality);
        var camera = new RtsCameraState(new(812, 9, -455), 0, -1, 120, false, default);
        GraphicsShadowCascades start = DirectionalShadowProjection.Create(camera, SceneLightingSettings.Default, settings);
        var fixedPoint = new Vector3(805, 9, -460);
        for (int step = 1; step <= 40; step++)
        {
            GraphicsShadowCascades moved = DirectionalShadowProjection.Create(
                camera with { Target = camera.Target + new Vector3(0.37f, 0, -0.21f) * step, YawRadians = step * 0.03f }, SceneLightingSettings.Default, settings);
            for (int i = 0; i < start.Count; i++)
            {
                Assert.Equal(start[i].Radius, moved[i].Radius);
                Vector3 shift = (Vector3.Transform(fixedPoint, moved[i].ViewProjection) - Vector3.Transform(fixedPoint, start[i].ViewProjection)) *
                    settings.Resolution / 2;
                Assert.InRange(MathF.Abs(shift.X - MathF.Round(shift.X)), 0, 0.03f);
                Assert.InRange(MathF.Abs(shift.Y - MathF.Round(shift.Y)), 0, 0.03f);
            }
        }
    }

    [Fact]
    public void ZoomChangesTheTexelSizeInFewSteps()
    {
        var settings = new GraphicsDirectionalShadowSettings(DirectionalShadowQuality.Medium);
        var sizes = new HashSet<float>();
        for (int i = 0; i <= 200; i++)
            sizes.Add(DirectionalShadowProjection.Create(new RtsCameraState(default, 0, -1, 100 + i * 0.5f, false, default),
                SceneLightingSettings.Default, settings)[0].Radius);
        Assert.InRange(sizes.Count, 7, 9);
    }

    [Fact]
    public void AnObjectIsLeftOutOnlyIfItsWholeShadowIsInTheUnblendedPartOfAnEarlierView()
    {
        var settings = new GraphicsDirectionalShadowSettings(DirectionalShadowQuality.Medium);
        SceneLightingSettings lighting = SceneLightingSettings.Default;
        GraphicsShadowCascades shadow = DirectionalShadowProjection.Create(new RtsCameraState(default, 0.4f, -1, 120, false, default), lighting, settings);
        int leftOut = 0;
        for (int x = -200; x <= 200; x += 8)
        for (int z = -200; z <= 200; z += 8)
        {
            var bounds = new AxisAlignedBounds(new(x - 3, 0, z - 3), new(x + 3, 9, z + 3));
            if (!DirectionalShadowProjection.Covers(shadow[0].ViewProjection, bounds)) continue;
            leftOut++;
            Vector3 light = Vector3.Normalize(lighting.DirectionToLight);
            for (int corner = 0; corner < 8; corner++)
            {
                var top = new Vector3((corner & 1) == 0 ? x - 3 : x + 3, (corner & 2) == 0 ? 0 : 9, (corner & 4) == 0 ? z - 3 : z + 3);
                Vector3 ground = top - light * (top.Y / light.Y);
                Vector3 inView = Vector3.Transform(ground, shadow[0].ViewProjection);
                Assert.InRange(MathF.Max(MathF.Abs(inView.X), MathF.Abs(inView.Y)), 0, GraphicsShadowCascades.BlendStart - 0.01f);
            }
        }
        Assert.InRange(leftOut, 50, 1000);
        // A perspective matrix has no unblended part to rely on.
        Assert.False(DirectionalShadowProjection.Covers(new RtsCamera().GetMatrices(100, 100).ViewProjection, new(new(-1), new(1))));
    }

    [Fact]
    public void GroundWithoutAShadowInThePictureIsNotNeededAndTheRestIs()
    {
        const float Lowest = -5;
        GraphicsDirectionalShadowSettings settings = new(DirectionalShadowQuality.Medium);
        foreach (float distance in new[] { 40f, 420, 1000 })
        foreach (float yaw in new[] { 0f, 0.8f, 2.5f, 4 })
        {
            RtsCameraState state = new(new Vector3(1024, 0, 1024), yaw, -55 * MathF.PI / 180, distance, false, default);
            var camera = new RtsCamera(new() { InitialTarget = state.Target, InitialYawRadians = yaw, InitialPitchRadians = state.PitchRadians,
                InitialDistance = distance, MaximumDistance = 2000 });
            GraphicsShadowCascades shadow = DirectionalShadowProjection.Create(camera, 1920, 1080, SceneLightingSettings.Default, settings);
            ViewFrustum picture = ViewFrustum.FromViewProjection(camera.GetMatrices(1920, 1080).ViewProjection);
            Vector3 light = Vector3.Normalize(SceneLightingSettings.Default.DirectionToLight);
            int visible = 0, withShadows = 0, unfiltered = 0;
            for (int z = 0; z < 16; z++)
            for (int x = 0; x < 16; x++)
            {
                var chunk = new AxisAlignedBounds(new(x * 128, Lowest, z * 128), new(x * 128 + 128, 30, z * 128 + 128));
                bool seen = picture.Intersects(chunk), inView = false, needed = false;
                for (int i = 0; i < shadow.Count; i++)
                {
                    bool hit = ViewFrustum.FromViewProjection(shadow[i].ViewProjection).Intersects(chunk);
                    inView |= hit;
                    needed |= hit && DirectionalShadowProjection.ShadowReaches(picture, shadow[i].ViewProjection, chunk, Lowest);
                }
                if (seen) visible++;
                if (seen || needed) withShadows++;
                if (seen || inView) unfiltered++;
                for (int corner = 0; corner < 4 && !seen; corner++)
                {
                    Vector3 top = new(chunk.Minimum.X + (corner & 1) * 128, 30, chunk.Minimum.Z + (corner >> 1) * 128);
                    Vector3 shade = top - light * ((top.Y - Lowest) / light.Y);
                    if (picture.Intersects(new(shade, shade)))
                        Assert.True(DirectionalShadowProjection.ShadowReaches(picture, shadow[0].ViewProjection, chunk, Lowest));
                }
            }
            Assert.InRange(withShadows, visible, visible + 16);
            Assert.True(withShadows <= unfiltered);
            if (distance == 1000) Assert.True(withShadows < unfiltered, $"{visible} {withShadows} {unfiltered}");
        }
    }

    private static int NearestView(in GraphicsShadowCascades shadow, Vector3 point)
    {
        for (int i = 0; i < shadow.Count; i++)
        {
            Vector3 position = Vector3.Transform(point, shadow[i].ViewProjection);
            if (MathF.Max(MathF.Abs(position.X), MathF.Abs(position.Y)) <= GraphicsShadowCascades.BlendEnd && position.Z is > 0 and < 1) return i;
        }
        return -1;
    }

    [Fact]
    public void SteadyViewsStayWhileTheCameraMovesAndStillShowAllOfTheGround()
    {
        var settings = new GraphicsDirectionalShadowSettings(DirectionalShadowQuality.Medium);
        var camera = new RtsCamera(new() { InitialDistance = 120 });
        RtsCameraState start = camera.CaptureState();
        int[] changes = new int[settings.CascadeCount];
        GraphicsShadowCascades last = default;
        const int steps = 400;
        for (int step = 0; step < steps; step++)
        {
            RtsCameraState state = start with { Target = start.Target + new Vector3(step * .4f, 0, step * .3f) };
            GraphicsShadowCascades steady = DirectionalShadowProjection.Create(state, SceneLightingSettings.Default, settings, steady: true),
                usual = DirectionalShadowProjection.Create(state, SceneLightingSettings.Default, settings);
            for (int i = 0; i < steady.Count; i++)
            {
                if (step > 0 && steady[i].ViewProjection != last[i].ViewProjection) changes[i]++;
                // Points on the edge of the usual view, without the margin that only its own steps need.
                for (int corner = 0; corner < 16; corner++)
                {
                    (float sine, float cosine) = MathF.SinCos(corner * MathF.Tau / 16);
                    Assert.True(Matrix4x4.Invert(usual[i].ViewProjection, out Matrix4x4 back));
                    Vector3 shown = Vector3.Transform(Vector3.Transform(new(sine * .9f, cosine * .9f, .5f), back), steady[i].ViewProjection);
                    Assert.True(MathF.Abs(shown.X) <= 1 && MathF.Abs(shown.Y) <= 1 && shown.Z is >= 0 and <= 1, $"View {i} in step {step} misses {shown}.");
                }
            }
            last = steady;
        }
        Assert.True(changes[0] > steps / 2);
        Assert.InRange(changes[1], 1, steps / 8);
        Assert.InRange(changes[2], 1, steps / 8);
    }
}
