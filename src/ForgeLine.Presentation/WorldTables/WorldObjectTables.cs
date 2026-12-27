using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Core;
using ForgeLine.Graphics;
using ForgeLine.Presentation.RenderSubmission;

namespace ForgeLine.Presentation.WorldTables;

/// <summary>
/// The objects of one world and their drawn parts in graphics memory. Both keep their place as long as the object is
/// in the snapshot. The processor keeps the same content and sends only what differs. What leaves the snapshot is
/// overwritten with the next frame, so the graphics card never knows more than the player's side. Effects get a place
/// but no content: most of them are drawn as particles, and the few drawn as meshes bring their place with their part.
/// </summary>
internal sealed class WorldObjectTables(IGraphicsDevice graphics) : IDisposable
{
    private const int SmallestTable = 1024, MaximumRunClasses = 31;
    private enum Change : byte { None, Part, All }

    private IGraphicsComputePipeline? _changes;
    private IGraphicsBuffer? _objectBuffer, _partBuffer;

    private PresentationSnapshot? _snapshot, _previousSnapshot;
    // The place of every instance of the snapshot. The second array becomes the first with the next snapshot.
    private int[] _slots = [], _earlierSlots = [];
    private int _count;

    private ObjectRecord[] _objects = [];
    private (EntityId Entity, uint Debug)[] _identities = [];
    private (int Start, int Size)[] _runs = [];
    private Change[] _objectChanges = [];
    private int _objectEnd;
    private readonly Stack<int> _freeObjects = [];
    private readonly List<int> _changedObjects = [];
    // Objects whose two ticks differ. They have to come to rest if the next snapshot does not name them.
    private List<int> _moving = [], _stillMoving = [];
    private readonly Dictionary<(EntityId, uint), int> _search = [];

    private PartRecord[] _parts = [];
    private Change[] _partChanges = [];
    private int _partEnd;
    // Runs of parts have a power of two as their size. Free ones wait in the list of their size.
    private readonly Stack<int>[] _freeRuns = new Stack<int>[MaximumRunClasses];
    private readonly List<int> _changedParts = [];
    private readonly PooledSubmissionList<uint> _message = new();

    internal IGraphicsBuffer Objects => _objectBuffer!;
    internal IGraphicsBuffer Parts => _partBuffer!;
    internal int PartCapacity => _parts.Length;
    internal int ObjectCount => _objectEnd - _freeObjects.Count;
    /// <summary>What the graphics card holds after the last upload.</summary>
    internal ReadOnlySpan<ObjectRecord> ObjectRecords => _objects.AsSpan(0, _objectEnd);
    internal ReadOnlySpan<PartRecord> PartRecords => _parts.AsSpan(0, _partEnd);
    internal long GraphicsBytes => (long)((_objectBuffer?.Description.SizeInBytes ?? 0) + (_partBuffer?.Description.SizeInBytes ?? 0));
    internal int SlotOf(int instance) => _slots[instance];

    /// <summary>Brings the objects to the two ticks that the world shows now. Returns true if another match has begun and nothing is left of the last one.</summary>
    internal bool Follow(RenderWorld world)
    {
        PresentationSnapshot? current = world.CurrentSnapshot, previous = world.PreviousSnapshot;
        if (ReferenceEquals(current, _snapshot) && ReferenceEquals(previous, _previousSnapshot)) return false;
        bool another = _snapshot is not null && current?.SessionId != _snapshot.SessionId;
        if (another) Reset();
        PresentationSnapshot? known = _snapshot;
        _snapshot = current; _previousSnapshot = previous;
        if (current is null) return another;

        int count = current.InstanceCount, earlierCount = _count;
        (_slots, _earlierSlots) = (_earlierSlots, _slots);
        if (_slots.Length < count) _slots = new int[Capacity(count)];
        _count = count;
        bool successor = known is not null && ReferenceEquals(previous, known);
        if (successor && current.Changes is { } changes && changes.Follows(known!.Changes)) FollowChanges(world, changes, earlierCount);
        else FollowAll(world, successor, earlierCount);
        (_moving, _stillMoving) = (_stillMoving, _moving);
        _stillMoving.Clear();
        return another;
    }

