using System.Runtime.InteropServices;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Headless;

internal sealed record MatchHeadlessReport(
    int SchemaVersion,
    string Runtime,
    string OperatingSystem,
    string ProcessArchitecture,
    int ProcessorCount,
    string Profile,
    ulong RequestedTicksPerMatch,
    int RequestedMatches,
    double ElapsedMilliseconds,
    IReadOnlyList<MatchExecutionReport> Matches)
{
    private static readonly JsonSerializerOptions s_jsonOptions =
        new()
        {
            WriteIndented = true
        };

    public static MatchHeadlessReport Create(
        HeadlessOptions options,
        TimeSpan elapsed,
        IReadOnlyList<MatchExecutionReport> matches)
    {
        ArgumentNullException.ThrowIfNull(matches);

        return new MatchHeadlessReport(
            3,
            RuntimeInformation.FrameworkDescription,
            RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString(),
            Environment.ProcessorCount,
            options.Profile.ToString(),
            options.TickCount,
            options.MatchCount,
            elapsed.TotalMilliseconds,
            matches);
    }

    public void Write(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath =
            Path.GetFullPath(path);
        string? directory =
            Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string json =
            JsonSerializer.Serialize(
                this,
                s_jsonOptions);
        File.WriteAllText(
            fullPath,
            json);
    }
}

