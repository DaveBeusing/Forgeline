using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>Isolated CPU measurement, separate from the always-on 200-collapse correctness tests.</summary>
public sealed class SettlementBuildingQualificationTests
{
    private static readonly JsonSerializerOptions ReportOptions = new() { WriteIndented = true };
    [Fact]
    public void MeasureTwoHundredCollapsedBuildingsWithBothOpponents()
    {
        string? output = Environment.GetEnvironmentVariable("FORGELINE_SETTLEMENT_QUALIFICATION_OUTPUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(output), "Set FORGELINE_SETTLEMENT_QUALIFICATION_OUTPUT for isolated CPU qualification.");
        using var runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026,
            enableDiagnostics: true, composition: ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey)),
            TestContext.Current.CancellationToken);
        runtime.Simulation.RunTicks(32, TestContext.Current.CancellationToken);
        var state = runtime.Services.SettlementBuildings;
        var cohort = state.Buildings.Take(200).ToArray();
        Assert.Equal(200, cohort.Length);
        foreach (var building in cohort) state.ApplyDamage(building.ObjectIndex, int.MaxValue);
        var samples = new double[256];
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int tick = 0; tick < samples.Length; tick++)
        {
            long start = Stopwatch.GetTimestamp();
            runtime.Simulation.AdvanceOneTick();
            samples[tick] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        double[] sorted = samples.Order().ToArray();
        double Percentile(double fraction) => sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];
        var report = new
        {
            Scope = "Supplemental local CPU qualification; reference-machine acceptance remains open in #583",
            SourceVersion = typeof(MatchRuntime).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            Scenario = SettledBattlefields.CentralDivideKey, Profile = "Validation", Seed = 2026,
            WarmupTicks = 32, Samples = samples.Length, DestroyedBuildings = cohort.Length,
            ChangedBuildings = state.ChangedCount, NavigationPublications = runtime.Services.StrategicInfrastructure.SettlementNavigationPublications,
            FirstTickMilliseconds = samples[0], TickP50Milliseconds = Percentile(.5), TickP95Milliseconds = Percentile(.95),
            TickP99Milliseconds = Percentile(.99), MaximumTickMilliseconds = sorted[^1], AllocatedBytes = allocated,
            TickBudgetP99Milliseconds = 40, TickMilliseconds = samples
        };
        string path = Path.GetFullPath(output!);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(stream, report, ReportOptions);
        Assert.All(cohort, building => Assert.Equal(SettlementBuildingStage.Rubble, state.GetCondition(building.ObjectIndex).Stage));
        Assert.Equal(1UL, runtime.Services.StrategicInfrastructure.SettlementNavigationPublications);
        Assert.True(Percentile(.99) <= 40, $"Measured tick p99 {Percentile(.99):F3} ms exceeds the current 40 ms budget; report retained.");
    }
}