    private void FollowChanges(RenderWorld world, InstanceChanges changes, int earlierCount)
    {
        int filled = 0, kept = 0;
        // What is gone gives its place free first, so that what is new can take it.
        foreach (InstanceRun run in changes.Runs)
        {
            for (; kept < run.PreviousIndex; kept++) Remove(_earlierSlots[kept]);
            kept = run.PreviousIndex + run.Length;
            _slots.AsSpan(filled, run.Index - filled).Fill(-1);
            _earlierSlots.AsSpan(run.PreviousIndex, run.Length).CopyTo(_slots.AsSpan(run.Index));
            filled = run.Index + run.Length;
        }
        for (; kept < earlierCount; kept++) Remove(_earlierSlots[kept]);
        _slots.AsSpan(filled, _count - filled).Fill(-1);

        foreach (InstanceChange change in changes.Changed)
        {
            bool added = _slots[change.Index] < 0;
            if (added) _slots[change.Index] = AddObject();
            else if (change.Kind == InstanceChangeKind.Motion) continue;
            Update(world, change.Index, _slots[change.Index], added || (change.Kind & (InstanceChangeKind.Added | InstanceChangeKind.Features)) != 0);
        }
        // Whoever moved in the tick before and is not named now has stopped.
        foreach (int slot in _moving)
        {
            ref ObjectRecord record = ref _objects[slot];
            if (_objectChanges[slot] != Change.None || record.Older == record.Newer) continue;
            record.Turn(record.Newer);
            Mark(_objectChanges, _changedObjects, slot, Change.Part);
        }
    }

    private void FollowAll(RenderWorld world, bool successor, int earlierCount)
    {
        Span<int> earlier = _earlierSlots.AsSpan(0, earlierCount);
        PresentationSnapshot current = _snapshot!;
        if (!successor)
        {
            _search.Clear();
            for (int index = 0; index < earlier.Length; index++) _search[_identities[earlier[index]]] = index;
        }
        for (int index = 0; index < _count; index++)
        {
            int before;
            if (successor) before = world.PreviousIndex(index);
            else
            {
                ref readonly InstanceCore core = ref current.GetCore(index);
                if (!_search.TryGetValue((core.Entity, core.Features.DebugIdentity), out before)) before = -1;
            }
            _slots[index] = -1;
            // Two instances of the same name cannot share a place.
            if (before < 0 || earlier[before] < 0) continue;
            _slots[index] = earlier[before];
            earlier[before] = -1;
        }
        foreach (int slot in earlier) if (slot >= 0) Remove(slot);
        for (int index = 0; index < _count; index++)
        {
            if (_slots[index] < 0) _slots[index] = AddObject();
            Update(world, index, _slots[index], look: true);
        }
        _search.Clear();
    }

    private void Update(RenderWorld world, int index, int slot, bool look)
    {
        ref readonly InstanceCore core = ref _snapshot!.GetCore(index);
        if (core.VfxFeature.IsSpecified) { _identities[slot] = (core.Entity, core.Features.DebugIdentity); Clear(slot); return; }
        RenderTransform newer = core.Transform, older = newer;
        if (_previousSnapshot is { } previousSnapshot && RenderWorld.MovesBetweenTicks(core) && world.PreviousIndex(index) is >= 0 and int previous)
            older = previousSnapshot.GetCore(previous).Transform;
        ref ObjectRecord record = ref _objects[slot];
        _identities[slot] = (core.Entity, core.Features.DebugIdentity);
        Vector3 sway = look ? VegetationVisualMotion.Share(_snapshot.GetInstance(index)) : record.Sway;
        if (older != newer) _stillMoving.Add(slot);
        if (record.Newer == newer && record.Older == older && record.Sway == sway) return;
        if (record.Newer == older && older.Scale == newer.Scale && record.Older.Scale == newer.Scale && record.Sway == sway)
        {
            record.Turn(newer);
            Mark(_objectChanges, _changedObjects, slot, Change.Part);
            return;
        }
        record = ObjectRecord.Create(older, newer, sway);
        Mark(_objectChanges, _changedObjects, slot, Change.All);
    }

