using System.Runtime.CompilerServices;
using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation.RenderSubmission;

internal sealed class SubmissionFrameCache
{
    internal const int PageSize = 256;
    private const int UsualPages = 256;
    // Grows with the number of objects, one page at a time as they come into view.
    private Entry[]?[] _pages = new Entry[UsualPages][];
    private PresentationSnapshot? _current, _previous;
    private float _alpha;
    private double? _seconds;
    private ulong _revision = 1;
    private int _retainedPages, _pageHighWater;
    internal long RetainedBytes => (long)_retainedPages * PageSize * Unsafe.SizeOf<Entry>();
    private int _interpolations, _hits;
    internal int Interpolations => _interpolations;
    internal int Hits => _hits;

    internal void Begin(RenderWorld world, float alpha, double? seconds)
    {
        _interpolations = _hits = 0;
        if (ReferenceEquals(_current, world.CurrentSnapshot) && ReferenceEquals(_previous, world.PreviousSnapshot)
            && _alpha.Equals(alpha) && _seconds == seconds) return;
        if (_current?.SessionId != world.CurrentSnapshot?.SessionId) ClearPages();
        else if (_pageHighWater > UsualPages / 4 && world.InstanceCount <= UsualPages * PageSize / 4)
        {
            int keep = (world.InstanceCount + PageSize - 1) / PageSize;
            for (int page = keep; page < _pageHighWater; page++)
                if (_pages[page] is not null) { _pages[page] = null; _retainedPages--; }
            _pageHighWater = keep;
        }
        _current = world.CurrentSnapshot; _previous = world.PreviousSnapshot; _alpha = alpha; _seconds = seconds;
        int pages = (world.InstanceCount + PageSize - 1) / PageSize;
        if (_pages.Length < pages) Array.Resize(ref _pages, (int)BitOperations.RoundUpToPowerOf2((uint)pages));
        if (++_revision == 0) { ClearPages(); _revision = 1; }
    }

    /// <summary>Makes a page ready for workers. Every page may then be used by one worker at a time.</summary>
    internal Entry[] Reserve(int pageIndex)
    {
        if (_pages[pageIndex] is { } page) return page;
        _retainedPages++; _pageHighWater = Math.Max(_pageHighWater, pageIndex + 1);
        return _pages[pageIndex] = new Entry[PageSize];
    }

    internal ref readonly PreparedRoot Get(RenderWorld world, int index) => ref Get(world, index, ref _interpolations, ref _hits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref readonly PreparedRoot Get(RenderWorld world, int index, ref int interpolations, ref int hits)
    {
        Entry[] page = _pages[index / PageSize] ?? Reserve(index / PageSize);
        ref Entry entry = ref page[index % PageSize];
        if (entry.Revision == _revision) { hits++; return ref entry.Root; }
        interpolations++;
        Prepare(world, index, ref entry.Root); entry.Revision = _revision;
        return ref entry.Root;
    }
    private void Prepare(RenderWorld world, int index, ref PreparedRoot root)
    {
        world.GetInterpolatedInstance(index, _alpha, out root.Instance);
        ref readonly RenderInstance instance = ref root.Instance;
        bool sways = _seconds.HasValue && instance.ResourceField is null && !instance.MechanicalPose.Infantry.IsSpecified;
        root.Bounds = sways ? VegetationVisualMotion.CullingBounds(instance) : SkinPresentationBounds.Resolve(instance);
        root.Transform = instance.Transform.ToMatrix();
    }
    private void ClearPages() { Array.Clear(_pages); _retainedPages = _pageHighWater = 0; }
    internal void Clear() { ClearPages(); _current = _previous = null; }
    internal struct Entry { internal ulong Revision; internal PreparedRoot Root; }
}

// Fields instead of properties, so that nobody copies a whole instance to read or fill it.
internal struct PreparedRoot
{
    internal RenderInstance Instance;
    internal AxisAlignedBounds Bounds;
    internal Matrix4x4 Transform;
}

public readonly record struct SubmissionWorkMetrics(int SnapshotRoots, int Candidates, int Interpolations,
    int PoseCacheHits, int BoundsTests, int MeshResolutions, int MaterialResolutions,
    int AcceptedRoots, int UploadedParts, int DrawnParts, int PipelineBindings, int TextureBindings)
{
    public int DrawnRoots { get; init; }
    public long PreparedRootBytes { get; init; }
    public long SpatialIndexBytes { get; init; }
}
