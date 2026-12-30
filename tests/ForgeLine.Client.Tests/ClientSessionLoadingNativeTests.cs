using System.Diagnostics;
using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Client.Tests;

[Collection("Exclusive native and timing qualification")]
public sealed class ClientSessionLoadingNativeTests
{
    [Fact]
    public void CancelDuringQueuedGraphicsContinuationStopsTheOriginalOwnerBeforeSessionDisposal()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Session Cancellation Test", 640, 360));
        var target = new GraphicsWindowTarget(window.NativeHandle.Value, 640, 360, false);
        using var transition = new ClientFrontendRenderHost(target,
            initialSurface: ClientSessionLoadingLoop.Surface(new(ClientSessionLoadPhase.ScenarioAssembly)),
            asynchronousStartup: true);
        var timeout = Stopwatch.StartNew();
        while (!transition.HasPresentedFrame)
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(30));
            Assert.True(platform.PumpEvents());
            transition.ThrowIfFaulted();
            platform.WaitForEvents(TimeSpan.FromMilliseconds(16));
        }
        using ClientLoadedSession loaded = ClientSessionFactory.CreateOwned(
            ClientSessionRequest.NewGame(947), _ => { }, TestContext.Current.CancellationToken);
        var cameraSettings = new ClientUserSettings().CreateCameraSettings(new Vector3(700, 0, 1500));
        using var renderer = new ClientRenderHost(target, loaded.Runtime.Terrain,
            new PresentationSnapshotBuffer(), cameraSettings, asynchronousStartup: true, transitionHost: transition);
        renderer.RequestStop();
        while (renderer.IsExecutionThreadAlive)
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(30));
            Assert.True(platform.PumpEvents());
            platform.WaitForEvents(TimeSpan.FromMilliseconds(16));
        }
        renderer.ThrowIfFaulted();
        Assert.False(transition.ExecutionThread.IsAlive);
        Assert.False(renderer.HasPresentedGameplayFrame);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LoadingPresentationDoesNotActivateGameplayBeforeVerifiedSnapshotPresentation(bool diagnosticsEnabled)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Session Loading Test", 640, 360));
        using var release = new ManualResetEventSlim();
        var diagnostics = diagnosticsEnabled
            ? new StartupDiagnostics(Stopwatch.GetTimestamp(), Guid.NewGuid(), 1) : StartupDiagnostics.Disabled;
        diagnostics.BeginSession();
        var target = new GraphicsWindowTarget(window.NativeHandle.Value, 640, 360, false);
        using var transition = new ClientFrontendRenderHost(target,
            initialSurface: ClientSessionLoadingLoop.Surface(new(ClientSessionLoadPhase.ScenarioAssembly)),
            asynchronousStartup: true);
        using var coordinator = new ClientSessionLoadingCoordinator<ClientLoadedSession>((token, report) =>
        {
            release.Wait(token);
            return ClientSessionFactory.CreateOwned(ClientSessionRequest.NewGame(947), report, token);
        }, TestContext.Current.CancellationToken);
        var timeout = Stopwatch.StartNew();
        int presentedPumps = 0;
        bool Pump()
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(30), "Native session handoff timed out.");
            return platform.PumpEvents() && window.IsOpen;
        }
        Assert.True(ClientSessionLoadingLoop.Wait(coordinator, () =>
        {
            bool open = Pump(); transition.ThrowIfFaulted();
            if (transition.HasPresentedFrame && !release.IsSet && ++presentedPumps == 10)
            {
                Assert.False(coordinator.Completed);
                Assert.Equal(StartupReadiness.Pending, diagnostics.SessionReadiness);
                release.Set();
            }
            return open;
        }, () => false, view => transition.Publish(view), () => platform.WaitForEvents(TimeSpan.FromMilliseconds(16))));
        Assert.True(coordinator.TryTake(out ClientLoadedSession? transferred));
        using ClientLoadedSession loaded = transferred!;
        MatchRuntime runtime = loaded.Runtime;
        var snapshots = new PresentationSnapshotBuffer();
        var commands = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands,
            runtime.BattlefieldRuntime.MatchStateEntity);
        var extraction = new PresentationExtractionContext(runtime, new PlayerId(1), new PresentationInteractionState(), commands);
        runtime.Simulation.AttachTickObserver(commands);
        runtime.Simulation.AttachTickObserver(new PresentationExtractor(snapshots, extraction));
        using var simulation = new ClientSimulationHost(runtime, commands, snapshots, asynchronousStartup: true);
        while (!snapshots.TryReadLatest(out _))
        {
            simulation.ThrowIfFaulted(); Assert.True(Pump());
            platform.WaitForEvents(TimeSpan.FromMilliseconds(16));
        }
        var cameraSettings = new ClientUserSettings().CreateCameraSettings(new Vector3(700, 0, 1500));
        using var renderer = new ClientRenderHost(target, runtime.Terrain, snapshots, cameraSettings,
            startup: diagnostics, asynchronousStartup: true, expectedSession: simulation.SessionId,
            transitionHost: transition);
        var camera = new RtsCamera(cameraSettings);
        ClientRenderFrame Frame(FrontendSurfaceView? frontend) => new(camera.CaptureState(),
            640, 360, false, default, default, default, FormationTemplate.Compact, [], [], [], [], Frontend: frontend);
        while (renderer.Health.CompletedFrames == 0)
        {
            Assert.True(Pump()); renderer.ThrowIfFaulted();
            renderer.Publish(Frame(ClientSessionLoadingLoop.Surface(new(ClientSessionLoadPhase.RendererReadiness))));
            platform.WaitForEvents(TimeSpan.FromMilliseconds(16));
        }
        Assert.False(renderer.HasPresentedGameplayFrame);
        Assert.Equal(StartupReadiness.Pending, diagnostics.SessionReadiness);
        Assert.True(ClientSessionLoadingLoop.WaitForPresentation(Pump, () => false,
            () => renderer.HasPresentedGameplayFrame,
            () => { renderer.ThrowIfFaulted(); simulation.ThrowIfFaulted(); renderer.Publish(Frame(null)); },
            () => platform.WaitForEvents(TimeSpan.FromMilliseconds(16)),
            () => { renderer.RequestStop(); simulation.RequestStop(); },
            () => !renderer.IsExecutionThreadAlive && !simulation.IsExecutionThreadAlive));
        Assert.True(renderer.HasPresentedGameplayFrame);
        // The player never sees the frame that runs all code for the first time.
        Assert.InRange(renderer.HiddenFramesDrawn, 1, ClientRenderHost.HiddenStartFrames);
        if (diagnosticsEnabled)
        {
            Assert.Equal(StartupReadiness.Ready, diagnostics.SessionReadiness);
            Assert.True(diagnostics.Has(StartupPhase.FirstGameplayFrame, 1));
            return;
        }
        // The same match goes on with other graphics settings.
        var quality = new RenderQualitySettings();
        foreach (RenderQualitySettings changed in (RenderQualitySettings[])
            [quality with { Quality = RenderQuality.Ultra, Shadows = DirectionalShadowQuality.Disabled },
             quality with { Quality = RenderQuality.Low, ObjectDetail = RenderQuality.Low, SurfaceDetail = false }])
        {
            int before = renderer.QualityChanges;
            Assert.True(renderer.TryApplyQuality(changed));
            timeout.Restart();
            while (renderer.QualityChanges == before) Step();
            long frames = renderer.Health.CompletedFrames;
            while (renderer.Health.CompletedFrames < frames + 3) Step();
        }
        Assert.Equal(2, renderer.QualityChanges);

        void Step()
        {
            Assert.True(Pump()); renderer.ThrowIfFaulted(); simulation.ThrowIfFaulted();
            renderer.Publish(Frame(null));
            platform.WaitForEvents(TimeSpan.FromMilliseconds(16));
        }
    }
}
