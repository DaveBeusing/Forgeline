using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Presentation.WorldTables;

namespace ForgeLine.Presentation;

// Keeps objects and parts in graphics memory and sends only what changed. A frame that is captured with all its input
// gets finished rows from the processor instead. The numbers of the parts and the memory of earlier places are the
// same in both cases, so a capture can follow an ordinary frame at any time.
public sealed partial class SimpleInstanceRenderer
{
    private readonly WorldObjectTables _tables;
    private readonly WorldTableViews? _tableViews;
    private readonly UploadArena _arena;
    private readonly TableWork _tableWork;
    private readonly List<InstanceRenderData> _copies = [];
    private long _tableSelection;
    private long _viewUploadBytes, _frameUploadBytes;
    // Whether the current and the last picture have left the places of their parts in graphics memory.
    private bool _placesKept, _earlierPlacesKept;

    /// <summary>For tests: always or never lets the graphics card write the instances. A captured frame then lacks part of its input.</summary>
    internal bool? WritesFromTables { get; set; }
    internal WorldObjectTables Tables => _tables;
    /// <summary>Bytes of the tables and of everything the graphics card writes from them.</summary>
    internal long TableGraphicsBytes => _tables.GraphicsBytes + (_tableViews?.GraphicsBytes ?? 0) + (_cardObjects?.GraphicsBytes ?? 0) + (_selector?.GraphicsBytes ?? 0) + (_hidden?.GraphicsBytes ?? 0) + SceneryGraphicsBytes + _arena.RetainedBytes;

    private bool UsesTables(IGraphicsCommandContext context) => _tableViews is not null && (WritesFromTables ?? context.MayUseEarlierFrames);

    private void CountUpload(long bytes) { _viewUploadBytes += bytes; _frameUploadBytes += bytes; }

    // All views of a frame share one selection, so the first one does this for the others.
    private void FollowSelection()
    {
        if (_tableSelection == Selections) return;
        _tableSelection = Selections;
        FollowTables(_selectionInput.World);
        for (int i = 0; i < _activeBlocks; i++)
            foreach ((int root, int parts) in CollectionsMarshal.AsSpan(_blocks[i].Objects)) _tables.Reserve(root, parts);
        if (_parallel) _workers!.Run(_activeBlocks, _tableWork);
        else for (int i = 0; i < _activeBlocks; i++) _tableWork.Run(i, 0);
        for (int i = 0; i < _activeBlocks; i++) _tables.Send(CollectionsMarshal.AsSpan(_blocks[i].ChangedPlaces));
    }

    private void FollowTables(RenderWorld world)
    {
        if (!_tables.Follow(world)) return;
        _tableViews?.Reset(); _selector?.Reset(); _hidden?.Reset(); _hidingBenefit.Reset();
        _placesKept = _earlierPlacesKept = _cardPlacesKept = false;
        Array.Clear(_shownParts);
    }

    private sealed class TableWork(SimpleInstanceRenderer owner) : IBlockWork
    {
        public void Run(int block, int worker)
        {
            SelectionBlock source = owner._blocks[block];
            source.Places.Clear(); source.ChangedPlaces.Clear();
            int part = 0;
            foreach ((int root, int parts) in CollectionsMarshal.AsSpan(source.Objects))
            {
                int place = owner._tables.PartsOf(root);
                uint slot = (uint)owner._tables.SlotOf(root);
                for (int end = part + parts; part < end; part++, place++)
                {
                    PartRecord record = source.Records[part];
                    if (record.Object != PartRecord.NoObject) record.Object = slot;
                    if (owner._tables.Differs(place, record)) source.ChangedPlaces.Add(place);
                    source.Places.Add(place);
                }
            }
        }
    }

    /// <param name="slot">Zero for the main view, then one for every shadow view.</param>
    private IGraphicsBuffer WriteTableInstances(IGraphicsCommandContext context, int count, int view, int slot, bool highlighting)
    {
        _arena.Begin(context.FrameIndex);
        long before = _arena.WrittenBytes;
        _tables.Upload(context, _arena);
        uint[] list = _gatherList = _tableViews!.List(slot, count);
        Gather(view, highlighting);
        _gatherList = null;
        _copies.Clear();
        for (int batchIndex = 0; batchIndex < _activeBatchCount; batchIndex++)
        {
            InstanceBatch batch = _batches[batchIndex];
            int write = batch.InstanceOffset + batch.Planned;
            foreach (PartAddress part in batch.Parts.Items) list[write++] = (uint)_blocks[part.Block].Places[part.Index];
            foreach (InstanceRenderData copy in batch.Copies.Items)
            {
                list[write++] = WorldTableViews.CopyFlag | (uint)_copies.Count;
                _copies.Add(copy);
            }
        }
        bool keepsPlaces = _motionPipeline is not null && _views[view].IsMain;
        IGraphicsBuffer rows = _tableViews.WriteInstances(context, _arena, _tables, slot, count, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_copies)),
            WorldMoment.Create(_selectionInput.Alpha, _selectionInput.PresentationSeconds, _selectionInput.Matrices), keepsPlaces);
        _placesKept |= keepsPlaces;
        CountUpload(_arena.WrittenBytes - before);
        return rows;
    }

    private void ReleaseTables()
    {
        _tables.Dispose(); _tableViews?.Dispose(); _cardObjects?.Dispose(); _selector?.Dispose(); _hidden?.Dispose(); _arena.Dispose(); ReleaseScenery();
    }
}
