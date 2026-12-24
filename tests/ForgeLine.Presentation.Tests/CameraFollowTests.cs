using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class CameraFollowTests
{
    private static readonly PlayerId Player = new(1);
    private static readonly UnitDefinition Tank = Catalog().Definitions.First(x => x.Movement.MaximumSpeed > 5);
    private static readonly UnitDefinition Other = Catalog().Definitions.First(x => x.Id != Tank.Id);

    [Theory]
    [InlineData(60, 0.08f, 1)]
    [InlineData(144, 0.08f, 1)]
    [InlineData(144, 0, 1)]
    [InlineData(60, 0.08f, 4)]
    public void AConvoyAcrossTheMapStaysSmoothAndCentredAtTwentyTicks(int framesPerSecond, float smoothing, int gameSpeed)
    {
        const float speed = 12;
        var fixture = new Fixture(smoothing);
        double tickSeconds = .05 / gameSpeed, time = 0, nextTick = 0;
        float shown = speed * gameSpeed / framesPerSecond;
        long tick = 0;
        fixture.Publish(++tick, Convoy(0));
        fixture.Press();
        float last = float.NaN;
        TimeSpan age = default;
        for (int frame = 0; frame < framesPerSecond * 100 / gameSpeed; frame++)
        {
            time += 1.0 / framesPerSecond;
            age += TimeSpan.FromSeconds(1.0 / framesPerSecond);
            while (time >= nextTick + tickSeconds)
            {
                nextTick += tickSeconds;
                fixture.Publish(++tick, Convoy((float)(speed * .05 * (tick - 1))));
                age = TimeSpan.Zero;
            }

            fixture.Frame(1f / framesPerSecond, RenderInterpolation.CalculateAlpha(age, TimeSpan.FromSeconds(tickSeconds)));
            float x = fixture.Camera.Target.X;
            if (frame > framesPerSecond)
            {
                // The picture never stops or runs backward between two ticks, and never falls far behind.
                // Without smoothing it takes exactly the uneven steps that the displayed units take.
                Assert.InRange(x - last, (smoothing > 0 ? 0.4f : 0.1f) * shown, 1.7f * shown);
                Assert.InRange((float)(speed * gameSpeed * time) - x, -1, speed * gameSpeed * .25f);
            }

            last = x;
        }

        Assert.True(last > 1100);
        Assert.True(fixture.Camera.IsFollowing);

        static RenderInstance[] Convoy(float x) => [Unit(1, new(x - 10, 0, 40)), Unit(2, new(x, 0, 40)), Unit(3, new(x + 10, 0, 40))];
    }

    [Fact]
    public void ZoomRotationAndPitchStayFreeAroundTheFollowedUnit()
    {
        var fixture = new Fixture(.08f);
        fixture.Publish(1, Unit(1, new(50, 0, 60)));
        fixture.Press();
        fixture.Frames(60);
        RtsCameraState before = fixture.Camera.CaptureState();
        fixture.Input = new RtsCameraInputFrame { Rotation = 1, Pitch = 1, ZoomSteps = 1, HasPointerPosition = true, PointerPosition = new(200, 200) };
        fixture.Frames(5);
        fixture.Input = default;
        fixture.Frames(60);
        Assert.True(fixture.Camera.IsFollowing);
        Assert.Equal(new Vector3(50, 0, 60), fixture.Camera.Target);
        Assert.NotEqual(before.YawRadians, fixture.Camera.YawRadians);
        Assert.NotEqual(before.PitchRadians, fixture.Camera.PitchRadians);
        Assert.True(fixture.Camera.Distance < before.Distance);
    }

    [Theory]
    [InlineData("press")]
    [InlineData("pan")]
    [InlineData("drag")]
    [InlineData("glide")]
    [InlineData("center")]
    public void ASecondPressPanningOrAJumpEndsFollowing(string how)
    {
        var fixture = new Fixture(.08f);
        fixture.Publish(1, Unit(1, new(50, 0, 60)));
        fixture.Press();
        Assert.StartsWith("FOLLOWING " + Tank.DisplayName.ToUpperInvariant(), fixture.Follow.Feedback, StringComparison.Ordinal);
        Assert.EndsWith("J OR PAN STOPS", fixture.Follow.Feedback, StringComparison.Ordinal);
        fixture.Frames(60);
        Vector3 at = fixture.Camera.Target;
        if (how == "press") fixture.Press();
        else if (how == "glide") fixture.Camera.GlideTo(at);
        else if (how == "center") fixture.Camera.CenterOn(at);
        else fixture.Input = how == "pan" ? new RtsCameraInputFrame { Pan = new(.1f, 0) }
            : new RtsCameraInputFrame { DragPan = true, PointerDelta = new(1, 0) };
        fixture.Frames(1);
        fixture.Input = default;
        Assert.Equal("CAMERA FOLLOW ENDED", fixture.Follow.Feedback);
        Assert.Empty(fixture.Follow.Members);
        fixture.Publish(2, Unit(1, new(500, 0, 60)));
        fixture.Frames(120);
        Assert.False(fixture.Camera.IsFollowing);
        Assert.InRange(Vector3.Distance(at, fixture.Camera.Target), 0, 2);
        Assert.Empty(fixture.Follow.Feedback);
    }

    [Fact]
    public void LosingMembersMovesTheCentreGraduallyAndLosingAllStopsInPlace()
    {
        var fixture = new Fixture(.08f);
        fixture.Publish(1, Unit(1, new(100, 0, 60)), Unit(2, new(160, 0, 60)));
        fixture.Press();
        fixture.Frames(120);
        Assert.Equal(130, fixture.Camera.Target.X, .01f);

        // One member becomes a wreck: 30 m of correction, spread over more than a second.
        fixture.Publish(2, Unit(1, new(100, 0, 60)),
            Unit(2, new(160, 0, 60)) with { UnitFeature = new(Tank.Id, UnitPresentationDamageState.Wreck) });
        for (int frame = 0; frame < 180; frame++)
        {
            float last = fixture.Camera.Target.X;
            fixture.Frames(1);
            Assert.InRange(last - fixture.Camera.Target.X, 0, 1.5f);
            if (frame == 15) Assert.InRange(fixture.Camera.Target.X, 110, 125);
        }

        Assert.Equal(100, fixture.Camera.Target.X, .05f);

        fixture.Publish(3);
        Vector3 before = fixture.Camera.Target;
        fixture.Frames(60);
        Assert.False(fixture.Camera.IsFollowing);
        Assert.InRange(Vector3.Distance(before, fixture.Camera.Target), 0, 1);
    }

    [Fact]
    public void ANewSessionNeverFollowsAReusedIdentity()
    {
        var fixture = new Fixture(.08f);
        fixture.Publish(1, Unit(1, new(100, 0, 60)));
        fixture.Press();
        fixture.Frames(120);
        Vector3 before = fixture.Camera.Target;
        fixture.Session = 2;
        fixture.Publish(1, Unit(1, new(700, 0, 700)));
        fixture.Frames(60);
        Assert.False(fixture.Camera.IsFollowing);
        Assert.Empty(fixture.Follow.Members);
        Assert.InRange(Vector3.Distance(before, fixture.Camera.Target), 0, .1f);
    }

    [Fact]
    public void OnlyOwnVisibleUnitsAreFollowed()
    {
        var fixture = new Fixture(0);
        RenderInstance enemy = Unit(1, new(900, 0, 900)) with { Selectable = new(new PlayerId(2), ControllableEntityCategory.Unit) };
        RenderInstance hidden = Unit(2, new(800, 0, 900)) with { Visibility = RenderVisibilityMask.None };
        RenderInstance building = Unit(3, new(700, 0, 900)) with
        {
            UnitFeature = default, Selectable = new(Player, ControllableEntityCategory.Building),
            BuildingFeature = new(BuildingIds.CommandCore, BuildingPresentationState.Operational)
        };
        Vector3 start = fixture.Camera.Target;
        fixture.Publish(1, enemy, hidden, building);
        fixture.Press();
        fixture.Frames(1);
        Assert.False(fixture.Camera.IsFollowing);
        Assert.Equal(start, fixture.Camera.Target);
        Assert.Equal("SELECT UNITS TO FOLLOW", fixture.Follow.Feedback);

        fixture.Publish(2, enemy, hidden, building, Unit(4, new(40, 0, 50)));
        fixture.Press();
        fixture.Frames(1);
        Assert.Equal(new Vector3(40, 0, 50), fixture.Camera.Target);
        Assert.Equal([new EntityId(4, 1)], fixture.Follow.Members);
    }

    [Fact]
    public void TheHintNamesTheGroupAndLaterSelectionsDoNotChangeIt()
    {
        var fixture = new Fixture(0);
        fixture.Publish(1, Unit(1, new(10, 0, 0)), Unit(2, new(30, 0, 0)));
        fixture.Press();
        Assert.StartsWith($"FOLLOWING 2 X {Tank.DisplayName.ToUpperInvariant()} /", fixture.Follow.Feedback, StringComparison.Ordinal);
        fixture.Selection.SetSingle(new EntityId(1, 1));
        fixture.Frames(1);
        Assert.Equal(20, fixture.Camera.Target.X);
        fixture.Press();
        fixture.Publish(2, Unit(1, new(10, 0, 0)), Unit(2, new(30, 0, 0)) with { UnitFeature = new(Other.Id, UnitPresentationDamageState.Intact) });
        fixture.Press();
        Assert.StartsWith("FOLLOWING 2 UNITS /", fixture.Follow.Feedback, StringComparison.Ordinal);
    }

    [Fact]
    public void BlockedOrModifiedPressesDoNothingAndDoNotLeak()
    {
        var fixture = new Fixture(0);
        fixture.Publish(1, Unit(1, new(10, 0, 0)));
        fixture.Press(blocked: true);
        fixture.Frames(1);
        Assert.False(fixture.Camera.IsFollowing);
        fixture.Keys.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.LeftControl));
        fixture.Press();
        Assert.False(fixture.Camera.IsFollowing);
    }

    [Fact]
    public void TheKeyCanBeReboundAndASavedBindingOnJKeepsIt()
    {
        Assert.Equal(PlatformKey.J, GameplayBindingRegistry.Default.Key(GameplayAction.FollowSelection));
        Assert.Equal(PlatformKey.N, new GameplayBindingRegistry(new GameplayBindings().With(GameplayAction.FollowSelection, PlatformKey.N))
            .Key(GameplayAction.FollowSelection));
        var saved = new GameplayBindingRegistry(new GameplayBindings().With(GameplayAction.Stop, PlatformKey.J));
        Assert.Equal(PlatformKey.J, saved.Key(GameplayAction.Stop));
        Assert.Equal(PlatformKey.Unknown, saved.Key(GameplayAction.FollowSelection));
    }

    [Fact]
    public void AFollowedUnitNearTheEdgeKeepsTheMapLimit()
    {
        var fixture = new Fixture(.08f);
        fixture.Camera.AttachTerrain(new Plateau());
        fixture.Publish(1, Unit(1, new(-300, 0, 60)));
        fixture.Press();
        fixture.Frames(120);
        Assert.True(fixture.Camera.IsFollowing);
        Assert.InRange(fixture.Camera.Target.X, -20, 0);
        Assert.Equal(5, fixture.Camera.GroundHeight, .01f);
    }

    private static UnitDefinitionCatalog Catalog() => DirectorateContent.CreateUnitCatalog();

    private static RenderInstance Unit(uint id, Vector3 position) =>
        new(new(id, 1), new(position, Quaternion.Identity, Vector3.One), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, Selectable: new(Player, ControllableEntityCategory.Unit),
            UnitFeature: new(Tank.Id, UnitPresentationDamageState.Intact));

    private sealed class Plateau : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => new(new(0, 0, 0), new(1000, 10, 1000));
        public bool TrySampleHeight(float x, float z, out float height) { height = 5; return true; }
        public bool TrySampleNormal(float x, float z, out Vector3 normal) { normal = Vector3.UnitY; return true; }
    }

    private sealed class Fixture
    {
        private readonly PresentationSnapshotBuffer _buffer = new();
        private readonly RenderWorld _world = new();
        public readonly InputState Keys = new();
        public readonly RtsCamera Camera;
        public readonly SelectionSet Selection = new();
        public readonly RtsCameraFollowController Follow = new(Player, Catalog());
        public RtsCameraInputFrame Input;
        public ulong Session = 1;

        public Fixture(float smoothing) => Camera = new(new RtsCameraSettings { EdgeScrollEnabled = false, SmoothingTimeSeconds = smoothing });

        public void Publish(long tick, params RenderInstance[] instances)
        {
            _buffer.Publish(new(new((ulong)tick), TimeSpan.FromMilliseconds(50), instances.Length, instances, sessionId: new(Session)));
            _world.Update(_buffer);
        }

        public void Press(bool blocked = false)
        {
            if (Follow.Members.Count == 0) Selection.Replace(_world.CurrentSnapshot!.Instances.ToArray().Select(x => x.Entity).ToArray());
            CameraFocusInteractionTests.Tap(Keys, PlatformKey.J);
            Follow.Update(Keys, _world, 1, Camera, Selection, default, blocked);
        }

        public void Frames(int count)
        {
            for (int i = 0; i < count; i++) Frame(1f / 60, 1);
        }

        public void Frame(float seconds, float alpha)
        {
            Keys.BeginFrame();
            Camera.Update(Input, seconds, 1600, 900);
            Follow.Update(Keys, _world, alpha, Camera, Selection, TimeSpan.FromSeconds(seconds));
        }
    }
}