internal sealed record MatchExecutionReport(
    int MatchIndex,
    ulong Seed,
    ulong ExecutedTicks,
    double LogicalSeconds,
    double ElapsedMilliseconds,
    double ThroughputTicksPerSecond,
    string MatchStatus,
    ulong Winner,
    ulong CompletedAtTick,
    MatchLifecycleReport Lifecycle,
    int EntityCount,
    int PendingCommands,
    double AverageTickMilliseconds,
    double MaximumTickMilliseconds,
    long AllocatedBytes,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    SkirmishOpponentWorkMetrics OpponentWork,
    long CompletedCargoOrders,
    long FailedCargoOrders,
    long RouteFailures,
    double DeliveredCargoQuantity,
    int PendingDistributionRequests,
    long CompletedDistributionRequests,
    long FailedDistributionRequests,
    double TotalFuelTransferred,
    double TotalAmmunitionTransferred,
    ulong TotalArtilleryShots,
    ulong TotalArtilleryImpacts,
    double TotalArtilleryAmmunitionConsumed,
    IReadOnlyList<MatchParticipantReport> Participants)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OpponentDecisionDiagnostic>? OpponentDecisions { get; init; }

    public IReadOnlyList<ConveyorOwnedPiece> Conveyors { get; init; } = Array.Empty<ConveyorOwnedPiece>();
    public static MatchExecutionReport Capture(
        int matchIndex,
        ulong seed,
        ulong executedTicks,
        TimeSpan elapsed,
        MatchRuntime scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        MatchState match =
            scenario.GetMatchState();
        SimulationDiagnosticsSnapshot diagnostics =
            scenario.Simulation.Diagnostics.Capture(
                scenario.Simulation);
        double elapsedSeconds =
            elapsed.TotalSeconds;

        return new MatchExecutionReport(
            matchIndex,
            seed,
            executedTicks,
            executedTicks /
                (double)scenario.Simulation.Clock.TicksPerSecond,
            elapsed.TotalMilliseconds,
            elapsedSeconds > 0.0
                ? executedTicks / elapsedSeconds
                : 0.0,
            match.Status.ToString(),
            match.Winner.Value,
            match.CompletedAtTick.Value,
            MatchLifecycleReport.Capture(
                match),
            scenario.Simulation.Entities.EntityCount,
            scenario.Simulation.PendingCommandCount,
            diagnostics.AverageTickDuration.TotalMilliseconds,
            diagnostics.MaxTickDuration.TotalMilliseconds,
            diagnostics.ObservedAllocatedBytes,
            diagnostics.ObservedGen0Collections,
            diagnostics.ObservedGen1Collections,
            diagnostics.ObservedGen2Collections,
            scenario.Opponents.WorkMetrics,
            scenario.CargoTransport.Metrics.CompletedOrderCount,
            scenario.CargoTransport.Metrics.FailedTransportCount,
            scenario.CargoTransport.Metrics.RouteFailureCount,
            scenario.CargoTransport.Metrics.DeliveredQuantity,
            scenario.AutomatedDistribution.Metrics.PendingRequestCount,
            scenario.AutomatedDistribution.Metrics.CompletedRequestCount,
            scenario.AutomatedDistribution.Metrics.FailedRequestCount,
            scenario.BattlefieldSupply.Metrics.TotalFuelTransferred,
            scenario.BattlefieldSupply.Metrics.TotalAmmunitionTransferred,
            scenario.Artillery.Metrics.TotalShotsFired,
            scenario.Artillery.Metrics.TotalImpacts,
            scenario.Artillery.Metrics.TotalAmmunitionConsumed,
            scenario.MatchConfiguration.Participants.Select(participant =>
                CaptureSide(scenario, scenario.GetBase(participant.Player))).ToArray())
        {
            OpponentDecisions = scenario.Opponents.DebugCaptureEnabled ? scenario.Opponents.CaptureQualificationDecisions() : null,
            Conveyors=scenario.MatchConfiguration.Participants.OrderBy(p=>p.Player.Value).SelectMany(p=>
                ConveyorConstructionService.Capture(scenario.Simulation.Entities,p.Player,scenario.Inventories)).ToArray()
        };
    }

    private static MatchParticipantReport CaptureSide(
        MatchRuntime scenario,
        SkirmishStartingBase side)
    {
        SkirmishOpponentState opponent =
            scenario.GetOpponentState(
                side.Player);
        SkirmishOpponentDebugReadModel debug =
            scenario.Opponents.DebugSnapshot.SingleOrDefault(
                entry =>
                    entry.Player ==
                    side.Player);

        return new MatchParticipantReport(
            side.Player.Value,
            opponent.StrategicState.ToString(),
            opponent.ActiveGoal.ToString(),
            opponent.DecisionsTaken,
            debug.Economy.FerrousOre,
            debug.Economy.Volatiles,
            debug.Economy.Silicates,
            debug.Economy.Steel,
            debug.Economy.Fuel,
            debug.Economy.Electronics,
            debug.Economy.Ammunition,
            debug.Economy.HealthScore,
            debug.Economy.PowerGeneration,
            debug.Economy.PowerDemand,
            debug.Economy.OfflineConsumers,
            debug.Economy.ProductionFacilities,
            debug.Economy.UnitProductionFacilities,
            debug.Force.TotalUnits,
            debug.Force.CombatUnits,
            debug.Force.KnownHostileContacts,
            debug.Force.CurrentHostileContacts,
            debug.Force.AverageReadiness,
            debug.Force.MinimumSupply,
            CountActiveResupplyOrders(
                scenario,
                side.Player),
            BuildUnitProductionSummary(
                scenario,
                side.Player),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.PowerPlant),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.Extractor),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.Smelter),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.Refinery),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.ElectronicsPlant),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.LogisticsHub),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.Barracks),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.VehicleFactory),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.AmmunitionPlant),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.SupplyDepot),
            scenario.CountBuildings(
                side.Player,
                BuildingIds.Radar),
            scenario.CountUnits(
                side.Player,
                UnitIds.RifleSquad),
            scenario.CountUnits(
                side.Player,
                UnitIds.CombatEngineer),
            scenario.CountUnits(
                side.Player,
                UnitIds.MachineGunTeam),
            scenario.CountUnits(
                side.Player,
                UnitIds.ScoutVehicle),
            scenario.CountUnits(
                side.Player,
                UnitIds.MainBattleTank),
            scenario.CountUnits(
                side.Player,
                UnitIds.MobileArtillery),
            scenario.CountUnits(
                side.Player,
                UnitIds.CargoTruck),
            scenario.CountUnits(
                side.Player,
                UnitIds.SupplyTruck)) { StrategyAssessmentAvailable = debug.Player == side.Player };
    }

    private static int CountActiveResupplyOrders(
        MatchRuntime scenario,
        PlayerId player)
    {
        int count = 0;

        foreach (var entity in
                 scenario.Simulation.Entities.Query<ResupplyOrder>())
        {
            if (scenario.Simulation.Entities.TryGetComponent(
                    entity,
                    out ControllableEntity controllable) &&
                controllable.Owner == player)
            {
                count++;
            }
        }

        return count;
    }

    private static string BuildUnitProductionSummary(
        MatchRuntime scenario,
        PlayerId player)
    {
        var entries =
            new List<string>();

        for (int index = 0;
             index < scenario.UnitProduction.Facilities.Count;
             index++)
        {
            UnitProductionFacilityReadModel facility =
                scenario.UnitProduction.Facilities[index];

            if (!scenario.Simulation.Entities.TryGetComponent(
                    facility.Entity,
                    out CompletedBuilding building) ||
                building.Owner != player)
            {
                continue;
            }

            entries.Add(
                $"{facility.Entity}:{facility.ActiveUnit}/{facility.Status}/{facility.BlockReason}/completed={facility.CompletedUnits}");
        }

        return string.Join(
            ";",
            entries);
    }
}

