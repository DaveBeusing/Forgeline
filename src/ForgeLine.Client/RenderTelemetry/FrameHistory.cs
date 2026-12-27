using ForgeLine.Graphics;

namespace ForgeLine.Client;

/// <summary>Parts of the time between two presented frames on the render thread. They follow each other or are subtracted, so they add up.</summary>
internal enum FramePhase
{
    /// <summary>Applying the snapshot, interface state and sound.</summary>
    Update,
    /// <summary>Choosing visible objects for all views, in preparation and recording.</summary>
    Visibility,
    /// <summary>Terrain, meshes, textures and poses that the frame needs.</summary>
    Prepare,
    Record,
    Submit,
    /// <summary>Waiting until the graphics card has finished an earlier frame.</summary>
    GraphicsWait,
    Present,
    /// <summary>Everything outside the frame itself, including time in which the thread did not run.</summary>
    Outside
}

[Flags]
internal enum FrameEvents
{
    None = 0,
    SnapshotApplied = 1,
    SessionChanged = 2,
    SurfaceChanged = 4
}

[System.Runtime.CompilerServices.InlineArray(Count)]
internal struct FramePhaseTimes
{
    internal const int Count = (int)FramePhase.Outside + 1;
    private double _first;

    internal double this[FramePhase phase]
    {
        readonly get => this[(int)phase];
        set => this[(int)phase] = value;
    }

    internal readonly double Sum()
    {
        double sum = 0;
        for (int i = 0; i < Count; i++) sum += this[i];
        return sum;
    }
}

/// <summary>What the render thread knows at the end of one frame. All totals are running totals.</summary>
internal struct FrameObservation
{
    internal long EndTick;
    internal string State;
    internal ulong SimulationTick;
    internal FramePhaseTimes Phases;
    internal double ExtractionMilliseconds, PreparationMilliseconds, PublicationMilliseconds;
    internal FrameEvents Events;
    internal int VisibleObjects;
    internal ulong SubmittedFence;
    internal GraphicsWorkTotals Work;
}

internal struct FrameHistoryEntry
{
    internal ulong Number;
    internal double IntervalMilliseconds;
    internal FrameObservation Observation;
    internal long PipelinesCreated, BuffersCreated, TexturesUploaded, ShadersCompiled;
    internal double PipelineMilliseconds;
    internal int Gen0, Gen1, Gen2;
    internal double GarbagePauseMilliseconds;
    /// <summary>Methods that the runtime translated on this thread during the frame. Precompiled code hardly has any.</summary>
    internal long MethodsCompiled;
    internal double CompilationMilliseconds;
    internal GraphicsPassTimings Graphics;
}

/// <summary>The last frames of the render thread. Storage is fixed, and adding a frame allocates nothing.</summary>
internal sealed class FrameHistory
{
    internal const int Capacity = 300;
    // Three frames can be in flight. A few more cover a completion that is read late.
    private const int GraphicsLookback = 8;
    private readonly FrameHistoryEntry[] _entries = new FrameHistoryEntry[Capacity];
    private readonly double[] _sorted = new double[Capacity];
    private long _lastEnd;
    private GraphicsWorkTotals _lastWork;
    private int _gen0, _gen1, _gen2;
    private TimeSpan _pause, _compilation;
    private long _methods;

    internal ulong Added { get; private set; }
    internal int Count => (int)Math.Min(Added, Capacity);

    /// <summary>Starts a new interval, for example after a pause in which nothing was drawn.</summary>
    internal void Interrupt(long now, in GraphicsWorkTotals work)
    {
        _lastEnd = now;
        _lastWork = work;
        ReadRuntime();
    }

