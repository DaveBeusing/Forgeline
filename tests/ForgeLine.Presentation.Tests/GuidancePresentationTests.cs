using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Presentation.Tests.SelectionOverlayRenderingTests;

namespace ForgeLine.Presentation.Tests;

public sealed class GuidancePresentationTests
{
    public static TheoryData<int, int, uint, float> Displays
    {
        get
        {
            var cases = new TheoryData<int, int, uint, float>();
            foreach (var size in new[] { (1024, 720), (1280, 720), (1600, 900), (1920, 1080), (2560, 1440), (3440, 1440), (3840, 2160) })
                foreach (uint dpi in new[] { 96u, 144u, 192u })
                    foreach (float scale in new[] { .75f, 1f, 2f }) cases.Add(size.Item1, size.Item2, dpi, scale);
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(Displays))]
    public void CompactGuideFitsBesideAlertsActionsAndSelection(int width, int height, uint dpi, float uiScale)
    {
        using var device = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var context = new RecordingContext { Width = width, Height = height };
        var snapshot = EarlyGameGuidanceTests.Snapshot(PlayerGuidanceMilestone.CommandCore);
        var guide = new EarlyGameGuidanceController().Update(snapshot, true);
        var layout = GameplayHudLayout.Create(width, height, dpi, uiScale);
        renderer.Render(context, new RtsCamera(), snapshot, new AxisAlignedBounds(new Vector3(-1000), new Vector3(1000)),
            RtsInformationLayerView.Empty, CombatGroupOverviewView.Empty, dpi, uiScale, Ux(guide));
        Assert.True(renderer.LastGuidanceVertexCount > 0);
        if (uiScale >= 1) Assert.True(renderer.LastGuidanceTextSize >= 14,
            $"Guidance text {renderer.LastGuidanceTextSize}px in {renderer.LastGuidanceBounds} is below the readable minimum.");
        var panel = renderer.LastGuidanceBounds;
        Assert.True(layout.SafeArea.Contains(new Vector2(panel.X, panel.Y)));
        Assert.True(layout.SafeArea.Contains(new Vector2(panel.Right, panel.Bottom)));
        foreach (var other in new[] { layout.AlertStack, layout.SecondaryView, layout.Minimap, layout.TopStatusBar })
            Assert.False(panel.Intersects(other));
        Assert.All(device.Buffers.SelectMany(buffer => buffer.Vertices), vertex =>
        {
            Assert.True(float.IsFinite(vertex.Position.X));
            Assert.InRange(vertex.Position.X, -1f, 1f);
            Assert.InRange(vertex.Position.Y, -1f, 1f);
        });
    }

    [Theory]
    [InlineData(96)]
    [InlineData(144)]
    [InlineData(192)]
    public void InitialOnboardingKeepsReadableBodyAndCommandsVisible(uint dpi)
    {
        using var device = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = EarlyGameGuidanceTests.Snapshot(0);
        var context = new RecordingContext { Width = 1280, Height = 720 };
        var layout = GameplayHudLayout.Create(1280, 720, dpi, 2);
        renderer.Render(context, new RtsCamera(), snapshot, default, RtsInformationLayerView.Empty,
            CombatGroupOverviewView.Empty, dpi, 2, Ux(new EarlyGameGuidanceController().Update(snapshot, true)));
        Assert.True(renderer.LastGuidanceTextSize >= 14);
        Assert.False(renderer.LastGuidanceBounds.Intersects(layout.SecondaryView));
        Assert.True(renderer.LastGuidanceVertexCount > 0);
    }

