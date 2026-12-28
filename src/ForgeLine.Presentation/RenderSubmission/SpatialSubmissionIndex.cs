using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ForgeLine.World;

namespace ForgeLine.Presentation.RenderSubmission;

/// <summary>
/// The box of every instance, kept from tick to tick. Only instances that changed are touched, and a query tests
/// eight boxes with one instruction. Results are in snapshot order.
/// </summary>
internal sealed class SpatialSubmissionIndex
{
    /// <summary>Views that one query can answer together: the main camera and the shadow views.</summary>
    internal const int MaximumViews = 8;
    internal const int GroupSize = 8;
    // Minimum and maximum per axis, then the radius at rest.
    private const int Maximum = 3, Radius = 6, StreamCount = 7;
    // The final test uses other arithmetic, so a box that only just touches a plane stays a candidate.
    private const float Slack = .01f;
    private PresentationSnapshot? _current, _previous;
    private float[] _streams = [], _spare = [];
    // Instances whose box covers a movement. It has to shrink when they stop.
    private readonly List<int> _swept = [];
    private int _capacity, _count, _candidateCount, _viewCount;
    // Candidates of any view, and one block of the same size for every single view.
    private ulong[] _candidateWords = [], _viewWords = [];
    private readonly int[] _rejectedGroups = new int[MaximumViews], _rejectedRoots = new int[MaximumViews];

    internal int GroupCount => (_count + GroupSize - 1) / GroupSize;
    internal int RejectedGroupsOf(int view) => _rejectedGroups[view];
    internal int RejectedRootsOf(int view) => _rejectedRoots[view];
    /// <summary>How often every box was computed again.</summary>
    internal int Rebuilds { get; private set; }
    /// <summary>Boxes computed by the last update.</summary>
    internal int UpdatedRoots { get; private set; }
    internal long RetainedBytes => (long)(_streams.Length + _spare.Length + _swept.Capacity) * 4 + (long)(_candidateWords.Length + _viewWords.Length) * 8;

    internal void Update(RenderWorld world)
    {
        PresentationSnapshot? current = world.CurrentSnapshot, previous = world.PreviousSnapshot;
        if (ReferenceEquals(_current, current) && ReferenceEquals(_previous, previous)) return;
        bool follows = previous is not null && ReferenceEquals(_current, previous) && current!.Changes?.Follows(previous.Changes) == true;
        _current = current; _previous = previous;
        _count = current?.InstanceCount ?? 0;
        UpdatedRoots = 0;
        if (_capacity > 65536 && _count <= 16384) { _streams = _spare = []; _candidateWords = []; _capacity = 0; follows = false; }
        if (follows) Apply(current!, previous!, current!.Changes!);
        else if (current is not null) Rebuild(world, current, previous);
        if (_candidateWords.Length != (_capacity + 63) / 64) _candidateWords = new ulong[(_capacity + 63) / 64];
    }

    private void Rebuild(RenderWorld world, PresentationSnapshot current, PresentationSnapshot? previous)
    {
        if (_capacity < _count) Allocate(_count);
        _swept.Clear();
        int index = 0;
        foreach (ref readonly InstanceCore core in current.Instances.Cores)
        {
            _streams[Radius * _capacity + index] = SweptBounds.RestRadius(core, current.Instances.ClockSeconds);
            int match = previous is null ? -1 : world.PreviousIndex(index);
            if (match < 0) Rest(index, core);
            else Sweep(index, core, current, previous!.Instances.Core(match), previous);
            index++;
        }
        UpdatedRoots = _count;
        Rebuilds++;
    }

    private void Apply(PresentationSnapshot current, PresentationSnapshot previous, InstanceChanges changes)
    {
        RenderInstanceList instances = current.Instances;
        if (!changes.KeepsOrder) MoveRuns(changes.Runs);
        foreach (int index in _swept) Rest(index, instances.Core(index));
        UpdatedRoots = _swept.Count;
        _swept.Clear();
        int run = 0;
        foreach (InstanceChange change in changes.Changed)
        {
            int index = change.Index;
            ref readonly InstanceCore core = ref instances.Core(index);
            if ((change.Kind & InstanceChangeKind.Added) != 0)
            {
                _streams[Radius * _capacity + index] = SweptBounds.RestRadius(core, instances.ClockSeconds);
                Rest(index, core);
                UpdatedRoots++;
                continue;
            }
            while (index >= changes.Runs[run].Index + changes.Runs[run].Length) run++;
            ref readonly InstanceCore prior = ref previous.Instances.Core(index - changes.Runs[run].Index + changes.Runs[run].PreviousIndex);
            // Aim and pose stay inside the box, apart from a figure that begins or ends to be posed.
            if (change.Kind == InstanceChangeKind.Motion && SameSize(core, prior)) continue;
            if (!SameSize(core, prior)) _streams[Radius * _capacity + index] = SweptBounds.RestRadius(core, instances.ClockSeconds);
            Sweep(index, core, current, prior, previous);
            UpdatedRoots++;
        }
    }

