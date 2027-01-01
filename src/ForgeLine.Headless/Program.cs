using System.Diagnostics;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Headless;

internal static class Program
{
#if FORGELINE_DEVELOPER_TOOLS
    private static readonly JsonSerializerOptions s_reproductionJsonOptions = new() { WriteIndented = true };
#endif
    public static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine($"Scenario loading failed: {error.Message}");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        if (args is [UnitDuelCommand.Option, ..]) return RunUnitDuels(args);
        HeadlessOptions options;

        try
        {
            options =
                HeadlessOptions.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(
                exception.Message);
            WriteUsage(Console.Error);
            return 1;
        }

        if (options.ShowHelp)
        {
            WriteUsage(Console.Out);
            return 0;
        }

        var registry = options.ScenarioRoot is null ? ScenarioRegistry.Default :
            new ScenarioRegistry(options.ScenarioRoot, ScenarioRegistry.Default.Descriptors);

#if FORGELINE_DEVELOPER_TOOLS
        if (options.DeveloperPresetInput is { } presetPath)
        {
            if (!DeveloperToolsCapability.Current.IsCompiled)
                throw new InvalidOperationException("Developer preset capability is unavailable in this build.");
            DeveloperPresetDocument preset = DeveloperPresetCodec.Deserialize(ReadBoundedPreset(presetPath), registry.Resolve);
            var metadata = preset.Profile.Metadata;
            if (options.ScenarioWasSpecified && options.ScenarioKey != metadata.CompositionKey)
                throw new ArgumentException("--scenario conflicts with the preset's registered base scenario.");
            if (options.ProfileWasSpecified && options.Profile != metadata.Profile)
                throw new ArgumentException("--profile conflicts with the preset's base profile.");
            if (options.SeedWasSpecified && options.Seed != metadata.Seed)
                throw new ArgumentException("--seed conflicts with the preset's seed.");
            _ = DeveloperPresetCodec.ValidateAndBuildPlan(preset.Profile, registry.Resolve);
            options = options with
            {
                Scenario = HeadlessScenarioKind.Match,
                ScenarioKey = metadata.CompositionKey,
                Profile = metadata.Profile,
                Seed = metadata.Seed,
                DeveloperPreset = preset
            };
        }
#endif

        GeneratedMapPackage? generated = options.GeneratedMap is null ? null :
            GeneratedMapPackage.Load(options.GeneratedMap, options.GeneratedAssetSha256!, options.GeneratedManifestSha256);
        Func<string, MatchComposition> resolver = key => generated is not null && key == generated.CompositionKey
            ? generated.CreateComposition() : registry.Resolve(key);
        if (generated is not null) options = options with { ScenarioKey = generated.CompositionKey };

        using var shutdown =
            new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler =
            (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                shutdown.Cancel();
            };

        Console.CancelKeyPress +=
            cancelHandler;