    internal ref readonly FrameHistoryEntry Add(in FrameObservation observation)
    {
        ref FrameHistoryEntry entry = ref _entries[Added % Capacity];
        int gen0 = _gen0, gen1 = _gen1, gen2 = _gen2;
        TimeSpan pause = _pause, compilation = _compilation;
        long methods = _methods;
        ReadRuntime();
        entry = new FrameHistoryEntry
        {
            Number = Added,
            Observation = observation,
            IntervalMilliseconds = _lastEnd == 0 ? 0
                : System.Diagnostics.Stopwatch.GetElapsedTime(_lastEnd, observation.EndTick).TotalMilliseconds,
            PipelinesCreated = observation.Work.PipelinesCreated - _lastWork.PipelinesCreated,
            PipelineMilliseconds = observation.Work.PipelineMilliseconds - _lastWork.PipelineMilliseconds,
            BuffersCreated = observation.Work.BuffersCreated - _lastWork.BuffersCreated,
            TexturesUploaded = observation.Work.TexturesUploaded - _lastWork.TexturesUploaded,
            ShadersCompiled = observation.Work.ShadersCompiled - _lastWork.ShadersCompiled,
            Gen0 = _gen0 - gen0, Gen1 = _gen1 - gen1, Gen2 = _gen2 - gen2,
            GarbagePauseMilliseconds = (_pause - pause).TotalMilliseconds,
            MethodsCompiled = _methods - methods, CompilationMilliseconds = (_compilation - compilation).TotalMilliseconds
        };
        entry.Observation.Phases[FramePhase.Outside] = Math.Max(0, entry.IntervalMilliseconds - observation.Phases.Sum());
        _lastEnd = observation.EndTick;
        _lastWork = observation.Work;
        Added++;
        return ref entry;
    }

    /// <summary>Graphics times arrive a few frames later and are added to the frame that caused them.</summary>
    internal void CollectGraphics(IGraphicsFrameObservation source)
    {
        for (int age = 1; age <= Math.Min(Count, GraphicsLookback); age++)
        {
            ref FrameHistoryEntry entry = ref _entries[(Added - (ulong)age) % Capacity];
            if (!entry.Graphics.Available && entry.Observation.SubmittedFence != 0 &&
                source.TryGetPassTimings(entry.Observation.SubmittedFence, out var timings)) entry.Graphics = timings;
        }
    }

    /// <summary>Names the phase that grew most compared with its usual time in the earlier frames of the same state.</summary>
    internal FramePhase FindLongestPhase(ulong number)
    {
        if (number >= Added || Added - number > Capacity) throw new ArgumentOutOfRangeException(nameof(number));
        ref readonly FrameHistoryEntry slow = ref _entries[number % Capacity];
        ulong oldest = Added - (ulong)Count;
        FramePhase longest = FramePhase.Outside;
        double largest = double.NegativeInfinity;
        for (int phase = 0; phase < FramePhaseTimes.Count; phase++)
        {
            int samples = 0;
            for (ulong i = oldest; i < number; i++)
            {
                ref readonly FrameHistoryEntry entry = ref _entries[i % Capacity];
                if (entry.Observation.State == slow.Observation.State) _sorted[samples++] = entry.Observation.Phases[phase];
            }
            Array.Sort(_sorted, 0, samples);
            double excess = slow.Observation.Phases[phase] - (samples == 0 ? 0 : _sorted[samples / 2]);
            if (excess > largest) { largest = excess; longest = (FramePhase)phase; }
        }
        return longest;
    }

    internal FrameHistoryEntry[] Copy()
    {
        var copy = new FrameHistoryEntry[Count];
        ulong oldest = Added - (ulong)copy.Length;
        for (int i = 0; i < copy.Length; i++) copy[i] = _entries[(oldest + (ulong)i) % Capacity];
        return copy;
    }

    private void ReadRuntime()
    {
        _gen0 = GC.CollectionCount(0); _gen1 = GC.CollectionCount(1); _gen2 = GC.CollectionCount(2);
        _pause = GC.GetTotalPauseDuration();
        _methods = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        _compilation = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
    }
}
