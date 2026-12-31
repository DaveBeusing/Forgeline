using System.Diagnostics;
using System.Runtime.ExceptionServices;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>Turns completed ticks into snapshots for the renderer.</summary>
public interface IPresentationSource : ISimulationTickObserver
{
    /// <summary>Changes whenever another extraction of the same tick would answer a new player request.</summary>
    ulong InteractionRevision { get; }

    /// <summary>The revision that the last observed tick has answered. Belongs to the simulation thread.</summary>
    ulong CapturedInteractionRevision { get; }
}

/// <summary>The state of the match in the last completed tick, known before its picture is ready.</summary>
public readonly record struct CompletedTickState(SimulationSessionId Session, SimulationTick Tick, PlayerMatchStatus? MatchStatus,
    bool IsMatchComplete);

/// <summary>
/// Prepares the pictures of completed ticks beside the simulation. Inside the tick only a short copy is made, a
/// thread of its own does the rest. When the preparation falls behind, it continues with the newest tick. Events of
/// the ticks between are not lost.
/// </summary>
public sealed class BackgroundPresentationExtractor : IPresentationSource, IDisposable
{
    // One processor each for the simulation, the renderer and this thread. A second one here needs a fifth.
    private const int ProcessorsForParallelParts = 5;
    private readonly PresentationExtractor _extractor;
    private readonly object _gate = new();
    private readonly Thread _thread;
    private readonly bool _parallel;
    // One frame can be in preparation while the other one takes over ticks.
    private readonly Stack<PresentationFrame> _free = new([new PresentationFrame(), new PresentationFrame()]);
    private PresentationFrame? _waiting;
    private ExceptionDispatchInfo? _failure;
    private bool _working, _stopping;

    /// <param name="extractor">Does the work. It must not observe ticks itself.</param>
    /// <param name="processors">Processors of the machine. Null asks the system.</param>
    public BackgroundPresentationExtractor(PresentationExtractor extractor, int? processors = null)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        _extractor = extractor;
        _parallel = (processors ?? Environment.ProcessorCount) >= ProcessorsForParallelParts;
        _thread = new Thread(Run) { IsBackground = true, Name = "ForgeLine Presentation" };
        _thread.Start();
    }

    /// <summary>Called on the preparing thread after every new snapshot, and once when the preparation fails.</summary>
    public Action? Published { get; set; }

    public ulong InteractionRevision => _extractor.InteractionRevision;

    public ulong CapturedInteractionRevision => _extractor.CapturedInteractionRevision;

    /// <summary>Set inside the tick, so the simulation thread need not wait for the snapshot.</summary>
    public CompletedTickState? Completed { get; private set; }

    /// <summary>Lets tests delay the preparation.</summary>
    internal Action<SimulationTick>? BeforePreparation { get; set; }

    public void OnTickCompleted(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        PresentationFrame frame;
        bool merge;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            _failure?.Throw();
            merge = _waiting is not null;
            frame = _waiting ?? _free.Pop();
            _waiting = null;
        }

        try
        {
            _extractor.Capture(frame, context, copy: true, merge);
        }
        catch
        {
            // Half a frame must never be prepared.
            frame.Discard();
            lock (_gate) _free.Push(frame);
            throw;
        }

        Completed = new(_extractor.SessionId, context.Tick, frame.Experience?.MatchStatus, frame.Experience?.IsMatchComplete == true);
        lock (_gate)
        {
            _waiting = frame;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Reports a failure of the preparation without waiting for the next tick.</summary>
    public void ThrowIfFailed()
    {
        lock (_gate) _failure?.Throw();
    }

    /// <summary>Waits until the snapshot of the last completed tick is published.</summary>
    public void WaitUntilPublished()
    {
        lock (_gate)
        {
            while (_failure is null && (_waiting is not null || _working)) Monitor.Wait(_gate);
            _failure?.Throw();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            Monitor.PulseAll(_gate);
        }
        _thread.Join();
    }

    private void Run()
    {
        while (true)
        {
            PresentationFrame frame;
            lock (_gate)
            {
                while (_waiting is null && !_stopping) Monitor.Wait(_gate);
                if (_stopping) return;
                frame = _waiting!;
                _waiting = null;
                _working = true;
            }

            ExceptionDispatchInfo? failure = null;
            try
            {
                BeforePreparation?.Invoke(frame.Context.Tick);
                long started = Stopwatch.GetTimestamp();
                PresentationSnapshot snapshot = _extractor.Prepare(frame, _parallel);
                _extractor.Buffer.Publish(snapshot, frame.CaptureTicks, Stopwatch.GetTimestamp() - started, frame.Steps.Count - 1);
            }
            catch (Exception exception)
            {
                // The simulation thread reports it with its next tick.
                failure = ExceptionDispatchInfo.Capture(exception);
            }

            lock (_gate)
            {
                _failure ??= failure;
                frame.SettlementDamage = null; frame.SceneryBreaks = null;
                _free.Push(frame);
                _working = false;
                Monitor.PulseAll(_gate);
            }
            Published?.Invoke();
            if (failure is not null) return;
        }
    }
}
