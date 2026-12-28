using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Game;
using ForgeLine.Presentation.WorldTables;

namespace ForgeLine.Presentation.WorldSelection;

/// <summary>Objects with the same key are drawn from the same parts.</summary>
internal readonly record struct LookKey(UnitFeaturePresentationMetadata Unit, BuildingFeaturePresentationMetadata Building,
    InfrastructureFeaturePresentationMetadata Infrastructure, WorldFeaturePresentationMetadata World,
    ConveyorModule Module, string? ConveyorState, uint DebugIdentity)
{
    internal static LookKey Of(in RenderInstance instance)
    {
        bool plain = !instance.UnitFeature.IsSpecified && !instance.BuildingFeature.IsSpecified && !instance.InfrastructureFeature.IsSpecified &&
            !instance.WorldFeature.IsSpecified && !instance.ConveyorFeature.IsSpecified;
        return new(instance.UnitFeature with { AimYawRadians = 0 }, instance.BuildingFeature with { AimYawRadians = 0, ConstructionProgress = 1 },
            instance.InfrastructureFeature, instance.WorldFeature,
            instance.ConveyorFeature.IsSpecified ? instance.ConveyorFeature.Placement.Module : default, instance.ConveyorFeature.State,
            // Objects without any feature get their color from their name.
            plain ? instance.DebugIdentity : 0);
    }
}

/// <summary>A look that is being put together.</summary>
internal sealed class LookDraft
{
    internal float SecondLevel, ThirdLevel;
    internal int Deepest;
    /// <summary>The parts of every level. The field for the object holds the number of their group.</summary>
    internal readonly List<PartRecord>[] Levels = [[], [], []];
    internal Vector3 Lowest { get; private set; }
    internal Vector3 Highest { get; private set; }

    /// <summary>Adds a part whose mesh fills the given box.</summary>
    internal void Add(int level, in PartRecord part, Vector3 lowest, Vector3 highest)
    {
        Levels[level].Add(part);
        Vector3 center = (lowest + highest) / 2, half = (highest - lowest) / 2;
        Vector3 middle = part.Origin + part.X * center.X + part.Y * center.Y + part.Z * center.Z;
        Vector3 reach = Vector3.Abs(part.X) * half.X + Vector3.Abs(part.Y) * half.Y + Vector3.Abs(part.Z) * half.Z;
        Lowest = Vector3.Min(Lowest, middle - reach);
        Highest = Vector3.Max(Highest, middle + reach);
    }

    internal void Clear()
    {
        SecondLevel = ThirdLevel = 0; Deepest = 0;
        Lowest = new(float.PositiveInfinity); Highest = new(float.NegativeInfinity);
        foreach (List<PartRecord> level in Levels) level.Clear();
    }
}

internal interface ILookSource
{
    /// <summary>Fills the draft, or returns false if the object cannot be drawn from fixed parts.</summary>
    bool Describe(in RenderInstance instance, LookDraft draft);
    /// <summary>The numbers of all groups are free again.</summary>
    void Forget();
}

/// <summary>The looks of all objects in the world, each stored once, with the parts of all their detail levels.</summary>
internal sealed class LookTable : IDisposable
{
    private struct Entry
    {
        internal LookKey Key;
        internal int Uses, FirstPart, Stored, Room, Most, Fewest;
    }

    private readonly Dictionary<LookKey, int> _known = [];
    private readonly LookDraft _draft = new();
    private Entry[] _entries = [];
    private int _entryEnd, _partEnd;
    private readonly Stack<int> _freeEntries = [];
    private readonly Stack<int>[] _freeRuns = new Stack<int>[32];
    private int[] _groupUses = [];

    internal MirroredTable<LookRecord> Looks { get; } = new();
    internal MirroredTable<PartRecord> Parts { get; } = new();
    internal MirroredTable<GroupRecord> Groups { get; } = new();
    internal long GraphicsBytes => Looks.GraphicsBytes + Parts.GraphicsBytes + Groups.GraphicsBytes;
    internal int Count => _known.Count;
    /// <summary>Parts of the largest and of the smallest level.</summary>
    internal (int Most, int Fewest) PartsOf(int look) => (_entries[look].Most, _entries[look].Fewest);
    internal int MostParts { get; private set; }
    /// <summary>All numbers of looks are smaller. Some of them may be free.</summary>
    internal int End => _entryEnd;
    /// <summary>How many looks in use draw with this group.</summary>
    internal int UsesOf(int group) => group < _groupUses.Length ? _groupUses[group] : 0;