    [Theory]
    [InlineData(PlacementContextState.Valid)]
    [InlineData(PlacementContextState.Stale)]
    [InlineData(PlacementContextState.Pending)]
    [InlineData(PlacementContextState.Invalid)]
    [InlineData(PlacementContextState.MissingMaterials)]
    public void PlacementContextUsesOneCenteredTranslucentBarWithoutOldPanelHitArea(PlacementContextState state)
    {
        using var device = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = EarlyGameGuidanceTests.Snapshot(0);
        var viewport = new RecordingContext { Width = 1920, Height = 1080 };
        var layout = GameplayHudLayout.Create(viewport.Width, viewport.Height, 96);
        var ux = default(PreAlphaUxView) with
        {
            Placement = new(state, "Vehicle Factory", "PLACEMENT CHECK",
                "Move to the intended construction location", SessionId: snapshot.SessionId, Tick: snapshot.Tick)
        };
        renderer.Render(viewport, new RtsCamera(), snapshot, default,
            RtsInformationLayerView.Empty, CombatGroupOverviewView.Empty, 96,
            preAlphaUx: ux, presentationTime: TimeSpan.FromSeconds(1));
        var bar = renderer.LastGuidanceBounds;
        Assert.True(renderer.LastGuidanceVertexCount > 0);
        Assert.InRange(bar.Height, 25, 50);
        Assert.True(bar.Width > 200);
        Assert.Equal(OnboardingPresentation.Resolve(layout, 0).Panel.Y, bar.Y);
        Assert.True(bar.Bottom < OnboardingPresentation.Resolve(layout, 0).Panel.Bottom);
        Assert.Equal(.84f, NotificationSurfaceVisuals.BackgroundOpacity);
        var outside = new Vector2(bar.X + 10, bar.Bottom + 10);
        Assert.False(HudInteractionContext.CapturesWorldPointer(new InputState(), layout, false,
            guidanceVisible: false, onboarding: null));
        Assert.True(OnboardingPresentation.Resolve(layout, 0).Panel.Contains(outside));
        Assert.False(bar.Contains(outside));
    }

    [Theory]
    [InlineData(1280, 720, 96)]
    [InlineData(1920, 1080, 144)]
    [InlineData(3840, 2160, 192)]
    public void ConveyorReasonHasTwoLinesSeparateFromControls(int width, int height, uint dpi)
    {
        using var device = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = EarlyGameGuidanceTests.Snapshot(0);
        var viewport = new RecordingContext { Width = width, Height = height };
        var layout = GameplayHudLayout.Create(width, height, dpi);
        var ux = default(PreAlphaUxView) with
        {
            Placement = new(PlacementContextState.Invalid, "CONVEYOR",
                "SUPPORT BLOCKS LOADING LANE / MOVE ROUTE",
                "DRAW ROUTE / TIER 0 / TAB BEND / T TIER / RMB CANCEL",
                SessionId: snapshot.SessionId, Tick: snapshot.Tick)
        };
        renderer.Render(viewport, new RtsCamera(), snapshot, default,
            RtsInformationLayerView.Empty, CombatGroupOverviewView.Empty, dpi,
            preAlphaUx: ux, presentationTime: TimeSpan.FromSeconds(1));
        var bounds = renderer.LastGuidanceBounds;
        float line = UiFontMetrics.Default.Description.LineHeight / UiFontMetrics.Default.Description.PixelSize * renderer.LastGuidanceTextSize;
        Assert.True(bounds.Height >= line * 3);
        Assert.False(bounds.Intersects(layout.SecondaryView));
        Assert.True(renderer.LastGuidanceVertexCount > 0);
    }

    [Fact]
    public void GameplayLabelsRenderThroughTheNormalHudWithoutDevelopmentMetrics()
    {
        using var device = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = EarlyGameGuidanceTests.Snapshot(0);
        var viewport = new RecordingContext { Width = 1600, Height = 900 };
        var camera = SameTypeSelectionTests.Camera();
        var draw = new DebugDraw { Enabled = true };
        draw.Label(Vector3.Zero, "OUTPUT SNAPPED", Vector4.One);
        draw.Label(new(10_000, 0, 10_000), "OFFSCREEN", Vector4.One);
        renderer.Render(viewport, camera, snapshot, default, RtsInformationLayerView.Empty,
            CombatGroupOverviewView.Empty, 96, gameplayOverlay: draw);
        Assert.Equal(1, renderer.LastWorldLabels);
        renderer.Render(viewport, camera, snapshot, default, RtsInformationLayerView.Empty,
            CombatGroupOverviewView.Empty, 96, preAlphaUx: default(PreAlphaUxView) with { Mode = PreAlphaUxMode.Paused },
            gameplayOverlay: draw);
        Assert.Equal(0, renderer.LastWorldLabels);
    }