    private void Sweep(int index, in InstanceCore core, PresentationSnapshot current, in InstanceCore prior, PresentationSnapshot previous)
    {
        // These appear where they are and are never interpolated.
        bool fixedPlace = core.VfxFeature.IsSpecified || core.DecalFeature.IsSpecified && core.DecalFeature.Surface == DecalSurface.Ground;
        bool sameSize = SameSize(core, prior);
        if (fixedPlace || sameSize && core.Transform.Position == prior.Transform.Position) { Rest(index, core); return; }
        _swept.Add(index);
        if (sameSize)
        {
            var reach = new Vector3(_streams[Radius * _capacity + index]);
            Store(index, Vector3.Min(core.Transform.Position, prior.Transform.Position) - reach,
                Vector3.Max(core.Transform.Position, prior.Transform.Position) + reach);
            return;
        }
        bool finite = SweptBounds.TryResolve(core.ToInstance(current.Instances.ClockSeconds), prior.ToInstance(previous.Instances.ClockSeconds),
            out AxisAlignedBounds bounds);
        if (finite) Store(index, bounds.Minimum, bounds.Maximum);
        else Store(index, new(float.NaN), new(float.NaN));
    }

    private static bool SameSize(in InstanceCore core, in InstanceCore prior) =>
        ReferenceEquals(core.Features, prior.Features) && core.Transform.Scale == prior.Transform.Scale &&
        core.Motion?.IsInfantry == prior.Motion?.IsInfantry &&
        (core.Features.Details is not { } details || details.Field is null && !details.Conveyor.IsSpecified);

    private void Rest(int index, in InstanceCore core)
    {
        var reach = new Vector3(_streams[Radius * _capacity + index]);
        Store(index, core.Transform.Position - reach, core.Transform.Position + reach);
    }

    private void Store(int index, Vector3 minimum, Vector3 maximum)
    {
        // Nobody knows where this is, so no view may drop it.
        if (!SweptBounds.Finite(minimum) || !SweptBounds.Finite(maximum))
        { minimum = new(float.NegativeInfinity); maximum = new(float.PositiveInfinity); }
        float[] streams = _streams;
        int stride = _capacity;
        streams[index] = minimum.X; streams[stride + index] = minimum.Y; streams[2 * stride + index] = minimum.Z;
        streams[3 * stride + index] = maximum.X; streams[4 * stride + index] = maximum.Y; streams[5 * stride + index] = maximum.Z;
    }

    // Something was added or removed: what stays moves in blocks to its new index.
    private void MoveRuns(ReadOnlySpan<InstanceRun> runs)
    {
        float[] source = _streams;
        int sourceStride = _capacity;
        if (_capacity < _count) Allocate(_count);
        else
        {
            if (_spare.Length != source.Length) _spare = new float[source.Length];
            (_streams, _spare) = (_spare, source);
        }
        for (int stream = 0; stream < StreamCount; stream++)
            foreach (InstanceRun run in runs)
                source.AsSpan(stream * sourceStride + run.PreviousIndex, run.Length).CopyTo(_streams.AsSpan(stream * _capacity + run.Index));

        int kept = 0, position = 0;
        for (int i = 0; i < _swept.Count; i++)
        {
            int index = _swept[i];
            while (position < runs.Length && index >= runs[position].PreviousIndex + runs[position].Length) position++;
            if (position == runs.Length) break;
            if (index >= runs[position].PreviousIndex) _swept[kept++] = index - runs[position].PreviousIndex + runs[position].Index;
        }
        _swept.RemoveRange(kept, _swept.Count - kept);
    }