        try
        {
            if (options.LoadInput is not null)
                return ValidateSaveRecovery(options.LoadInput, resolver, shutdown.Token);
            if (options.ReplayInput is not null)
                return ValidateReplayPlayback(options.ReplayInput, resolver, shutdown.Token);

            return options.Scenario switch
            {
                HeadlessScenarioKind.Lightweight =>
                    RunLightweight(
                        options,
                        shutdown.Token),
                HeadlessScenarioKind.Match =>
                    RunMatch(
                        options, registry, resolver,
                        shutdown.Token),
                _ =>
                    throw new InvalidOperationException(
                        $"Unsupported headless scenario '{options.Scenario}'.")
            };
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            Console.Error.WriteLine("Headless execution cancelled.");
            return 2;
        }
        finally
        {
            Console.CancelKeyPress -=
                cancelHandler;
        }
    }

    private static int RunUnitDuels(string[] args)
    {
        using var shutdown = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, eventArgs) => { eventArgs.Cancel = true; shutdown.Cancel(); };
        Console.CancelKeyPress += cancel;
        try { return UnitDuelCommand.Run(args, shutdown.Token); }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            Console.Error.WriteLine("Headless execution cancelled.");
            return 2;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static int RunLightweight(
        HeadlessOptions options,
        CancellationToken cancellationToken)
    {
        var simulation =
            new SimulationCoordinator(
                options.TickRate,
                options.Seed,
                initialEntityCapacity:
                    Math.Max(
                        256,
                        options.EntityCount),
                diagnosticsOptions:
                    new SimulationDiagnosticsOptions
                    {
                        Enabled =
                            options.DiagnosticsOutput is not null
                    });

        PopulateLightweightEntities(
            simulation,
            options.EntityCount);

        var stopwatch =
            Stopwatch.StartNew();
        ulong executedTicks =
            simulation.RunTicks(
                options.TickCount,
                cancellationToken);
        stopwatch.Stop();

        HeadlessDiagnosticsReport report =
            HeadlessDiagnosticsReport.Create(
                options,
                executedTicks,
                stopwatch.Elapsed,
                simulation);

        Console.WriteLine(
            $"ForgeLine headless completed {executedTicks} ticks " +
            $"at logical {options.TickRate} Hz with seed {options.Seed}.");
        Console.WriteLine(
            $"Elapsed: {report.ElapsedMilliseconds:F3} ms; " +
            $"throughput: {report.ThroughputTicksPerSecond:F0} ticks/s; " +
            $"entities: {simulation.Entities.EntityCount}; " +
            $"pending commands: {simulation.PendingCommandCount}.");

        if (options.DiagnosticsOutput is not null)
        {
            report.Write(
                options.DiagnosticsOutput);
            Console.WriteLine(
                $"Diagnostics report: {Path.GetFullPath(options.DiagnosticsOutput)}");
        }

        return cancellationToken.IsCancellationRequested
            ? 2
            : 0;
    }

    private static int RunMatch(
        HeadlessOptions options, ScenarioRegistry registry, Func<string, MatchComposition> resolver,
        CancellationToken cancellationToken)
    {
#if FORGELINE_DEVELOPER_TOOLS
        DeveloperRestartPlan? presetPlan = options.DeveloperPreset is { } selectedPreset
            ? DeveloperPresetCodec.ValidateAndBuildPlan(selectedPreset.Profile, registry.Resolve) : null;
        MatchScenarioSettings settings = presetPlan?.Settings.Scenario ?? CentralDivideScenario.CreateSettings(options.Profile);
#else
        MatchScenarioSettings settings = CentralDivideScenario.CreateSettings(options.Profile);
#endif
        var pacingThresholds = PacingBenchmarkReport.ReadThresholds(options.PacingThresholdsInput);
        var reports =
            new List<MatchExecutionReport>(
                options.MatchCount);
        var telemetryMatches =
            new List<GameplayTelemetryMatch>(
                options.MatchCount);
        var overallStopwatch =
            Stopwatch.StartNew();
        bool terminalFailure = false;

        for (int matchIndex = 0;
             matchIndex < options.MatchCount &&
             !cancellationToken.IsCancellationRequested;
             matchIndex++)
        {
            ulong matchSeed =
                checked(
                    options.Seed +
                    (ulong)matchIndex);
            MatchComposition composition = resolver(options.ScenarioKey);
#if FORGELINE_DEVELOPER_TOOLS
            MatchRuntimeSettings runtimeSettings = presetPlan is not null
                ? presetPlan.Settings with
                {
                    Composition = composition,
                    EnableDiagnostics = true,
                    EnableDebugCapture = options.DiagnosticsOutput is not null || options.SaveOutput is not null || options.ReplayOutput is not null
                }
                : CentralDivideScenario.CreateHeadless(settings.Profile, matchSeed, enableDiagnostics: true,
                    enableDebugCapture: options.DiagnosticsOutput is not null || options.SaveOutput is not null || options.ReplayOutput is not null,
                    composition: composition) with { Scenario = settings };
#else
            MatchRuntimeSettings runtimeSettings = CentralDivideScenario.CreateHeadless(settings.Profile, matchSeed,
                enableDiagnostics: true,
                enableDebugCapture: options.DiagnosticsOutput is not null || options.SaveOutput is not null || options.ReplayOutput is not null,
                composition: composition) with { Scenario = settings };
#endif
            using MatchRuntime scenario =
                CentralDivideScenario.Create(
                    runtimeSettings,
                    cancellationToken);
            if (options.DebriefOutput is not null && !scenario.MatchConfiguration.Participants.Any(p => p.Player.Value == options.DebriefPlayer))
                throw new ArgumentException("The requested debrief player is not a configured participant.");
            GameplayTelemetryCollector? telemetry =
                options.TelemetryOutput is not null
                    ? new GameplayTelemetryCollector(
                        scenario, captureDecisionBenchmarks: true)
                    : null;
            SkirmishProgressionDiagnostics? progression = null;
            if (options.DiagnosticsOutput is not null)
            {
                progression = new SkirmishProgressionDiagnostics(
                    scenario.Inventories,
                    scenario.Services.UnitDefinitions,
                    settings.OpponentConfigurations.ToDictionary(
                        pair => new PlayerId(pair.Key), pair => pair.Value),
                    scenario.Intelligence,
                    scenario.Opponents);
                scenario.Simulation.RegisterSystem(progression);
            }

            var matchStopwatch =
                Stopwatch.StartNew();
            ulong executedTicks = 0;

            while (executedTicks < options.TickCount &&
                   !cancellationToken.IsCancellationRequested &&
                   !scenario.GetMatchState().HasResult)
            {
                try { scenario.Simulation.AdvanceOneTick(); }
                catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or ArgumentException)
                {
                    if (options.TelemetryOutput is { } output)
                    {
                        try { PacingBenchmarkReport.WriteFailure(output + ".failure.json", options, matchSeed,
                            telemetry?.CaptureDecisionObservation(), error); }
                        catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException)
                        { Console.Error.WriteLine($"Pacing failure report could not be written: {writeError.Message}"); }
                    }
                    throw new InvalidOperationException("Headless simulation failed: " + error.Message, error);
                }
                executedTicks++;
                telemetry?.Observe();
            }

            if (!cancellationToken.IsCancellationRequested &&
                scenario.GetMatchState().HasResult &&
                !scenario.GetMatchState().IsCompleted)
            {
                FinalizeHeadlessMatch(
                    scenario);
            }

            matchStopwatch.Stop();

            MatchExecutionReport report =
                MatchExecutionReport.Capture(
                    matchIndex + 1,
                    matchSeed,
                    executedTicks,
                    matchStopwatch.Elapsed,
                    scenario);
            reports.Add(report);

            if (options.DebriefOutput is { } debriefOutput)
            {
                MatchDebriefSerializer.Write(debriefOutput, MatchDebriefCapture.Capture(scenario, scenario.MatchConfiguration.Participants.First(p => p.Player.Value == options.DebriefPlayer).Player));
                Console.WriteLine("Player debrief: " + Path.GetFullPath(debriefOutput));
            }

            if (telemetry is not null)
            {
                GameplayTelemetrySnapshot snapshot =
                    telemetry.Capture();
                telemetryMatches.Add(
                    new GameplayTelemetryMatch(
                        matchIndex + 1,
                        matchSeed,
                        snapshot));
                WriteTelemetrySummary(
                    snapshot);
            }

            Console.WriteLine(
                $"Match {report.MatchIndex}/{options.MatchCount}: " +
                $"status={report.MatchStatus}; lifecycle={report.Lifecycle.Phase}; " +
                $"outcome={report.Lifecycle.Outcome}; reason={report.Lifecycle.TerminationReason}; " +
                $"winner={report.Winner}; ticks={report.ExecutedTicks}; logical={report.LogicalSeconds:F1}s; " +
                $"elapsed={report.ElapsedMilliseconds:F1}ms; " +
                $"avgTick={report.AverageTickMilliseconds:F3}ms; " +
                $"maxTick={report.MaximumTickMilliseconds:F3}ms; " +
                $"allocated={report.AllocatedBytes} bytes.");
            Console.WriteLine(
                $"Integrated metrics: cargoDelivered={report.DeliveredCargoQuantity:F1}; " +
                $"cargoCompleted={report.CompletedCargoOrders}; cargoFailed={report.FailedCargoOrders}; " +
                $"routeFailures={report.RouteFailures}; " +
                $"supplyFuel={report.TotalFuelTransferred:F1}; " +
                $"supplyAmmo={report.TotalAmmunitionTransferred:F1}; " +
                $"artilleryShots={report.TotalArtilleryShots}; " +
                $"artilleryImpacts={report.TotalArtilleryImpacts}; " +
                $"participants={report.Participants.Count}.");

            foreach (var participant in report.Participants)
                WriteSideSummary($"player:{participant.Player}", participant);

            if (progression is not null && options.DiagnosticsOutput is not null)
            {
                SkirmishProgressionReport.Write(
                    options.DiagnosticsOutput, options.Profile, matchIndex + 1,
                    matchSeed, executedTicks, scenario.GetMatchState(), progression);
                WriteDistributionSummary(scenario);
            }

            if (options.SaveOutput is not null)
            {
                MatchSaveData save =
                    MatchPersistenceService.CaptureSave(
                        scenario);
                MatchPersistenceSerializer.WriteSave(
                    options.SaveOutput,
                    save);
                Console.WriteLine(
                    $"Match save: {Path.GetFullPath(options.SaveOutput)}");
            }

            if (options.ReplayOutput is not null)
            {
                MatchReplayData replay =
                    MatchPersistenceService.CaptureReplay(
                        scenario);
                MatchPersistenceSerializer.WriteReplay(
                    options.ReplayOutput,
                    replay);
                Console.WriteLine(
                    $"Match replay: {Path.GetFullPath(options.ReplayOutput)}");
            }

            if (options.RequireTerminal &&
                !scenario.GetMatchState().IsCompleted)
            {
                terminalFailure = true;
                Console.Error.WriteLine(
                    $"Match {report.MatchIndex} did not complete its lifecycle within {options.TickCount} ticks.");
                break;
            }
        }

        overallStopwatch.Stop();

