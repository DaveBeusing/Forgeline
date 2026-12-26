using System.Diagnostics;
using System.Runtime.CompilerServices;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

internal static class ClientBootstrap
{
    internal static int Run(string[] args, long processEntry)
    {
        try { return RunCore(args, processEntry); }
        catch (Exception error)
        {
            // Native platform creation can fail before a surface exists.
            Console.Error.WriteLine($"[startup:platform-failed] {error}");
            _ = ClientDiagnostics.WriteCrashReport(error);
            Console.Error.Flush();
            return 1;
        }
    }

    private static int RunCore(string[] args, long processEntry)
    {
        if (!Program.TryParseArguments(args, out bool smokeTest, out int instances,
            out string? qualification, out string? settingsRoot, out bool developerNavigationDiagnostics)) return 2;
        bool menuSmoke = args.Contains("--startup-menu-smoke-test", StringComparer.OrdinalIgnoreCase);
        string? output = ArgumentValue(args, "--startup-diagnostics-output");
        Guid identity = Guid.NewGuid();
        using var platform = new WindowsPlatform();
        for (int launch = 1; ; launch++)
        {
            var diagnostics = new StartupDiagnostics(processEntry, identity, launch);
            diagnostics.Mark(StartupPhase.ProcessEntered, detail: "Managed entry; excludes runtime bootstrap");
            diagnostics.Begin(StartupPhase.Launch);
            diagnostics.Begin(StartupPhase.Run);
            using IWindow window = diagnostics.Measure(StartupPhase.Window,
                () => platform.CreateBootstrapWindow(new WindowConfiguration("FORGELINE", 1600, 900)));
            diagnostics.Mark(StartupPhase.WindowVisible);
            if (platform.BootstrapPainted(window)) diagnostics.Mark(StartupPhase.NativeBootstrapFirstFrame);
            string path = output is null ? Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "FORGELINE", "diagnostics",
                $"startup-{Environment.ProcessId}-{launch}.json") : launch == 1 ? output :
                Path.Combine(Path.GetDirectoryName(output) ?? string.Empty,
                    $"{Path.GetFileNameWithoutExtension(output)}-launch{launch}{Path.GetExtension(output)}");
            using var checkpoint = new StartupCheckpoint(diagnostics, path);
            try
            {
                int result = RunApplication(args, platform, window, diagnostics, settingsRoot,
                    smokeTest, menuSmoke, instances, qualification, launch > 1, developerNavigationDiagnostics);
                diagnostics.Finish();
                checkpoint.Flush();
                if (result != ClientApplication.RestartRequestedExitCode) return result;
            }
            catch (Exception error)
            {
                diagnostics.Mark(StartupPhase.StartupFailed, detail: error.GetType().Name);
                diagnostics.Finish(error);
                bool started = !platform.BootstrapActive(window);
                using IWindow? replacement = window.IsOpen && started ? ReplaceWindow(platform, window) : null;
                IWindow surface = replacement ?? window;
                if (surface.IsOpen) platform.UpdateBootstrap(surface, FailureText(started, error, path), failed: true);
                checkpoint.Flush();
                string? report = ClientDiagnostics.WriteCrashReport(error);
                Console.Error.WriteLine($"[startup:failed] {error}");
                Console.Error.Flush();
                if (surface.IsOpen)
                {
                    platform.UpdateBootstrap(surface, FailureText(started, error, report ?? path), failed: true);
                    // Automation records the visible failure but does not wait for user input.
                    if (!smokeTest && !menuSmoke)
                        while (PumpBootstrap(platform, surface))
                            platform.WaitForEvents(TimeSpan.FromMilliseconds(16));
                }
                return error is OperationCanceledException ? 0 : 1;
            }
        }
    }

    internal static string FailureText(bool started, Exception error, string diagnostics) =>
        (started ? "FORGELINE STOPPED AFTER AN ERROR\n" : "STARTUP FAILED\n") + error.Message +
        "\nClose this window or press Escape to exit. Diagnostics: " + diagnostics;

    /// <summary>
    /// A window that has shown a flip-model swap chain keeps its last frame and hides plain painting.
    /// A failure would look like a frozen game there, so it gets a window of its own.
    /// </summary>
    internal static IWindow ReplaceWindow(WindowsPlatform platform, IWindow window)
    {
        window.Dispose();
        return platform.CreateBootstrapWindow(new WindowConfiguration("FORGELINE", 1280, 720));
    }

    // Keep application composition and its JIT/dependency work behind native visibility.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApplication(string[] args, WindowsPlatform platform, IWindow window,
        StartupDiagnostics diagnostics, string? settingsRoot, bool smokeTest, bool menuSmoke,
        int instances, string? qualification, bool restart, bool developerNavigationDiagnostics)
    {
        platform.UpdateBootstrap(window, "LOADING SETTINGS");
        using var cancellation = new CancellationTokenSource();
        Task<ClientSettingsLoadResult> settings = Task.Factory.StartNew(() => diagnostics.Measure(
            StartupPhase.Settings, () => new ClientSettingsStore(settingsRoot).LoadCancellable(cancellation.Token)),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            while (!settings.IsCompleted)
            {
                if (!PumpBootstrap(platform, window))
                {
                    cancellation.Cancel();
                    return 0;
                }
                platform.WaitForEvents(TimeSpan.FromMilliseconds(16));
            }
            ClientSettingsLoadResult loaded = settings.GetAwaiter().GetResult();
            if (!PumpBootstrap(platform, window)) return 0;
            Console.WriteLine($"[settings:loaded] path=\"{loaded.Path}\" createdDefaults={loaded.CreatedDefaults} recoveredInvalid={loaded.RecoveredInvalidSettings}");
            if (!string.IsNullOrWhiteSpace(loaded.RecoveryMessage))
                Console.WriteLine($"[settings:recovery] {loaded.RecoveryMessage}");
            string? raw = ArgumentValue(args, "--reference-zoom");
            bool overview = string.Equals(raw, Program.OverviewZoom, StringComparison.OrdinalIgnoreCase);
            bool sweep = string.Equals(raw, Program.SweepZoom, StringComparison.OrdinalIgnoreCase);
            RtsReferenceZoom zoom = raw is not null && !overview && !sweep
                ? Enum.Parse<RtsReferenceZoom>(raw, true) : loaded.Settings.ReferenceZoom;
            platform.ConfigureBootstrap(window, loaded.Settings.CreateWindowConfiguration());
            platform.UpdateBootstrap(window, "PREPARING GRAPHICS");
            var application = new ClientApplication(platform, loaded.Settings with { ReferenceZoom = zoom, StartInOverview = overview, ZoomSweep = sweep },
                loaded.Path, diagnostics, developerNavigationDiagnostics);
            return application.Run(smokeTest, instances, qualification,
                args.Contains("--skip-splash", StringComparer.OrdinalIgnoreCase), restart, window, menuSmoke, ArgumentValue(args, "--scenario"));
        }
        finally
        {
            cancellation.Cancel();
            // Finish any in-flight file operation while still dispatching native messages.
            while (!settings.IsCompleted)
            {
                _ = platform.PumpEvents();
                Thread.Sleep(16);
            }
            try { _ = settings.GetAwaiter().GetResult(); } catch { }
        }
    }

    private static string? ArgumentValue(string[] args, string option)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], option, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    internal static bool PumpBootstrap(WindowsPlatform platform, IWindow window)
    {
        if (!window.IsOpen || !platform.PumpEvents()) return false;
        while (window.TryDequeueEvent(out _)) { }
        while (window.TryDequeueInputEvent(out PlatformInputEvent input))
        {
            if (input.Kind == PlatformInputEventKind.KeyDown && input.Key == PlatformKey.Escape)
            {
                window.RequestClose();
                return false;
            }
        }
        return window.IsOpen;
    }
}
