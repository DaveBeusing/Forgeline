using Xunit;

namespace ForgeLine.Jobs.Tests;

public sealed class WorkerTeamTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(23)]
    public void EveryBlockRunsExactlyOnceInManyShortRuns(int helpers)
    {
        using var team = new WorkerTeam(helpers);
        Assert.Equal(helpers + 1, team.Size);
        var work = new Counting(300, team.Size);
        for (int run = 1; run <= 4_000; run++)
        {
            int blocks = run * 7 % 41;
            work.Reset();
            team.Run(blocks, work);
            Assert.False(work.Shared);
            for (int block = 0; block < work.Runs.Length; block++) Assert.Equal(block < blocks ? 1 : 0, work.Runs[block]);
        }
    }

    [Fact]
    public void AFailureReachesTheCallerAfterAllBlocksAreDone()
    {
        using var team = new WorkerTeam(3);
        var work = new Counting(64, team.Size) { Fails = 5 };
        Assert.Throws<InvalidDataException>(() => team.Run(64, work));
        Assert.All(work.Runs, runs => Assert.Equal(1, runs));
        work.Fails = -1;
        work.Reset();
        team.Run(64, work);
        Assert.All(work.Runs, runs => Assert.Equal(1, runs));
    }

    [Fact]
    public async Task TheCallerNeverWaitsForAHelperThatHasNotBegun()
    {
        using var release = new ManualResetEventSlim();
        using var team = new WorkerTeam(1);
        var work = new Blocking(release);
        // The helper hangs in one block. The caller does all others and then waits for this one only.
        var caller = Task.Run(() => team.Run(100, work), TestContext.Current.CancellationToken);
        Assert.True(SpinWait.SpinUntil(() => work.Done >= 98, TimeSpan.FromSeconds(30)));
        release.Set();
        await caller.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(100, work.Done);
    }

    [Fact]
    public void ATeamRefusesASecondCaller()
    {
        using var team = new WorkerTeam(1);
        Assert.Throws<InvalidOperationException>(() => team.Run(2, new Nested(team)));
        team.Dispose();
        Assert.Throws<ObjectDisposedException>(() => team.Run(1, new Counting(1, 2)));
    }

    [Fact]
    public void RunsDoNotAllocate()
    {
        using var team = new WorkerTeam(3);
        var work = new Counting(32, team.Size);
        for (int i = 0; i < 100; i++) team.Run(32, work);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) team.Run(32, work);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    private sealed class Counting(int blocks, int workers) : IBlockWork
    {
        private readonly int[] _busy = new int[workers];
        internal int[] Runs { get; } = new int[blocks];
        internal int Fails { get; set; } = -1;
        internal bool Shared { get; private set; }
        internal void Reset() => Array.Clear(Runs);
        public void Run(int block, int worker)
        {
            if (Interlocked.Increment(ref _busy[worker]) != 1) Shared = true;
            Interlocked.Increment(ref Runs[block]);
            Interlocked.Decrement(ref _busy[worker]);
            if (block == Fails) throw new InvalidDataException("Broken block.");
        }
    }

    private sealed class Blocking(ManualResetEventSlim release) : IBlockWork
    {
        private int _done;
        internal int Done => Volatile.Read(ref _done);
        public void Run(int block, int worker)
        {
            if (worker == 1) release.Wait(TimeSpan.FromSeconds(30));
            Interlocked.Increment(ref _done);
        }
    }

    private sealed class Nested(WorkerTeam team) : IBlockWork
    {
        public void Run(int block, int worker) => team.Run(2, this);
    }
}
