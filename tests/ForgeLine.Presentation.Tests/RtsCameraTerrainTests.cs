using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class RtsCameraTerrainTests
{
    private const float Frame = 1.0f / 60.0f;
    private static readonly Lazy<TerrainWorld> s_centralDivide = new(() =>
        CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));

    [Theory]
    [InlineData(-55, 0.08f)]
    [InlineData(-25, 0.08f)]
    [InlineData(-25, 0.0f)]
    public void CrossingTheCentralDivideStaysClearOfTheGroundWithoutSteps(float pitchDegrees, float smoothing)
    {
        TerrainWorld terrain = s_centralDivide.Value;
        float middle = (terrain.WorldBounds.Minimum.Z + terrain.WorldBounds.Maximum.Z) / 2;
        foreach (float yaw in new[] { MathF.PI / 2, -MathF.PI / 2, 0.0f })
        {
            // Pan along world X in every case, so the ridge is ahead, behind and beside the view.
            RtsCamera camera = Create(terrain, new Vector3(900, 0, middle + 40), 20, pitchDegrees, yaw, smoothing);
            camera.Update(default, 1, 1600, 900);
            Vector2 pan = Direction(camera, Vector3.UnitX);
            float previous = camera.Position.Y;
            float? previousStep = null;
            float steepest = 0;
            for (int i = 0; i < 6000 && camera.Target.X < 2150; i++)
            {
                camera.Update(Input(pan: pan), Frame, 1600, 900);
                Assert.True(HeightAt(terrain, camera.Position) + 3.99f <= camera.Position.Y);
                float step = camera.Position.Y - previous;
                steepest = MathF.Max(steepest, MathF.Abs(step));
                if (previousStep is { } last) Assert.InRange(MathF.Abs(step - last), 0, 0.03f);
                previousStep = step;
                previous = camera.Position.Y;
            }

            Assert.True(camera.Target.X >= 2150);
            Assert.InRange(steepest, 0.001f, 0.15f);
        }
    }

    [Theory]
    [InlineData("central")]
    [InlineData("split")]
    [InlineData("generated", 8)]
    [InlineData("generated", 12)]
    [InlineData("generated", 16)]
    public void EveryMovementStaysInsideTheMap(string map, int chunks = 0)
    {
        TerrainWorld terrain = map switch
        {
            "central" => s_centralDivide.Value,
            "split" => BattlefieldTerrainFactory.Create(SplitBasinBattlefield.Create(), SplitBasinBattlefield.CreateTerrainRecipe()),
            _ => Generated(chunks)
        };
        AxisAlignedBounds bounds = terrain.WorldBounds;
        Vector3 center = (bounds.Minimum + bounds.Maximum) / 2;
        if (chunks > 0) Assert.Equal(chunks * 256, bounds.Maximum.X - bounds.Minimum.X);

        foreach (float smoothing in new[] { 0.0f, 0.08f })
        foreach (float distance in new[] { 20.0f, 1200.0f })
        for (int direction = 0; direction < 8; direction++)
        {
            float angle = direction * MathF.PI / 4;
            RtsCamera camera = Create(terrain, center, distance, -55, angle, smoothing);
            float margin = distance == 20.0f ? 16 : 0;

            for (int i = 0; i < 400; i++) Step(camera, Input(pan: Vector2.UnitY), 1);
            AssertAtEdge(camera, margin);

            camera.CenterOn(center);
            var corner = new Vector2(1599, 1);
            for (int i = 0; i < 400; i++) Step(camera, Input(pointer: corner), 1);
            AssertAtEdge(camera, margin);

            camera.CenterOn(center);
            for (int i = 0; i < 80; i++) Step(camera, Input(drag: new Vector2(0, 5000)), Frame);
            AssertAtEdge(camera, margin);

            camera.GlideTo(center + new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * 100_000);
            for (int i = 0; i < 90; i++) Step(camera, default, Frame);
            AssertAtEdge(camera, margin);

            // Zooming out at the edge draws the target back onto the map.
            for (int i = 0; i < 90; i++) Step(camera, Input(zoom: i < 40 ? -1 : 0), Frame);
            AssertAtEdge(camera, 0);
        }

        void Step(RtsCamera camera, RtsCameraInputFrame input, float seconds)
        {
            camera.Update(input, seconds, 1600, 900);
            float allowed = 16 * (1200 - camera.Distance) / 1180 + 0.01f;
            Assert.InRange(camera.Target.X, bounds.Minimum.X - allowed, bounds.Maximum.X + allowed);
            Assert.InRange(camera.Target.Z, bounds.Minimum.Z - allowed, bounds.Maximum.Z + allowed);
        }

        void AssertAtEdge(RtsCamera camera, float margin)
        {
            float outside = MathF.Max(
                MathF.Abs(camera.Target.X - center.X) - (bounds.Maximum.X - bounds.Minimum.X) / 2,
                MathF.Abs(camera.Target.Z - center.Z) - (bounds.Maximum.Z - bounds.Minimum.Z) / 2);
            Assert.InRange(outside, margin - 0.05f, margin + 0.05f);
        }
    }

    [Fact]
    public void MinimapClicksAtTheCornersStayInsideTheMap()
    {
        TerrainWorld terrain = s_centralDivide.Value;
        GameplayHudLayout layout = GameplayHudLayout.Create(1600, 900, 96);
        HudRect map = RtsMinimapInteractionLayout.GetMapRect(layout);
        foreach ((float x, float y) in new[] { (0.02f, 0.02f), (0.98f, 0.02f), (0.02f, 0.98f), (0.98f, 0.98f) })
        {
            RtsCamera camera = Create(terrain, new Vector3(1500, 0, 1500), 120, -55, 0, 0.08f);
            var input = new InputState();
            int px = (int)(map.X + map.Width * x), py = (int)(map.Y + map.Height * y);
            input.Apply(Platform.PlatformInputEvent.MouseButtonChanged(
                Platform.PlatformInputEventKind.MouseButtonDown, Platform.PlatformMouseButton.Left, px, py));
            new RtsMinimapInteractionController().Update(input, camera, terrain, null, layout, [],
                TacticalTargetingMode.None, FormationTemplate.Compact);
            for (int i = 0; i < 90; i++) camera.Update(default, Frame, 1600, 900);
            Assert.True(Vector3.Distance(camera.Target, new Vector3(1500, 0, 1500)) > 1000);
            Assert.InRange(camera.Target.X, terrain.WorldBounds.Minimum.X - 16, terrain.WorldBounds.Maximum.X + 16);
            Assert.InRange(camera.Target.Z, terrain.WorldBounds.Minimum.Z - 16, terrain.WorldBounds.Maximum.Z + 16);
        }
    }

    [Fact]
    public void TargetSettlesOnTheGroundAndIdleCameraStopsChanging()
    {
        TerrainWorld terrain = s_centralDivide.Value;
        RtsCamera camera = Create(terrain, new Vector3(1200, 500, 1700), 120, -55, 0.4f, 0.08f);
        for (int i = 0; i < 120; i++) camera.Update(default, Frame, 1600, 900);
        Assert.Equal(HeightAt(terrain, camera.Target), camera.GroundHeight, 3);
        RtsCameraState settled = camera.CaptureState();
        camera.Update(default, Frame, 1600, 900);
        Assert.Equal(settled, camera.CaptureState());
    }

    [Fact]
    public void AppliedStatesStayExactUntilTheNextUpdate()
    {
        RtsCamera camera = Create(s_centralDivide.Value, new Vector3(1200, 0, 1700), 120, -55, 0, 0.08f);
        RtsCameraState state = camera.CaptureState() with { Target = new Vector3(-900, -50, 9000) };
        camera.ApplyState(state);
        Assert.Equal(state, camera.CaptureState());
    }

    [Fact]
    public void WithoutTerrainTheTargetKeepsItsHeightAndHasNoBounds()
    {
        var camera = new RtsCamera(new RtsCameraSettings { InitialTarget = new Vector3(0, 7, 0), EdgeScrollEnabled = false });
        camera.Update(Input(pan: Vector2.UnitY), 1000, 1600, 900);
        Assert.Equal(7, camera.Target.Y);
        Assert.True(camera.Target.Z > 10_000);
    }

    private static RtsCamera Create(TerrainWorld terrain, Vector3 target, float distance, float pitchDegrees, float yaw, float smoothing)
    {
        var camera = new RtsCamera(RtsVisualReference.CreateCameraSettings(target) with
        {
            InitialDistance = distance, InitialPitchRadians = pitchDegrees * MathF.PI / 180, InitialYawRadians = yaw,
            ZoomToPointerEnabled = true, SmoothingTimeSeconds = smoothing
        });
        camera.AttachTerrain(terrain);
        return camera;
    }

    private static Vector2 Direction(RtsCamera camera, Vector3 world) =>
        new(Vector3.Dot(camera.GroundRight, world), Vector3.Dot(camera.GroundForward, world));

    private static float HeightAt(TerrainWorld terrain, Vector3 point)
    {
        Assert.True(terrain.TrySampleHeight(point.X, point.Z, out float height));
        return height;
    }

    private static TerrainWorld Generated(int chunks)
    {
        ProceduralTerrainRecipe recipe = new GeneratedMapRecipe().Terrain;
        return ProceduralTerrainFactory.Create(recipe with
        {
            Generation = recipe.Generation with { WidthInChunks = chunks, HeightInChunks = chunks }
        }).Terrain;
    }

    private static RtsCameraInputFrame Input(
        Vector2 pan = default, float zoom = 0, Vector2? drag = null, Vector2? pointer = null) =>
        new(pan, 0, 0, zoom, drag.HasValue, pointer.HasValue, pointer ?? default, drag ?? default);
}