    private int AddObject()
    {
        if (_freeObjects.TryPop(out int slot)) return slot;
        slot = _objectEnd++;
        if (slot == _objects.Length)
        {
            int capacity = Capacity(_objectEnd);
            Array.Resize(ref _objects, capacity); Array.Resize(ref _identities, capacity);
            Array.Resize(ref _runs, capacity); Array.Resize(ref _objectChanges, capacity);
        }
        return slot;
    }

    private void Remove(int slot)
    {
        FreeRun(slot);
        _identities[slot] = default;
        Clear(slot);
        _freeObjects.Push(slot);
    }

    private void Clear(int slot)
    {
        if (_objects[slot].Equals(default(ObjectRecord))) return;
        _objects[slot] = default;
        Mark(_objectChanges, _changedObjects, slot, Change.All);
    }

    /// <summary>Makes room for the parts of an object and returns the first place. Earlier parts stay where they are if there is enough room.</summary>
    internal int Reserve(int instance, int parts)
    {
        int slot = _slots[instance];
        if (_runs[slot].Size >= parts) return _runs[slot].Start;
        FreeRun(slot);
        int size = (int)BitOperations.RoundUpToPowerOf2((uint)parts), sizeClass = BitOperations.Log2((uint)size);
        if (_freeRuns[sizeClass] is not { } free || !free.TryPop(out int start))
        {
            start = _partEnd;
            _partEnd = checked(_partEnd + size);
            if (_partEnd > _parts.Length)
            {
                int capacity = Capacity(_partEnd);
                Array.Resize(ref _parts, capacity); Array.Resize(ref _partChanges, capacity);
            }
        }
        _runs[slot] = (start, size);
        return start;
    }

    /// <summary>First place of the parts that <see cref="Reserve"/> gave to this instance.</summary>
    internal int PartsOf(int instance) => _runs[_slots[instance]].Start;

    /// <summary>
    /// Takes over a part and tells whether it has to be sent. Several threads may do this for different objects, but only
    /// one of them may pass the result to <see cref="Send"/>.
    /// </summary>
    internal bool Differs(int place, in PartRecord part)
    {
        ref PartRecord known = ref _parts[place];
        if (!known.SameLook(part)) { known = part; _partChanges[place] = Change.All; return true; }
        if (known.SamePlace(part)) return false;
        known = part;
        if (_partChanges[place] == Change.None) _partChanges[place] = Change.Part;
        return true;
    }

    internal void Send(ReadOnlySpan<int> parts) { foreach (int place in parts) _changedParts.Add(place); }

    /// <summary>Sends all changes since the last call.</summary>
    internal void Upload(IGraphicsCommandContext context, UploadArena arena)
    {
        Grow(context, ref _objectBuffer, _objects.Length, ObjectRecord.Bytes);
        Grow(context, ref _partBuffer, _parts.Length, PartRecord.Bytes);
        if (_changedObjects.Count > 0)
        {
            SendObjects(context, arena, Change.Part);
            SendObjects(context, arena, Change.All);
            foreach (int slot in _changedObjects) _objectChanges[slot] = Change.None;
            _changedObjects.Clear();
        }
        if (_changedParts.Count == 0) return;
        SendParts(context, arena, Change.Part, PartRecord.PlaceWords);
        SendParts(context, arena, Change.All, PartRecord.Words);
        foreach (int place in _changedParts) _partChanges[place] = Change.None;
        _changedParts.Clear();
    }

