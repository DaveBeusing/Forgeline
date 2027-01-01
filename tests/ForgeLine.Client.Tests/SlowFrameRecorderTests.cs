using System.Diagnostics;
using System.Text.Json;
using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class SlowFrameRecorderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "forgeline-slow-frames-" + Guid.NewGuid().ToString("N"));
    private readonly FakeGraphics _graphics = new();
    private long _clock = Stopwatch.GetTimestamp();

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void AnInjectedDelayIsRecordedWithThePhaseThatCausedIt()
    {
        foreach (FramePhase delayed in Enum.GetValues<FramePhase>().Where(phase => phase != FramePhase.Outside))
        {
            string directory = Path.Combine(_directory, delayed.ToString());
            var recorder = new SlowFrameRecorder(_graphics, 40, directory);
            using (recorder)
            {
                for (int i = 0; i < 20; i++) Add(recorder, delayed, i == 10 ? Delay(50) : 1);
                Assert.Equal(1, recorder.Records);
            }
            AwaitRecords(recorder);
            using JsonDocument record = Read(directory);
            Assert.Equal(delayed.ToString(), record.RootElement.GetProperty("longestPhase").GetString());
            Assert.Equal(10, record.RootElement.GetProperty("slowFrame").GetInt32());
        }
    }

    [Fact]
    public void ARecordHoldsTheFramesAroundTheSlowOneWithTheirGraphicsTimesAndWork()
    {
        var recorder = new SlowFrameRecorder(_graphics, 40, _directory);
        using (recorder)
        {
            for (int i = 0; i < 400; i++)
            {
                if (i == 350) _graphics.Work = _graphics.Work with { PipelinesCreated = 3, PipelineMilliseconds = 45, BuffersCreated = 2 };
                Add(recorder, FramePhase.Prepare, i == 350 ? 60 : 1);
            }
        }
        AwaitRecords(recorder);
        using JsonDocument record = Read(_directory);
        JsonElement[] frames = record.RootElement.GetProperty("frames").EnumerateArray().ToArray();
        Assert.Equal(FrameHistory.Capacity, frames.Length);
        Assert.Equal(350 + SlowFrameRecorder.FollowingFrames, frames[^1].GetProperty("number").GetInt32());
        JsonElement slow = frames.Single(frame => frame.GetProperty("number").GetInt32() == 350);
        Assert.Equal(3, slow.GetProperty("work").GetProperty("pipelinesCreated").GetInt32());
        Assert.Equal(45, slow.GetProperty("work").GetProperty("pipelineMilliseconds").GetDouble());
        Assert.Equal(2, slow.GetProperty("graphics").GetProperty("total").GetDouble());
        Assert.Equal(2, slow.GetProperty("simulation").GetProperty("extractMilliseconds").GetDouble());
        Assert.Equal(slow.GetProperty("intervalMilliseconds").GetDouble(),
            slow.GetProperty("phases").EnumerateObject().Sum(phase => phase.Value.GetDouble()), 2);
        Assert.Equal(1000, record.RootElement.GetProperty("memory").GetProperty("localBudgetBytes").GetInt64());
    }

    [Fact]
    public void ARecordShowsWhichFramesHadToTranslateCode()
    {
        var recorder = new SlowFrameRecorder(_graphics, 40, _directory);
        using (recorder)
        {
            for (int i = 0; i < 20; i++)
            {
                // Code that was made just now cannot have been translated before.
                if (i == 10) Assert.Equal(11, System.Linq.Expressions.Expression.Lambda<Func<int>>(System.Linq.Expressions.Expression.Constant(11)).Compile()());
                Add(recorder, FramePhase.Prepare, i == 10 ? 60 : 1);
            }
        }
        AwaitRecords(recorder);
        using JsonDocument record = Read(_directory);
        JsonElement work = record.RootElement.GetProperty("frames").EnumerateArray().Single(frame => frame.GetProperty("number").GetInt32() == 10).GetProperty("work");
        Assert.True(work.GetProperty("methodsCompiled").GetInt64() > 0);
        Assert.True(work.GetProperty("compilationMilliseconds").GetDouble() > 0);
    }

    [Fact]
    public void LoadingPausesAndRepeatedSlowFramesDoNotFloodTheDisk()
    {
        var recorder = new SlowFrameRecorder(_graphics, 40, _directory);
        using (recorder)
        {
            Add(recorder, FramePhase.Update, 200, gameplay: false);
            for (int i = 0; i < 40; i++) Add(recorder, FramePhase.Update, 60);
            Assert.Equal(1, recorder.Records);
        }
        AwaitRecords(recorder);
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void AddingFramesAllocatesNothingAndStaysCheap()
    {
        using var recorder = new SlowFrameRecorder(_graphics, 100_000, _directory);
        for (int i = 0; i < 400; i++) Add(recorder, FramePhase.Record, 1);
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < 2000; i++) Add(recorder, FramePhase.Record, 1);
        double perFrame = Stopwatch.GetElapsedTime(started).TotalMilliseconds / 2000;
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - allocated);
        Assert.True(perFrame < 0.05, $"Recording cost {perFrame:F4} ms per frame.");
        Assert.False(Directory.Exists(_directory));
    }

    [Theory]
    [InlineData(null, false, 50.0)]
    [InlineData(null, true, null)]
    [InlineData("22.5", true, 22.5)]
    [InlineData("0", false, null)]
    [InlineData("fast", false, 50.0)]
    public void TheThresholdCanBeChangedAndSwitchedOff(string? value, bool software, double? expected) =>
        Assert.Equal(expected, SlowFrameRecorder.ResolveThreshold(value, software));

    [Fact]
    public void PhasesOfARenderCallAreNotCountedTwice()
    {
        var plan = new GraphicsFramePlan(320, 240, 3);
        var diagnostics = new GraphicsDiagnostics(default!, default!)
        {
            Frame = new GraphicsFrameDiagnostics(plan, 1, 4, 1, 1, null, null)
            { FrameWaitMilliseconds = 2, PresentMilliseconds = 3, CompositeCpuMilliseconds = 0.5 }
        };
        FramePhaseTimes phases = ClientRenderHost.MeasureFramePhases(1, 6, 12, 2, 1.5, diagnostics);
        Assert.Equal(3.5, phases[FramePhase.Visibility]);
        Assert.Equal(4, phases[FramePhase.Prepare]);
        Assert.Equal(4, phases[FramePhase.Record]);
        Assert.Equal(1.5, phases[FramePhase.Submit]);
        Assert.Equal(19, phases.Sum());
        Assert.Equal(12, ClientRenderHost.MeasureFramePhases(1, 6, 12, 2, 0, null)[FramePhase.Submit]);
    }

    // Closing the recorder gives up after two seconds, which a busy machine can need for a single file.
    private static void AwaitRecords(SlowFrameRecorder recorder) =>
        Assert.True(recorder.Writing.Wait(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken), "The record was not written.");

    private static double Delay(int milliseconds)
    {
        long started = Stopwatch.GetTimestamp();
        Thread.Sleep(milliseconds);
        return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private void Add(SlowFrameRecorder recorder, FramePhase phase, double milliseconds, bool gameplay = true)
    {
        // The recorder starts its first interval at its creation, so frames follow a clock that starts there.
        if (recorder.History.Added == 0) _clock = Stopwatch.GetTimestamp();
        _clock += (long)((milliseconds + FramePhaseTimes.Count) * Stopwatch.Frequency / 1000);
        var phases = new FramePhaseTimes();
        for (int i = 0; i < FramePhaseTimes.Count - 1; i++) phases[i] = 1;
        phases[phase] += milliseconds;
        _graphics.LastSubmittedFence++;
        recorder.Add(new FrameObservation
        {
            EndTick = _clock, State = gameplay ? "gameplay" : "loading", Phases = phases, ExtractionMilliseconds = 2,
            Events = FrameEvents.SnapshotApplied
        }, gameplay, submitted: true);
    }

    private static JsonDocument Read(string directory) => JsonDocument.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(directory))));

    private sealed class FakeGraphics : IGraphicsFrameObservation
    {
        public ulong LastSubmittedFence { get; set; }
        internal GraphicsWorkTotals Work { get; set; }
        public GraphicsWorkTotals WorkTotals => Work;
        // Two frames are always still running.
        public bool TryGetPassTimings(ulong submissionFence, out GraphicsPassTimings timings)
        {
            bool completed = submissionFence + 2 <= LastSubmittedFence;
            timings = completed ? new GraphicsPassTimings { SubmissionFence = submissionFence } : default;
            if (completed) timings[GraphicsTimingPass.Terrain] = 2;
            return completed;
        }
        public GraphicsMemoryDiagnostics SampleMemoryBudget() => new(true, 1000, 500, 0, 0, null);
    }
}