    /// <summary>Returns the look of an object, or -1 if it has no fixed one. Every look has to be given back.</summary>
    internal int Take(in RenderInstance instance, ILookSource source)
    {
        LookKey key = LookKey.Of(instance);
        if (_known.TryGetValue(key, out int look))
        {
            if (look >= 0) _entries[look].Uses++;
            return look;
        }
        _draft.Clear();
        if (!source.Describe(instance, _draft)) { _known.Add(key, -1); return -1; }
        if (!_freeEntries.TryPop(out look)) look = _entryEnd++;
        if (look >= _entries.Length) Array.Resize(ref _entries, Math.Max(64, _entries.Length * 2));
        _entries[look] = Store(look, key);
        _known.Add(key, look);
        return look;
    }

    internal void Return(int look)
    {
        ref Entry entry = ref _entries[look];
        if (--entry.Uses > 0) return;
        _known.Remove(entry.Key);
        for (int part = entry.FirstPart; part < entry.FirstPart + entry.Stored; part++)
        {
            _groupUses[Parts[part].Object]--;
            Parts.Set(part, default);
        }
        (_freeRuns[BitOperations.Log2((uint)entry.Room)] ??= []).Push(entry.FirstPart);
        Looks.Set(look, default);
        entry = default;
        _freeEntries.Push(look);
    }

    private Entry Store(int look, in LookKey key)
    {
        var record = new LookRecord { SecondLevel = _draft.SecondLevel, ThirdLevel = _draft.ThirdLevel, Deepest = (uint)_draft.Deepest, Lowest = _draft.Lowest, Highest = _draft.Highest };
        int total = 0;
        for (int level = 0; level <= _draft.Deepest; level++) if (!SameAsBefore(level)) total += _draft.Levels[level].Count;
        int room = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, total));
        if (_freeRuns[BitOperations.Log2((uint)room)] is not { } free || !free.TryPop(out int first)) { first = _partEnd; _partEnd += room; }
        int next = first, most = 0, fewest = int.MaxValue;
        for (int level = 0; level <= _draft.Deepest; level++)
        {
            List<PartRecord> parts = _draft.Levels[level];
            most = Math.Max(most, parts.Count); fewest = Math.Min(fewest, parts.Count);
            if (SameAsBefore(level)) { (uint start, uint count) = record.Level(level - 1); record.SetLevel(level, start, count); continue; }
            record.SetLevel(level, (uint)next, (uint)parts.Count);
            foreach (PartRecord part in parts)
            {
                if (part.Object >= _groupUses.Length) Array.Resize(ref _groupUses, (int)BitOperations.RoundUpToPowerOf2(Math.Max(64, part.Object + 1)));
                _groupUses[part.Object]++;
                Parts.Set(next++, part);
            }
        }
        Looks.Set(look, record);
        MostParts = Math.Max(MostParts, most);
        return new() { Key = key, Uses = 1, FirstPart = first, Stored = next - first, Room = room, Most = most, Fewest = fewest };
    }

    private bool SameAsBefore(int level) => level > 0 && CollectionsMarshal.AsSpan(_draft.Levels[level]).SequenceEqual(CollectionsMarshal.AsSpan(_draft.Levels[level - 1]));

    internal void Upload(IGraphicsCommandContext context, UploadArena arena, TableChanges changes)
    {
        Looks.Upload(context, arena, changes);
        Parts.Upload(context, arena, changes);
        Groups.Upload(context, arena, changes);
    }

    internal void Reset()
    {
        _known.Clear(); _freeEntries.Clear(); Array.Clear(_freeRuns); Array.Clear(_groupUses);
        _entries = []; _entryEnd = _partEnd = MostParts = 0;
        Looks.Reset(); Parts.Reset(); Groups.Reset();
    }

    public void Dispose() => Reset();
}
