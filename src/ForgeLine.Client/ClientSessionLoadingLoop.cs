using ForgeLine.Presentation;

namespace ForgeLine.Client;

internal static class ClientSessionLoadingLoop
{
    // Cancellation keeps pumping until both owners finish, before disposal joins them.
    internal static bool WaitForPresentation(Func<bool> pumpEvents, Func<bool> cancelRequested,
        Func<bool> firstFramePresented, Action publish, Action waitForEvents,
        Action requestStop, Func<bool> ownersStopped)
    {
        bool cancelling = false;
        while (true)
        {
            if (!pumpEvents()) { requestStop(); return false; }
            if (!cancelling && cancelRequested()) { cancelling = true; requestStop(); }
            if (cancelling)
            {
                if (ownersStopped()) return false;
            }
            else
            {
                if (firstFramePresented()) return true;
                publish();
            }
            waitForEvents();
        }
    }

    internal static FrontendSurfaceView Surface(ClientSessionLoadProgress progress, bool cancelling = false, ClientLoadingBrief? brief = null)
    {
        string label = cancelling ? "CANCELLING SESSION LOAD" : progress.Phase switch
        {
            ClientSessionLoadPhase.Configuration => "VALIDATING SESSION CONFIGURATION",
            ClientSessionLoadPhase.ScenarioAssembly => "ASSEMBLING BATTLEFIELD",
            ClientSessionLoadPhase.Replay => $"RESTORING TICK {progress.CompletedTicks} / {progress.TotalTicks}",
            ClientSessionLoadPhase.HashVerification => "VERIFYING AUTHORITATIVE STATE",
            ClientSessionLoadPhase.PresentationBinding => "BINDING PRESENTATION STATE",
            ClientSessionLoadPhase.RendererReadiness => "PREPARING GAMEPLAY PRESENTATION",
            _ => "PREPARING SESSION"
        };
        return FrontendSurfaceView.Loading(label, !cancelling && progress.HasProgress, progress.Progress)
            with
            {
                LoadingState = cancelling ? FrontendLoadingVisualState.Cancelling : FrontendLoadingVisualState.Running,
                Feedback = cancelling ? "CANCELLATION REQUESTED - WAITING FOR ACTIVE WORK" : "ESC  RETURN TO MENU",
                DetailLines = Steps(progress.Phase, brief?.Restores == true),
                Info = brief?.Panel()
            };
    }

    private static FrontendDetailLineView[] Steps(ClientSessionLoadPhase now, bool restores) =>
        [.. Enum.GetValues<ClientSessionLoadPhase>()
            // Only a saved match is played back and compared.
            .Where(phase => restores || phase == now || phase is not (ClientSessionLoadPhase.Replay or ClientSessionLoadPhase.HashVerification))
            .Select(phase => new FrontendDetailLineView(phase switch
            {
                ClientSessionLoadPhase.Configuration => "CHECK THE ORDER",
                ClientSessionLoadPhase.ScenarioAssembly => "BUILD THE BATTLEFIELD",
                ClientSessionLoadPhase.Replay => "PLAY BACK THE MATCH",
                ClientSessionLoadPhase.HashVerification => "COMPARE THE RESULT",
                ClientSessionLoadPhase.PresentationBinding => "PREPARE THE VIEW",
                _ => "START THE GRAPHICS"
            }, phase < now ? "DONE" : phase == now ? "RUNNING" : "WAITING", IsFocused: phase == now, IsOn: phase < now))];

    internal static bool Wait<TSession>(ClientSessionLoadingCoordinator<TSession> coordinator,
        Func<bool> pumpEvents, Func<bool> cancelRequested, Action<FrontendSurfaceView> publish,
        Action waitForEvents, ClientLoadingBrief? brief = null) where TSession : class, IDisposable
    {
        while (true)
        {
            if (!pumpEvents()) { coordinator.Cancel(); return false; }
            if (cancelRequested()) coordinator.Cancel();
            publish(Surface(coordinator.Progress, coordinator.CancellationRequested, brief));
            if (coordinator.Completed)
            {
                if (coordinator.Failure is ClientSessionLoadingException error) throw error;
                return !coordinator.CancellationRequested;
            }
            waitForEvents();
        }
    }
}