    private void SendObjects(IGraphicsCommandContext context, UploadArena arena, Change kind)
    {
        _message.Clear();
        foreach (int slot in _changedObjects)
        {
            if (_objectChanges[slot] != kind) continue;
            // The list may name an object twice.
            _objectChanges[slot] = Change.None;
            ReadOnlySpan<uint> words = MemoryMarshal.Cast<ObjectRecord, uint>(_objects.AsSpan(slot, 1));
            int offset = kind == Change.Part && _objects[slot].NewerIsSecond != 0 ? ObjectRecord.SecondHalfOffset : 0;
            Append((uint)(slot * ObjectRecord.Bytes + offset), kind == Change.All ? words : words.Slice(offset / 4, ObjectRecord.HalfWords));
        }
        Apply(context, arena, _objectBuffer!, kind == Change.All ? ObjectRecord.Words : ObjectRecord.HalfWords);
    }

    private void SendParts(IGraphicsCommandContext context, UploadArena arena, Change kind, int words)
    {
        _message.Clear();
        foreach (int place in _changedParts)
        {
            if (_partChanges[place] != kind) continue;
            _partChanges[place] = Change.None;
            Append((uint)place * PartRecord.Bytes, MemoryMarshal.Cast<PartRecord, uint>(_parts.AsSpan(place, 1))[..words]);
        }
        Apply(context, arena, _partBuffer!, words);
    }

    private void Append(uint address, ReadOnlySpan<uint> words)
    {
        _message.Add(address);
        foreach (uint word in words) _message.Add(word);
    }

    private void Apply(IGraphicsCommandContext context, UploadArena arena, IGraphicsBuffer table, int words)
    {
        if (_message.Count == 0) return;
        int count = _message.Count / (words + 1);
        (IGraphicsBuffer source, int offset) = arena.Write(_message.Items);
        context.SetComputePipeline(_changes ??= WorldTableShaders.CreateChanges(graphics));
        context.SetComputeConstants([(uint)count, (uint)words]);
        context.SetComputeBuffer(0, source, offset);
        context.SetComputeWritableBuffer(0, table);
        context.Dispatch(WorldTableViews.Groups(count));
    }

    private void Grow(IGraphicsCommandContext context, ref IGraphicsBuffer? buffer, int records, int recordBytes)
    {
        ulong needed = checked((ulong)Math.Max(records, 1) * (ulong)recordBytes);
        if (buffer is not null && buffer.Description.SizeInBytes >= needed) return;
        IGraphicsBuffer replacement = graphics.CreateBuffer(new(needed) { Writable = true });
        if (buffer is not null)
        {
            context.CopyBuffer(buffer, replacement, checked((int)buffer.Description.SizeInBytes));
            buffer.Dispose();
        }
        buffer = replacement;
    }

    private void FreeRun(int slot)
    {
        (int start, int size) = _runs[slot];
        if (size == 0) return;
        for (int place = start; place < start + size; place++)
        {
            if (_parts[place].Equals(default(PartRecord))) continue;
            _parts[place] = default;
            Mark(_partChanges, _changedParts, place, Change.All);
        }
        (_freeRuns[BitOperations.Log2((uint)size)] ??= []).Push(start);
        _runs[slot] = default;
    }

    private static void Mark(Change[] changes, List<int> changed, int index, Change change)
    {
        if (changes[index] == Change.None) changed.Add(index);
        if (changes[index] < change) changes[index] = change;
    }

    private static int Capacity(int count) => Math.Max(SmallestTable, (int)BitOperations.RoundUpToPowerOf2((uint)count));

    /// <summary>Forgets everything, also in graphics memory. Another match must not see what this one knew.</summary>
    internal void Reset()
    {
        _objectBuffer?.Dispose(); _partBuffer?.Dispose();
        _objectBuffer = _partBuffer = null;
        _snapshot = _previousSnapshot = null;
        _slots = []; _earlierSlots = []; _objects = []; _identities = []; _runs = []; _objectChanges = []; _parts = []; _partChanges = [];
        _count = _objectEnd = _partEnd = 0;
        _freeObjects.Clear(); _changedObjects.Clear(); _changedParts.Clear(); _moving.Clear(); _stillMoving.Clear(); _search.Clear();
        Array.Clear(_freeRuns);
        _message.Release();
    }

    public void Dispose() { Reset(); _changes?.Dispose(); _changes = null; }
}