#if FORGELINE_DEVELOPER_TOOLS
        if (options.ReproductionOutput is { } reproductionOutput && options.DeveloperPreset is { } usedPreset)
            WriteReproductionIdentity(reproductionOutput, options, usedPreset);
#endif

        var overallReport =
            MatchHeadlessReport.Create(
                options,
                overallStopwatch.Elapsed,
                reports);

        if (options.DiagnosticsOutput is not null)
        {
            overallReport.Write(
                options.DiagnosticsOutput);
            Console.WriteLine(
                $"Diagnostics report: {Path.GetFullPath(options.DiagnosticsOutput)}");
        }

        if (options.TelemetryOutput is not null)
        {
            GameplayTelemetryBatchReport telemetryReport =
                GameplayTelemetryBatchReport.Create(
                    options,
                    telemetryMatches, pacingThresholds, cancellationToken.IsCancellationRequested);
            telemetryReport.Write(
                options.TelemetryOutput);
            Console.WriteLine(
                $"Gameplay telemetry report: {Path.GetFullPath(options.TelemetryOutput)}");

            if (telemetryReport.Comparison.Count > 0)
            {
                Console.WriteLine(
                    $"Gameplay telemetry comparison: {telemetryReport.Comparison.Count} comparable metric series.");
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return 2;
        }

        return terminalFailure
            ? 3
            : 0;
    }

    private static int ValidateSaveRecovery(
        string path, Func<string, MatchComposition> resolver, CancellationToken cancellationToken)
    {
        try
        {
            MatchSaveData save =
                MatchPersistenceSerializer.ReadSave(
                    path);
#if FORGELINE_DEVELOPER_TOOLS
            bool developerData = save.Configuration.DeveloperInitialProfile is not null || save.DeveloperModified ||
                save.ParameterChanges is not null || save.Commands.Any(command => command.Kind == ReplayCommandKind.DeveloperAction || command.DeveloperPayload is not null);
            using MatchRuntime restored = developerData
                ? MatchPersistenceService.RestoreDeveloper(save, DeveloperToolsCapability.Current, resolver, cancellationToken: cancellationToken)
                : MatchPersistenceService.RestoreCancellable(save, cancellationToken, resolveComposition: resolver);
#else
            using MatchRuntime restored = MatchPersistenceService.RestoreCancellable(save, cancellationToken, resolveComposition: resolver);
#endif
            MatchAuthoritativeSnapshot state =
                MatchAuthoritativeSnapshot.Capture(
                    restored);

            Console.WriteLine(
                $"Save recovery validated: tick={state.Tick}; rng={state.RandomState}; state={state.ComputeSha256()}.");
            return 0;
        }
        catch (MatchPersistenceException exception)
        {
            Console.Error.WriteLine(
                $"Save recovery failed ({exception.Reason}): {exception.Message}");
            return 4;
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine(
                $"Save recovery failed: {exception.Message}");
            return 4;
        }
    }

    private static int ValidateReplayPlayback(
        string path, Func<string, MatchComposition> resolver, CancellationToken cancellationToken)
    {
        try
        {
            MatchReplayData replay =
                MatchPersistenceSerializer.ReadReplay(
                    path);
#if FORGELINE_DEVELOPER_TOOLS
            bool developerData = replay.Configuration.DeveloperInitialProfile is not null || replay.DeveloperModified ||
                replay.ParameterChanges is not null || replay.Commands.Any(command => command.Kind == ReplayCommandKind.DeveloperAction || command.DeveloperPayload is not null);
            using MatchRuntime playback = developerData
                ? MatchPersistenceService.PlayDeveloperReplayCancellable(replay, DeveloperToolsCapability.Current, cancellationToken, resolveComposition: resolver)
                : MatchPersistenceService.PlayReplayCancellable(replay, cancellationToken, resolveComposition: resolver);
#else
            using MatchRuntime playback = MatchPersistenceService.PlayReplayCancellable(replay, cancellationToken, resolveComposition: resolver);
#endif
            MatchAuthoritativeSnapshot state =
                MatchAuthoritativeSnapshot.Capture(
                    playback);

            Console.WriteLine(
                $"Replay validated: tick={state.Tick}; rng={state.RandomState}; state={state.ComputeSha256()}.");
            return 0;
        }
        catch (MatchPersistenceException exception)
        {
            Console.Error.WriteLine(
                $"Replay validation failed ({exception.Reason}): {exception.Message}");
            return 4;
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine(
                $"Replay validation failed: {exception.Message}");
            return 4;
        }
    }

