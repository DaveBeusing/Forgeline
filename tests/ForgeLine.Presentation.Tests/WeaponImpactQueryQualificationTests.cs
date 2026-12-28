using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using ForgeLine.Game;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class WeaponImpactQueryQualificationTests
{
    private static readonly JsonSerializerOptions ReportOptions = new() { WriteIndented = true };
    public static bool Enabled => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FORGELINE_WEAPON_IMPACT_MEASUREMENT_OUTPUT"));

    [Fact(Skip = "Set FORGELINE_WEAPON_IMPACT_MEASUREMENT_OUTPUT for isolated CPU impact-query measurement.", SkipUnless = nameof(Enabled))]
    public void MeasureDenseSettledTownImpactQueriesAgainstTheAuthoredReferenceScan()
    {
        SettlementPlan plan = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey).Battlefield.Settlement;
        var index = new SettlementImpactIndex(plan);
        SettlementPlace town = plan.Places.First(x => x.Kind == SettlementKind.Town);
        Vector2 center = new(town.X * .001f, town.Z * .001f);
        Vector3[] queries = [.. plan.Objects.Where(x => SettlementCatalog.Models[x.Model].Role != SettlementRole.Crop)
            .OrderBy(x => Vector2.DistanceSquared(new(x.X * .001f, x.Z * .001f), center)).Take(128)
            .Select(x => new Vector3(x.X, x.Y, x.Z) * .001f + Vector3.UnitY)];
        Assert.Equal(128, queries.Length);
        foreach (var point in queries) Assert.Equal(ImpactSurfaces.FromSettlement(plan, point), index.At(point));
        Func<Vector3, ImpactSurface?> reference = point => ImpactSurfaces.FromSettlement(plan, point);
        Func<Vector3, ImpactSurface?> prepared = index.At;
        for (int i = 0; i < 16; i++) { _ = Measure(reference); _ = Measure(prepared); }
        var before = new Sample[128];
        var after = new Sample[128];
        for (int i = 0; i < before.Length; i++)
        {
            if ((i & 1) == 0) { before[i] = Measure(reference); after[i] = Measure(prepared); }
            else { after[i] = Measure(prepared); before[i] = Measure(reference); }
            Assert.Equal(before[i].Checksum, after[i].Checksum);
        }
        Assert.All(after, sample => Assert.Equal(0, sample.AllocatedBytes));
        string output = Path.GetFullPath(Environment.GetEnvironmentVariable("FORGELINE_WEAPON_IMPACT_MEASUREMENT_OUTPUT")!);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        JsonSerializer.Serialize(stream, new
        {
            Scope = "Supplemental local CPU material-query microbenchmark; not named-reference or live-match acceptance",
            BuiltVersion = typeof(SettlementImpactIndex).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            Map = SettledBattlefields.CentralDivideKey, SettlementSha256 = plan.Sha256,
            SettlementObjects = plan.Objects.Count, WarmupBatches = 16, MeasuredBatches = before.Length, ImpactsPerBatch = queries.Length,
            Before = Summarize(before), After = Summarize(after), SameAnswers = true,
            Framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
        }, ReportOptions);

        Sample Measure(Func<Vector3, ImpactSurface?> query)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            int checksum = 0;
            foreach (Vector3 point in queries) checksum += (int)query(point).GetValueOrDefault();
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return new(elapsed, GC.GetAllocatedBytesForCurrentThread() - allocated, checksum);
        }

        static object Summarize(Sample[] samples)
        {
            double[] values = [.. samples.Select(x => x.Milliseconds).Order()];
            return new { MedianMilliseconds = values[64], P95Milliseconds = values[121], P99Milliseconds = values[126],
                MaximumManagedBytesPerBatch = samples.Max(x => x.AllocatedBytes) };
        }
    }

    private readonly record struct Sample(double Milliseconds, long AllocatedBytes, int Checksum);
}