    private void Allocate(int count)
    {
        _capacity = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(count, 64));
        _streams = new float[StreamCount * _capacity];
        _spare = [];
    }

    internal void Query(in ViewFrustum frustum, int count) => Query(new ReadOnlySpan<ViewFrustum>(in frustum), count);

    /// <summary>Tests a workload threshold without changing the last query's candidates or statistics.</summary>
    internal bool HasAtLeastCandidates(in ViewFrustum frustum, int minimum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimum);
        if (minimum == 0) return true;
        if (_count < minimum) return false;
        Span<Plane> planes = stackalloc Plane[ViewFrustum.PlaneCount];
        frustum.CopyPlanes(planes);
        Span<PlaneTest> tests = stackalloc PlaneTest[ViewFrustum.PlaneCount];
        for (int i = 0; i < tests.Length; i++) tests[i] = new(planes[i], _capacity);
        ref float streams = ref MemoryMarshal.GetArrayDataReference(_streams);
        int groups = GroupCount, accepted = 0;
        for (int group = 0; group < groups; group++)
        {
            nuint first = (nuint)(group * GroupSize);
            uint outside = 0;
            for (int i = 0; i < tests.Length && outside != byte.MaxValue; i++)
                outside |= tests[i].Outside(ref streams, first);
            uint inside = ~outside & byte.MaxValue;
            if (group == groups - 1 && _count % GroupSize != 0) inside &= (1u << (_count % GroupSize)) - 1;
            accepted += BitOperations.PopCount(inside);
            if (accepted >= minimum) return true;
        }
        return false;
    }

    internal void Query(ReadOnlySpan<ViewFrustum> frusta, int count)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frusta.Length, MaximumViews);
        ArgumentOutOfRangeException.ThrowIfNotEqual(count, _count);
        _viewCount = frusta.Length;
        int words = (count + 63) / 64, stride = _candidateWords.Length;
        // One view needs no block of its own.
        if (frusta.Length == 1) { _candidateCount = Query(frusta[0], 0, _candidateWords.AsSpan(0, words)); return; }
        if (_viewWords.Length != stride * frusta.Length) _viewWords = new ulong[stride * frusta.Length];
        Span<ulong> union = _candidateWords.AsSpan(0, words);
        union.Clear(); _candidateCount = 0;
        for (int view = 0; view < frusta.Length; view++)
        {
            Span<ulong> block = _viewWords.AsSpan(view * stride, words);
            _candidateCount = Math.Max(_candidateCount, Query(frusta[view], view, block));
            for (int i = 0; i < words; i++) union[i] |= block[i];
        }
    }

    /// <summary>
    /// Finds only the instances that stand in one of the two lists of bits, in any view. Those of the second list also
    /// have to reach over the given plane.
    /// </summary>
    internal void Query(ReadOnlySpan<ViewFrustum> frusta, Plane nearest, ReadOnlySpan<ulong> wanted, ReadOnlySpan<ulong> wantedNear)
    {
        _viewCount = frusta.Length; _candidateCount = 0;
        int words = (_count + 63) / 64, stride = _candidateWords.Length;
        if (frusta.Length > 1 && _viewWords.Length != stride * frusta.Length) _viewWords = new ulong[stride * frusta.Length];
        Span<ulong> found = stackalloc ulong[MaximumViews];
        Span<PlaneTest> tests = stackalloc PlaneTest[frusta.Length * ViewFrustum.PlaneCount];
        Span<Plane> planes = stackalloc Plane[ViewFrustum.PlaneCount];
        for (int view = 0; view < frusta.Length; view++)
        {
            frusta[view].CopyPlanes(planes);
            for (int i = 0; i < planes.Length; i++) tests[view * planes.Length + i] = new(planes[i], _capacity);
            _rejectedGroups[view] = _rejectedRoots[view] = 0;
        }
        var near = new PlaneTest(nearest, _capacity);
        ref float streams = ref MemoryMarshal.GetArrayDataReference(_streams);
        for (int word = 0; word < words; word++)
        {
            found.Clear();
            for (ulong left = wanted[word] | wantedNear[word]; left != 0;)
            {
                int shift = BitOperations.TrailingZeroCount(left) & ~(GroupSize - 1);
                uint always = (uint)(wanted[word] >> shift) & byte.MaxValue, group = always | (uint)(wantedNear[word] >> shift) & byte.MaxValue;
                left &= ~((ulong)byte.MaxValue << shift);
                nuint first = (nuint)(word * 64 + shift);
                if (group != always) group &= always | ~near.Outside(ref streams, first);
                if (group == 0) continue;
                for (int view = 0; view < frusta.Length; view++)
                {
                    uint outside = 0;
                    for (int i = 0; i < ViewFrustum.PlaneCount && (group & ~outside) != 0; i++)
                        outside |= tests[view * ViewFrustum.PlaneCount + i].Outside(ref streams, first);
                    found[view] |= (ulong)(group & ~outside) << shift;
                }
            }
            ulong any = 0;
            for (int view = 0; view < frusta.Length; view++)
            {
                any |= found[view];
                if (frusta.Length > 1) _viewWords[view * stride + word] = found[view];
            }
            _candidateWords[word] = any;
            _candidateCount += BitOperations.PopCount(any);
        }
    }

    private int Query(in ViewFrustum frustum, int view, Span<ulong> words)
    {
        Span<Plane> planes = stackalloc Plane[ViewFrustum.PlaneCount];
        frustum.CopyPlanes(planes);
        Span<PlaneTest> tests = stackalloc PlaneTest[ViewFrustum.PlaneCount];
        for (int i = 0; i < tests.Length; i++) tests[i] = new(planes[i], _capacity);
        ref float streams = ref MemoryMarshal.GetArrayDataReference(_streams);
        int groups = GroupCount, rejectedGroups = 0, accepted = 0;
        words.Clear();
        for (int group = 0; group < groups; group++)
        {
            nuint first = (nuint)(group * GroupSize);
            uint outside = 0;
            for (int i = 0; i < tests.Length && outside != byte.MaxValue; i++)
                outside |= tests[i].Outside(ref streams, first);
            uint inside = ~outside & byte.MaxValue;
            if (group == groups - 1 && _count % GroupSize != 0) inside &= (1u << (_count % GroupSize)) - 1;
            if (inside == 0) { rejectedGroups++; continue; }
            words[group / 8] |= (ulong)inside << group % 8 * GroupSize;
            accepted += BitOperations.PopCount(inside);
        }
        _rejectedGroups[view] = rejectedGroups; _rejectedRoots[view] = _count - accepted;
        return accepted;
    }

    // The corner of a box that lies farthest along the normal of the plane decides.
    private readonly struct PlaneTest(Plane plane, int stride)
    {
        internal readonly Vector256<float> X = Vector256.Create(plane.Normal.X), Y = Vector256.Create(plane.Normal.Y),
            Z = Vector256.Create(plane.Normal.Z), D = Vector256.Create(plane.D);
        internal readonly nuint StreamX = (nuint)((plane.Normal.X >= 0 ? Maximum : 0) * stride),
            StreamY = (nuint)((plane.Normal.Y >= 0 ? Maximum + 1 : 1) * stride),
            StreamZ = (nuint)((plane.Normal.Z >= 0 ? Maximum + 2 : 2) * stride);

        /// <summary>One bit for each of eight boxes that lies completely behind the plane.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal uint Outside(ref float streams, nuint first)
        {
            Vector256<float> distance = Vector256.LoadUnsafe(ref streams, first + StreamX) * X + Vector256.LoadUnsafe(ref streams, first + StreamY) * Y +
                Vector256.LoadUnsafe(ref streams, first + StreamZ) * Z + D;
            // A box without a known place gives no number here and is never outside.
            return Vector256.LessThan(distance, Vector256.Create(-Slack)).ExtractMostSignificantBits();
        }
    }

    /// <summary>Returns one bit for every view of the last query that can see this object.</summary>
    internal int CandidateViews(int source)
    {
        if (_viewCount == 1) return IsCandidate(source) ? 1 : 0;
        int views = 0, stride = _candidateWords.Length;
        for (int view = 0; view < _viewCount; view++)
            views |= (int)(_viewWords[view * stride + source / 64] >> (source % 64) & 1) << view;
        return views;
    }
    internal bool IsCandidate(int source) => (_candidateWords[source / 64] & (1UL << (source % 64))) != 0;
    /// <summary>The candidates among 64 objects, one bit each.</summary>
    internal ulong CandidateWord(int word) => _candidateCount > 0 && word < (_count + 63) / 64 ? _candidateWords[word] : 0;
    internal CandidateEnumerator Candidates() => new(_candidateWords, _candidateCount == 0 ? 0 : (_count + 63) / 64);

    internal struct CandidateEnumerator(ulong[] words, int length)
    {
        private int _word = -1;
        private ulong _remaining;
        internal int Current { get; private set; }
        internal bool MoveNext()
        {
            while (_remaining == 0)
            {
                if (++_word >= length) return false;
                _remaining = words[_word];
            }
            Current = _word * 64 + BitOperations.TrailingZeroCount(_remaining);
            _remaining &= _remaining - 1;
            return true;
        }
    }

    internal void Clear()
    {
        _current = _previous = null; _streams = _spare = []; _swept.Clear(); _swept.TrimExcess();
        _candidateWords = _viewWords = [];
        _capacity = _count = _candidateCount = _viewCount = 0;
    }
}