    [Fact]
    public void GameplayLabelsLeaveTheNotificationsReadable()
    {
        using var device = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = VisualReferenceScene.Create(VisualReferenceSceneKind.ConveyorModules,
            CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create())).Snapshot;
        var viewport = new RecordingContext { Width = 1600, Height = 900 };
        var camera = SameTypeSelectionTests.Camera();
        var card = ActionableAlertLayout.Resolve(snapshot, GameplayHudLayout.Create(1600, 900, 96)).PaintedBounds;
        Assert.False(card.IsEmpty);
        Vector3 behind = Enumerable.Range(0, 400 * 400).Select(index => new Vector3(index % 400 - 200, 0, index / 400 - 200))
            .First(point => camera.WorldToScreen(point, 1600, 900) is { IsVisible: true } screen && card.Contains(screen.Position));
        var draw = new DebugDraw { Enabled = true };
        draw.Label(behind, "IN / OUT", Vector4.One);
        renderer.Render(viewport, camera, snapshot, default, RtsInformationLayerView.Empty,
            CombatGroupOverviewView.Empty, 96, gameplayOverlay: draw);
        Assert.Equal(0, renderer.LastWorldLabels);
    }

    [Fact]
    public void PointerDoesNotDrawAnAdditionalMouseCursor()
    {
        using var device = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = EarlyGameGuidanceTests.Snapshot(0);
        var context = new RecordingContext();
        var camera = new RtsCamera();
        renderer.Render(context, camera, snapshot, default, RtsInformationLayerView.Empty,
            CombatGroupOverviewView.Empty, 96);
        int withoutPointer = renderer.LastRenderedVertexCount;
        renderer.Render(context, camera, snapshot, default, RtsInformationLayerView.Empty with
        { HasPointer = true, PointerPosition = new(300,300), Cursor = RtsCursorKind.Attack },
            CombatGroupOverviewView.Empty, 96);
        Assert.Equal(withoutPointer, renderer.LastRenderedVertexCount);
        Assert.True(UiTypography.Style(UiTextRole.Telemetry).Size >= 14);
    }

    [Theory]
    [InlineData(PreAlphaUxMode.Help)]
    [InlineData(PreAlphaUxMode.Paused)]
    [InlineData(PreAlphaUxMode.MatchSetup)]
    public void ModalSurfaceSuppressesGuide(PreAlphaUxMode mode)
    {
        using var device = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = EarlyGameGuidanceTests.Snapshot(0);
        renderer.Render(new RecordingContext(), new RtsCamera(), snapshot, default, RtsInformationLayerView.Empty,
            CombatGroupOverviewView.Empty, 96, preAlphaUx: Ux(new EarlyGameGuidanceController().Update(snapshot, true)) with { Mode = mode });
        Assert.Equal(0, renderer.LastGuidanceVertexCount);
    }

    [Fact]
    public void GuideCapturesPressOriginAndSessionReplacementDiscardsRenderedText()
    {
        var layout = GameplayHudLayout.Create(1600, 900, 96);
        var rect = GameplayGuidanceLayout.Resolve(layout);
        var input = new InputState();
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown,
            PlatformMouseButton.Left, (int)rect.X + 10, (int)rect.Y + 10));
        input.Apply(PlatformInputEvent.PointerMoved(800, 500));
        Assert.True(HudInteractionContext.CapturesWorldPointer(input, layout, true, guidanceVisible: true));
        Assert.False(HudInteractionContext.CapturesWorldPointer(input, layout, true, guidanceVisible: false));
        using var device = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = EarlyGameGuidanceTests.Snapshot(0);
        renderer.Render(new RecordingContext(), new RtsCamera(), EarlyGameGuidanceTests.Snapshot(0, session: 2), default,
            RtsInformationLayerView.Empty, CombatGroupOverviewView.Empty, 96,
            preAlphaUx: Ux(new EarlyGameGuidanceController().Update(snapshot, true)));
        Assert.Equal(0, renderer.LastGuidanceVertexCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActiveGuideAndPlacementWithAmountsHaveZeroWarmAllocations(bool placement)
    {
        using var device = new RetainedDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = EarlyGameGuidanceTests.Snapshot(PlayerGuidanceMilestone.CommandCore);
        var guide = new EarlyGameGuidanceController().Update(snapshot, true);
        var costs = new[] { new PlayerActionResourceAmount(ResourceIds.Steel, "Steel", 250, 80) };
        var ux = Ux(guide) with
        {
            Placement = placement ? new(PlacementContextState.MissingMaterials, "Vehicle Factory",
            "MISSING CORE MATERIALS", "REPLENISH COMMAND CORE CONSTRUCTION STOCK", costs, snapshot.SessionId, snapshot.Tick) : default
        };
        var context = new RecordingContext();
        var camera = new RtsCamera();
        var controller = new EarlyGameGuidanceController();
        for (int i = 0; i < 128; i++)
        {
            ux = ux with { Guidance = controller.Update(snapshot, true) };
            renderer.Render(context, camera, snapshot, default,
                RtsInformationLayerView.Empty, CombatGroupOverviewView.Empty, 96, preAlphaUx: ux);
        }
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 256; i++)
        {
            ux = ux with { Guidance = controller.Update(snapshot, true) };
            renderer.Render(context, camera, snapshot, default,
                RtsInformationLayerView.Empty, CombatGroupOverviewView.Empty, 96, preAlphaUx: ux);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
        Assert.True(renderer.LastGuidanceVertexCount > 0);
        Assert.Equal(1, device.BufferCount);
    }

    [Fact]
    public void HundredAnimatedRoundTripsReuseTheWarmBufferAndOwnOnlyPaintedBounds()
    {
        using var device = new RetainedDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        var snapshot = EarlyGameGuidanceTests.Snapshot(0);
        var ux = Ux(new EarlyGameGuidanceController().Update(snapshot, true));
        var context = new RecordingContext(); var camera = new RtsCamera();
        var layout = GameplayHudLayout.Create(context.Width, context.Height, 96);
        void Cycle()
        {
            for (int i = 0; i <= 16; i++)
            {
                float fraction = i <= 8 ? i / 8f : (16 - i) / 8f;
                var state = OnboardingPresentation.Resolve(layout, fraction);
                renderer.Render(context, camera, snapshot, default, RtsInformationLayerView.Empty,
                    CombatGroupOverviewView.Empty, 96, preAlphaUx: ux with { Onboarding = state });
            }
        }
        for (int i = 0; i < 128; i++) Cycle();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) Cycle();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
        Assert.Equal(1, device.BufferCount);
    }

    [Fact]
    public void AllocationChecksUseBlockingGcForAccurateThreadCounters()
    {
        // Background-GC context retirement can charge unused bytes to this
        // counter (dotnet/runtime#134724). Only this test host disables it.
        Assert.Equal(System.Runtime.GCLatencyMode.Batch, System.Runtime.GCSettings.LatencyMode);
    }

    [Fact]
    public void WarmAllocationCounterStillDetectsAllocatingFrames()
    {
        object? retained = null;
        for (int i = 0; i < 128; i++) Volatile.Write(ref retained, new byte[256]);
        _ = GC.GetAllocatedBytesForCurrentThread();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 256; i++) Volatile.Write(ref retained, new byte[256]);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(retained);
        Assert.True(allocated >= 256L * 256,
            $"The measurement missed allocating frames: {allocated} bytes.");
    }

    private static PreAlphaUxView Ux(EarlyGameGuidanceView guide) => default(PreAlphaUxView) with { ShowOnboarding = true, Guidance = guide };

    private sealed class RetainedDevice : IGraphicsDevice
    {
        public int BufferCount { get; private set; }
        public GraphicsDiagnostics Diagnostics => throw new NotSupportedException();
        public IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description) => new Pipeline(description);
        public IGraphicsBuffer CreateBuffer(GraphicsBufferDescription description) { BufferCount++; return new Buffer(description); }
        public void RenderFrame(GraphicsColor color, Action<IGraphicsCommandContext>? commands = null) { }
        public void Resize(int width, int height) { }
        public void WaitForIdle() { }
        public void Dispose() { }
    }
    private sealed class Pipeline(GraphicsPipelineDescription description) : IGraphicsPipeline
    {
        public GraphicsPipelineDescription Description => description;
        public void Dispose() { }
    }
    private sealed class Buffer(GraphicsBufferDescription description) : IGraphicsBuffer
    {
        public GraphicsBufferDescription Description => description;
        public void SetData<T>(ReadOnlySpan<T> data, int offsetInBytes = 0) where T : unmanaged { }
        public void Dispose() { }
    }
}