#if FORGELINE_DEVELOPER_TOOLS
    private static byte[] ReadBoundedPreset(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > DeveloperPresetCodec.MaximumDocumentBytes)
            throw new DeveloperPresetException(DeveloperFailureReason.InvalidValue, "Preset file must be between 1 byte and 64 KiB.");
        var bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("Preset file changed while it was read.");
        return bytes;
    }

    private static void WriteReproductionIdentity(string path, HeadlessOptions options, DeveloperPresetDocument preset)
    {
        var metadata = preset.Profile.Metadata;
        var output = new
        {
            SchemaVersion = 1,
            ReproductionId = options.ReproductionId,
            PresetKey = preset.Key,
            PresetSchema = preset.SchemaVersion,
            BuildRevision = preset.BuildRevision,
            BaseScenarioKey = metadata.CompositionKey,
            BaseScenarioIdentity = metadata.BaseIdentity,
            BaseProfile = metadata.Profile.ToString(),
            Seed = metadata.Seed,
            Participants = metadata.Participants.Select(participant => new
            {
                PlayerId = participant.Player.Value, FactionId = participant.Faction.Value,
                participant.StartIndex, participant.IsComputerControlled
            }).ToArray(),
            InitialOverrides = preset.Profile.Parameters.Select(parameter =>
            {
                _ = DeveloperGameplayTuningSchema.TryGet(parameter.Id, out var descriptor);
                return new
                {
                    Key = descriptor.Contract.Key,
                    Kind = parameter.Value.Kind.ToString(),
                    Scope = parameter.Target.Kind == DeveloperTargetKinds.Global ? "global" : "player",
                    PlayerId = parameter.Target.Kind == DeveloperTargetKinds.Player ? parameter.Target.Player.Value : (ulong?)null,
                    Value = parameter.Value.Kind switch
                    {
                        DeveloperValueKind.Boolean => (object)parameter.Value.AsBoolean(),
                        DeveloperValueKind.UnsignedNumber => parameter.Value.AsUInt32(),
                        DeveloperValueKind.RealNumber => parameter.Value.AsDouble(),
                        _ => throw new InvalidOperationException("Unsupported reproduction value kind.")
                    }
                };
            }).ToArray(),
            ReplayOutputIncluded = options.ReplayOutput is not null
        };
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(fullPath, JsonSerializer.Serialize(output, s_reproductionJsonOptions));
        Console.WriteLine($"Reproduction identity: {Path.GetFileName(fullPath)} ({options.ReproductionId}).");
    }
