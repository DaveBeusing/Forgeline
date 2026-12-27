using System.Runtime.ExceptionServices;

namespace ForgeLine.Jobs;

/// <summary>Work that is divided into numbered blocks. Blocks run at the same time and in any order.</summary>
public interface IBlockWork
{
    /// <param name="block">The block to do.</param>
    /// <param name="worker">Below <see cref="WorkerTeam.Size"/>. No two blocks run at the same time with the same number.</param>
    void Run(int block, int worker);
}

/// <summary>
/// Helps one thread with short work that has to be finished at once, such as the preparation of a frame. The calling
/// thread works too, so it never waits for a helper that has not woken up. Nothing is allocated per call.
/// The threads are its own: a running simulation tick cannot occupy them.
/// </summary>
public sealed class WorkerTeam : IDisposable
{
    public const int MaximumBlocks = (1 << 24) - 1;
    private const int CountShift = 24;
    private readonly Thread[] _helpers;
    private readonly SemaphoreSlim _wake = new(0);
    private IBlockWork? _work;
    // The number of blocks and the next free one in a single word. Whoever wakes up late reads both of the same run.
    private long _ticket;
    private int _open, _active;
    private ExceptionDispatchInfo? _failure;
    private volatile bool _stopping;

    /// <param name="helpers">Threads besides the calling one. With none, everything runs on the calling thread.</param>
    /// <param name="name">Name of the threads.</param>
    public WorkerTeam(int helpers, string name = "ForgeLine Helper")
    {
        ArgumentOutOfRangeException.ThrowIfNegative(helpers);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _helpers = new Thread[helpers];
        for (int i = 0; i < helpers; i++)
        {
            int worker = i + 1;
            _helpers[i] = new Thread(() => Help(worker)) { IsBackground = true, Name = $"{name} {worker}" };
            _helpers[i].Start();
        }
    }

    /// <summary>The calling thread and its helpers.</summary>
    public int Size => _helpers.Length + 1;

    /// <summary>Runs all blocks and returns when the last one is done. A failure of a block is thrown here.</summary>
    public void Run(int blocks, IBlockWork work)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentOutOfRangeException.ThrowIfNegative(blocks);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(blocks, MaximumBlocks);
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (Interlocked.Exchange(ref _active, 1) != 0) throw new InvalidOperationException("A team works for one caller at a time.");
        try
        {
            if (blocks <= 1 || _helpers.Length == 0)
            {
                for (int block = 0; block < blocks; block++) work.Run(block, 0);
                return;
            }
            _work = work;
            _failure = null;
            Volatile.Write(ref _open, blocks);
            Volatile.Write(ref _ticket, (long)blocks << CountShift);
            _wake.Release(Math.Min(_helpers.Length, blocks - 1));
            Work(0);
            SpinWait wait = default;
            // Only blocks that a helper has already begun are missing.
            while (Volatile.Read(ref _open) != 0) wait.SpinOnce(sleep1Threshold: -1);
            _work = null;
            _failure?.Throw();
        }
        finally { Volatile.Write(ref _active, 0); }
    }

    private void Help(int worker)
    {
        while (true)
        {
            _wake.Wait();
            if (_stopping) return;
            Work(worker);
        }
    }

    private void Work(int worker)
    {
        while (true)
        {
            long ticket = Volatile.Read(ref _ticket);
            int block = (int)(ticket & MaximumBlocks);
            if (block >= (int)(ticket >> CountShift)) return;
            if (Interlocked.CompareExchange(ref _ticket, ticket + 1, ticket) != ticket) continue;
            // The run cannot end before this block is done, so the work still belongs to it.
            try { _work!.Run(block, worker); }
            catch (Exception exception) { Interlocked.CompareExchange(ref _failure, ExceptionDispatchInfo.Capture(exception), null); }
            finally { Interlocked.Decrement(ref _open); }
        }
    }

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        if (_helpers.Length > 0) _wake.Release(_helpers.Length);
        foreach (Thread helper in _helpers) helper.Join();
        _wake.Dispose();
    }
}
