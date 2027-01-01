using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using ForgeLine.Jobs;

namespace ForgeLine.Simulation;

public sealed class SimulationJobs
{
    // More threads would only wait for each other. The parts of a tick are short.
    private const int MaximumHelpers = 7;
    private readonly JobScheduler? _scheduler;
    private readonly List<JobHandle> _pending = new();

    internal SimulationJobs(JobScheduler? scheduler)
    {
        _scheduler = scheduler;
    }

    public bool IsAvailable => _scheduler is not null;

    public JobHandle Schedule(JobAction action)
    {
        return Track(RequireScheduler().Schedule(action));
    }

    public JobHandle Schedule(
        JobAction action,
        ReadOnlySpan<JobHandle> dependencies)
    {
        return Track(RequireScheduler().Schedule(action, dependencies));
    }

    public JobHandle ParallelFor(
        int startInclusive,
        int endExclusive,
        int batchSize,
        JobRangeAction action)
    {
        return Track(
            RequireScheduler().ParallelFor(
                startInclusive,
                endExclusive,
                batchSize,
                action));
    }

    public JobHandle ParallelFor(
        int startInclusive,
        int endExclusive,
        int batchSize,
        JobRangeAction action,
        ReadOnlySpan<JobHandle> dependencies)
    {
        return Track(
            RequireScheduler().ParallelFor(
                startInclusive,
                endExclusive,
                batchSize,
                action,
                dependencies));
    }

    /// <summary>
    /// Does numbered work now and returns when all of it is done. Without workers it runs in order on this thread. This
    /// thread always takes part, so workers that are busy with something longer never hold it up. The parts must not
    /// depend on each other, and whoever calls this must put their results together in the order of the numbers.
    /// </summary>
    /// <param name="maximumHelpers">Waking a worker takes time itself, so short work is better off with few.</param>
    public void Run(int count, Action<int> work, int maximumHelpers = MaximumHelpers)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumHelpers);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        int helpers = _scheduler is null ? 0 : Math.Min(count - 1, Math.Min(maximumHelpers, MaximumHelpers));
        if (helpers <= 0)
        {
            for (int number = 0; number < count; number++) work(number);
            return;
        }

        var shared = new SharedWork(count, work);
        for (int helper = 0; helper < helpers; helper++) Schedule(shared.Help);
        shared.Help(CancellationToken.None);
        shared.Finish();
    }

    public void Wait(JobHandle handle)
    {
        RequireScheduler().Wait(handle);
    }

    public JobSchedulerMetrics GetMetrics()
    {
        return RequireScheduler().GetMetrics();
    }

    public bool TryGetMetrics(out JobSchedulerMetrics metrics)
    {
        if (_scheduler is null)
        {
            metrics = default;
            return false;
        }

        metrics = _scheduler.GetMetrics();
        return true;
    }

    internal void CompleteBoundary()
    {
        if (_pending.Count == 0)
        {
            return;
        }

        JobScheduler scheduler = RequireScheduler();
        JobHandle fence = scheduler.CreateFence(CollectionsMarshal.AsSpan(_pending));
        _pending.Clear();
        scheduler.Wait(fence);
    }

    private sealed class SharedWork(int count, Action<int> work)
    {
        private int _next, _done;
        private ExceptionDispatchInfo? _failure;

        // A worker that comes too late finds nothing left to do.
        public void Help(CancellationToken cancellationToken)
        {
            while (true)
            {
                int number = Interlocked.Increment(ref _next) - 1;
                if (number >= count) return;
                try { work(number); }
                catch (Exception exception) { Interlocked.CompareExchange(ref _failure, ExceptionDispatchInfo.Capture(exception), null); }
                finally { Interlocked.Increment(ref _done); }
            }
        }

        public void Finish()
        {
            SpinWait wait = default;
            // Only parts that a worker has already begun are missing.
            while (Volatile.Read(ref _done) != count) wait.SpinOnce(sleep1Threshold: -1);
            _failure?.Throw();
        }
    }

    private JobHandle Track(JobHandle handle)
    {
        _pending.Add(handle);
        return handle;
    }

    private JobScheduler RequireScheduler()
    {
        return _scheduler ?? throw new InvalidOperationException(
            "Parallel simulation jobs are not enabled for this coordinator.");
    }
}