#endif

    private static void FinalizeHeadlessMatch(
        MatchRuntime scenario)
    {
        MatchParticipantConfiguration participant =
            scenario.MatchConfiguration.Participants[0];
        var command =
            new EndMatchCommand(
                participant.Player,
                scenario.BattlefieldRuntime.MatchStateEntity,
                scenario.Simulation.CurrentTick);

        scenario.Simulation.ExecuteControlCommand(
            command);

        if (!command.Accepted)
        {
            throw new InvalidOperationException(
                "Headless match result could not transition to the completed lifecycle state.");
        }
    }

    private static void WriteDistributionSummary(MatchRuntime scenario)
    {
        const int maximumRequests = 128;
        IReadOnlyList<LogisticsTransportRequestReadModel> requests =
            scenario.AutomatedDistribution.LastDebugSnapshot.Requests;
        Console.WriteLine($"Distribution: requests={requests.Count}; omitted={Math.Max(0, requests.Count - maximumRequests)}.");
        foreach (LogisticsTransportRequestReadModel request in requests.Take(maximumRequests))
        {
            bool hasPolicy = scenario.Simulation.Entities.TryGetComponent(
                request.PolicyEntity, out LogisticsStockPolicy policy);
            bool hasBuilding = hasPolicy && scenario.Simulation.Entities.HasComponent<CompletedBuilding>(policy.TargetEntity);
            CompletedBuilding building = hasBuilding
                ? scenario.Simulation.Entities.GetComponent<CompletedBuilding>(policy.TargetEntity) : default;
            Console.WriteLine(
                $"Distribution request: id={request.RequestId}; player={building.Owner}; target={policy.TargetEntity}; " +
                $"building={building.BuildingId}; resource={request.ResourceId}; state={request.State}; reason={request.FailureReason}; " +
                $"quantity={request.RequestedQuantity:F3}; reserved={request.ReservedQuantity:F3}; attempts={request.AttemptCount}; " +
                $"created={request.CreatedAtTick.Value}; changed={request.StateChangedAtTick.Value}; truck={request.AssignedTruck}; " +
                $"minimum={policy.DesiredMinimum:F1}; targetStock={policy.DesiredTarget:F1}.");
        }
    }

    private static void WriteSideSummary(
        string label,
        MatchParticipantReport side)
    {
        if (!side.StrategyAssessmentAvailable)
        {
            Console.WriteLine($"{label}: state={side.StrategicState}; goal={side.ActiveGoal}; assessment=unavailable; " +
                $"rifle={side.RifleSquads}; machineGun={side.MachineGunTeams}; scout={side.Scouts}; tank={side.MainBattleTanks}; " +
                $"artillery={side.MobileArtillery}; cargo={side.CargoTrucks}; supply={side.SupplyTrucks}; " +
                $"depots={side.SupplyDepots}; radar={side.Radars}; resupplyOrders={side.ActiveResupplyOrders}; " +
                $"production=({side.UnitProductionSummary}).");
            return;
        }
        Console.WriteLine(
            $"{label}: state={side.StrategicState}; goal={side.ActiveGoal}; " +
            $"units={side.TotalUnits}/combat={side.CombatUnits}; " +
            $"rifle={side.RifleSquads}; machineGun={side.MachineGunTeams}; scout={side.Scouts}; tank={side.MainBattleTanks}; " +
            $"artillery={side.MobileArtillery}; cargo={side.CargoTrucks}; supply={side.SupplyTrucks}; " +
            $"facilities={side.UnitProductionFacilities}; depots={side.SupplyDepots}; radar={side.Radars}; " +
            $"steel={side.Steel:F1}; fuel={side.Fuel:F1}; electronics={side.Electronics:F1}; ammo={side.Ammunition:F1}; " +
            $"minimumSupply={side.MinimumSupply:F3}; resupplyOrders={side.ActiveResupplyOrders}; " +
            $"production=({side.UnitProductionSummary}).");
    }

    private static void WriteTelemetrySummary(
        GameplayTelemetrySnapshot snapshot)
    {
        GameplayMetric? duration =
            snapshot.Metrics.FirstOrDefault(
                static metric =>
                    metric.Name ==
                    GameplayMetricNames.MatchDurationSeconds &&
                    metric.Owner ==
                    "match");
        GameplayMetric? damage =
            snapshot.Metrics.FirstOrDefault(
                static metric =>
                    metric.Name ==
                    GameplayMetricNames.CombatDamageApplied &&
                    metric.Owner ==
                    "match");
        GameplayMetric? cargo =
            snapshot.Metrics.FirstOrDefault(
                static metric =>
                    metric.Name ==
                    GameplayMetricNames.CargoDeliveredQuantity &&
                    metric.Owner ==
                    "match");

        Console.WriteLine(
            $"Gameplay telemetry: ticks={snapshot.ObservedTicks}; " +
            $"duration={duration?.Value ?? 0.0:F1}s; " +
            $"damage={damage?.Value ?? 0.0:F1}; " +
            $"cargoDelivered={cargo?.Value ?? 0.0:F1}; " +
            $"milestones={snapshot.Milestones.Count}.");

        for (int index = 0;
             index < snapshot.Debug.Objectives.Count;
             index++)
        {
            GameplayObjectiveDebugSummary objective =
                snapshot.Debug.Objectives[index];
            Console.WriteLine(
                $"Objective summary: player={objective.Player}; " +
                $"state={objective.StrategicState}; goal={objective.ActiveGoal}.");
        }
    }

    private static void PopulateLightweightEntities(
        SimulationCoordinator simulation,
        int entityCount)
    {
        for (int index = 0;
             index < entityCount;
             index++)
        {
            EntityId entity =
                simulation.Entities.CreateEntity();
            simulation.Entities.AddComponent(
                entity,
                new HeadlessEntityMarker(index));
        }
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("ForgeLine.Headless");
        writer.WriteLine("  --scenario <lightweight|central-divide|split-basin|central-divide-settled|split-basin-settled|central-divide-composed|split-basin-composed|central-divide-fields|split-basin-fields|registered composition key>");
        writer.WriteLine("                               Scenario to execute (default: lightweight).");
        writer.WriteLine("  --scenario-root <path>         Registered compiled-map root (default: executable/maps).");
        writer.WriteLine("  --generated-map <directory>   Opt in to a validated generated map package.");
        writer.WriteLine("  --generated-asset-sha256 <sha> Host asset content signature (required for generated maps).");
        writer.WriteLine("  --generated-manifest-sha256 <sha> Optional expected package identity.");
        writer.WriteLine("  --profile <gameplay|validation>");
        writer.WriteLine("                               Match balance profile (default: gameplay).");
#if FORGELINE_DEVELOPER_TOOLS
        writer.WriteLine("  --preset-input <path>        Load a validated Developer start-profile JSON.");
        writer.WriteLine("  --reproduction-id <id>       Label a reproduction manifest (requires preset input).");
        writer.WriteLine("  --reproduction-output <path> Write a path-free reproduction identity manifest.");
#endif
        writer.WriteLine("  --ticks <count>              Ticks to execute, or maximum ticks per match (default: 1000).");
        writer.WriteLine("  --seed <value>               Deterministic simulation seed (default: 1).");
        writer.WriteLine("  --tick-rate <hz>             Logical simulation tick rate (default: 20).");
        writer.WriteLine("  --entities <count>           Lightweight scenario entity count.");
        writer.WriteLine("  --matches <count>            Fresh match matches to execute (default: 1).");
        writer.WriteLine("  --require-terminal           Fail if a match does not end within the tick budget.");
        writer.WriteLine("  --diagnostics-output <path>  Write a structured JSON diagnostics report.");
        writer.WriteLine("  --debrief-output <path>      Write one bounded player-scoped first/latest match summary.");
        writer.WriteLine("  --debrief-player <id>        Configured summary owner (default 1); requires --debrief-output.");
        writer.WriteLine("  --telemetry-output <path>    Write observational gameplay telemetry and batch aggregates.");
        writer.WriteLine("  --telemetry-baseline <path>  Compare telemetry aggregates with a prior telemetry report.");
        writer.WriteLine("  --pacing-thresholds <json>  Advisory logical-time pacing limits; requires telemetry output.");
        writer.WriteLine("  --save-output <path>         Write a versioned match save after one match.");
        writer.WriteLine("  --replay-output <path>       Write a deterministic command replay after one match.");
        writer.WriteLine("  --load-input <path>          Validate and reconstruct a saved match, then exit.");
        writer.WriteLine("  --replay-input <path>        Play and validate a replay, then exit.");
        writer.WriteLine("  --unit-duels <folder>        Compare all units at equal cost and write a table, then exit. Must come first.");
        writer.WriteLine("                               Can be followed by --duel-seeds <n>, --duel-units <a,b,...> and --duel-workers <n>.");
        writer.WriteLine("  --help, -h                   Show this help.");
    }

    private readonly record struct HeadlessEntityMarker(int Index);
}
