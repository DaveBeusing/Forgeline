using System.Text.Json;
using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class ReferenceRenderThreadSamplesTests
{
    [Fact]
    public void TheReportSplitsAFrameAndNamesTheSlowestOnes()
    {
        var samples = new ReferenceRenderThreadSamples(40, threads: 8);
        for (int i = 0; i < 40; i++) samples.Add(milliseconds: i == 7 ? 30 : 10, ground: i == 7 ? 21 : 1, objects: 2, waiting: 6);
        JsonElement report = JsonSerializer.SerializeToElement(samples.Report(new KeptShadows()));

        Assert.Equal(8, report.GetProperty("threads").GetInt32());
        Assert.Equal(4, report.GetProperty("busy").GetProperty("p50").GetDouble());
        Assert.Equal(1, report.GetProperty("ground").GetProperty("p50").GetDouble());
        Assert.Equal(2, report.GetProperty("objects").GetProperty("p50").GetDouble());
        Assert.Equal(1, report.GetProperty("recording").GetProperty("p50").GetDouble());
        Assert.Equal(6, report.GetProperty("waiting").GetProperty("p99").GetDouble());
        JsonElement slowest = report.GetProperty("slowest");
        Assert.Equal(32, slowest.GetArrayLength());
        Assert.Equal(7, slowest[0].GetProperty("Frame").GetInt32());
        Assert.Equal(24, slowest[0].GetProperty("Busy").GetDouble());
    }

    [Fact]
    public void WaitingNeverMakesAFrameShorterThanNothing()
    {
        var samples = new ReferenceRenderThreadSamples(1, threads: 1);
        samples.Add(milliseconds: 5, ground: 1, objects: 1, waiting: 6);
        JsonElement report = JsonSerializer.SerializeToElement(samples.Report(new KeptShadows()));
        Assert.Equal(0, report.GetProperty("busy").GetProperty("p50").GetDouble());
        Assert.Equal(0, report.GetProperty("recording").GetProperty("p50").GetDouble());
    }
}