internal sealed record MatchLifecycleReport(
    string Phase,
    string Outcome,
    string TerminationReason,
    ulong Winner,
    ulong DefeatedPlayer,
    ulong StartedAtTick,
    ulong CompletedAtTick,
    ulong FinalizedAtTick,
    ulong LastTransitionAtTick,
    uint TransitionCount)
{
    public static MatchLifecycleReport Capture(
        in MatchState state)
    {
        MatchLifecycleDiagnosticsSnapshot diagnostics =
            MatchLifecycleDiagnosticsSnapshot.Capture(
                state);

        return new MatchLifecycleReport(
            diagnostics.Lifecycle.ToString(),
            diagnostics.Outcome.ToString(),
            diagnostics.TerminationReason.ToString(),
            diagnostics.Winner.Value,
            diagnostics.DefeatedPlayer.Value,
            diagnostics.StartedAtTick.Value,
            diagnostics.CompletedAtTick.Value,
            diagnostics.FinalizedAtTick.Value,
            diagnostics.LastTransitionAtTick.Value,
            diagnostics.TransitionCount);
    }
}

internal sealed record MatchParticipantReport(
    ulong Player,
    string StrategicState,
    string ActiveGoal,
    int DecisionsTaken,
    double FerrousOre,
    double Volatiles,
    double Silicates,
    double Steel,
    double Fuel,
    double Electronics,
    double Ammunition,
    double EconomyHealth,
    double PowerGeneration,
    double PowerDemand,
    int OfflineConsumers,
    int ProductionFacilities,
    int UnitProductionFacilities,
    int TotalUnits,
    int CombatUnits,
    int KnownHostileContacts,
    int CurrentHostileContacts,
    double AverageReadiness,
    double MinimumSupply,
    int ActiveResupplyOrders,
    string UnitProductionSummary,
    int PowerPlants,
    int Extractors,
    int Smelters,
    int Refineries,
    int ElectronicsPlants,
    int LogisticsHubs,
    int Barracks,
    int VehicleFactories,
    int AmmunitionPlants,
    int SupplyDepots,
    int Radars,
    int RifleSquads,
    int CombatEngineers,
    int MachineGunTeams,
    int Scouts,
    int MainBattleTanks,
    int MobileArtillery,
    int CargoTrucks,
    int SupplyTrucks)
{
    public bool StrategyAssessmentAvailable { get; init; }
}
