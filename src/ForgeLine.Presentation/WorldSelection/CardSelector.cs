using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Presentation.WorldTables;

namespace ForgeLine.Presentation.WorldSelection;

/// <summary>The lists that one selection fills. The first five are real views, the others show objects of the main view again.</summary>
internal static class CardView
{
    internal const int Main = 0, FirstShadow = 1, RealViews = 5, Silhouette = 5, Outline = 6, Motion = 7, Count = 8;
    /// <summary>Marked objects count every color separately.</summary>
    internal const int CountedLists = Count + 4;
}

/// <summary>The values that the shader reads at the start of every step.</summary>
internal sealed class SelectionFrameData
{
    internal const int Words = 328, Moment = 4, ViewScale = 5, LevelScale = 6, ViewDepth = 8, Wind = 12, SceneryShare = 14, UnitScale = 15,
        Camera = 16, PlantDistance = 19, Casters = 20, Player = 21, HighlightMode = 22, OutlineCount = 23, SilhouetteTolerance = 29, OutlineTolerance = 30;
    private const int Views = 64, ViewWords = 40, Colors = 304, Directions = 32;
    private readonly uint[] _words = new uint[Words];

    internal ReadOnlySpan<uint> Content => _words;
    internal uint this[int word] { set => _words[word] = value; }
    internal void Set(int word, float value) => _words[word] = BitConverter.SingleToUInt32Bits(value);
    internal void Set(int word, Vector4 value) { Set(word, value.X); Set(word + 1, value.Y); Set(word + 2, value.Z); Set(word + 3, value.W); }
    internal void Set(int word, Vector3 value) { Set(word, value.X); Set(word + 1, value.Y); Set(word + 2, value.Z); }
    internal void Clear() => Array.Clear(_words);

    internal void SetView(int view, in ViewFrustum frustum, in Matrix4x4 projection, float smallestCaster)
    {
        int start = Views + view * ViewWords;
        Span<Plane> planes = stackalloc Plane[ViewFrustum.PlaneCount];
        frustum.CopyPlanes(planes);
        for (int i = 0; i < planes.Length; i++) Set(start + i * 4, new Vector4(planes[i].Normal, planes[i].D));
        Set(start + 24, new Vector4(projection.M11, projection.M21, projection.M31, projection.M41));
        Set(start + 28, new Vector4(projection.M12, projection.M22, projection.M32, projection.M42));
        Set(start + 32, smallestCaster);
        this[start + 33] = DirectionalShadowProjection.IsParallel(projection) ? 1u : 0;
        Set(start + 34, DirectionalShadowProjection.CoverLimit);
        this[start + 35] = 1;
    }

    internal void SetColors(bool enemy, Vector4 hidden, Vector4 marked, Vector4 pointed)
    {
        int start = Colors + (enemy ? 12 : 0);
        Set(start, hidden); Set(start + 4, marked); Set(start + 8, pointed);
    }

    internal void SetDirection(int index, Vector2 offset) { Set(Directions + index * 2, offset.X); Set(Directions + index * 2 + 1, offset.Y); }
}

/// <summary>What the graphics card has counted in an earlier picture.</summary>
internal readonly record struct CardCounts(int Visible, int Level0, int Level1, int Level2, int Parts, int Meshes, int Textured, bool Reduced)
{
    /// <summary>The draw calls of the main view that show at least one part.</summary>
    internal int Draws { get; init; }
    /// <summary>The draw calls of the silhouettes and outlines that show at least one part.</summary>
    internal int HighlightDraws { get; init; }
    internal int SubmittedDraws { get; init; }
    internal int SubmittedHighlights { get; init; }
}

/// <summary>Runs the steps of the selection and keeps the memory that they fill.</summary>
internal sealed class CardSelector : IDisposable
{
    internal const int ArgumentBytes = GraphicsDrawIndexedArguments.SizeInBytes;
    /// <summary>Up to this number of parts every object shows the detail that it should. More memory is only used if even the lowest detail needs it.</summary>
    internal const int UsualRows = 65_536;
    private const int TotalBytes = 128 + 4 * 256 * 4, CountBytes = 96, PlaceBytes = 64, SmallestGroups = 64;
    private enum Step { Mark, Choose, Budget, Count, Arguments, Write }

    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsComputePipeline[] _steps = new IGraphicsComputePipeline[6];
    private readonly SelectionFrameData _frame = new();
    private readonly Dictionary<int, (IGraphicsBuffer Buffer, bool Filled, int Draws, int Highlights, bool MainRecorded)> _readbacks = [];
    private readonly int[] _viewParts = new int[CardView.RealViews];
    private readonly byte[] _countBytes = new byte[CountBytes];
    private IGraphicsBuffer? _marks, _choices, _levels, _totals, _counts, _arguments, _rows, _motionRows, _places, _earlierPlaces;
    private int _objects, _groups;
    private uint _picture;

    internal CardSelector(IGraphicsDevice graphics)
    {
        _graphics = graphics;
        for (int step = 0; step < _steps.Length; step++) _steps[step] = WorldTableShaders.CreateSelection(graphics, step);
    }

    internal SelectionFrameData Frame => _frame;
    internal IGraphicsBuffer Arguments => _arguments!;
    internal IGraphicsBuffer Rows => _rows!;
    internal IGraphicsBuffer MotionRows => _motionRows!;
    /// <summary>Counts of the last picture that the graphics card has finished.</summary>
    internal CardCounts Counts { get; private set; }
    /// <summary>Parts that a view would have shown without a limit, in the same picture.</summary>
    internal int PartsIn(int view) => _viewParts[view];
    internal int ArgumentOffset(int view, int group) => (view * _groups + group) * ArgumentBytes;

    internal long GraphicsBytes
    {
        get
        {
            long bytes = 0;
            foreach (IGraphicsBuffer? buffer in (IGraphicsBuffer?[])[_marks, _choices, _levels, _totals, _counts, _arguments, _rows, _motionRows, _places, _earlierPlaces])
                bytes += (long)(buffer?.Description.SizeInBytes ?? 0);
            return bytes;
        }
    }

    /// <param name="named">Pairs of the place of an object and its marks.</param>
    /// <param name="rows">Room for the instances of all views, and for those of the main view alone.</param>
    /// <param name="stamp">Number of the picture if its motion is needed, otherwise zero.</param>
    internal void Run(IGraphicsCommandContext context, UploadArena arena, WorldObjectTables tables, ObjectSelection selection, int groupCount,
        ReadOnlySpan<uint> named, int rows, int mainRows, uint stamp)
    {
        ReadCounts(context.FrameIndex);
        Reserve(context, tables.ObjectCapacity, groupCount, rows, stamp != 0 ? mainRows : 0);
        LookTable looks = selection.Looks;
        _frame[0] = (uint)tables.ObjectEnd; _frame[1] = ++_picture; _frame[2] = (uint)groupCount; _frame[27] = (uint)_groups;
        _frame[7] = (uint)mainRows; _frame[24] = stamp; _frame[25] = (uint)rows; _frame[26] = (uint)mainRows; _frame[28] = (uint)named.Length / 2;
        (IGraphicsBuffer values, int offset) = arena.Write(_frame.Content);
        int groups = WorldTableViews.Groups(tables.ObjectEnd);

        if (!named.IsEmpty)
        {
            (IGraphicsBuffer list, int listOffset) = arena.Write(named);
            Begin(Step.Mark);
            context.SetComputeBuffer(1, list, listOffset);
            context.SetComputeWritableBuffer(0, _marks!);
            context.Dispatch(WorldTableViews.Groups(named.Length / 2));
        }
        context.ClearBuffer(_totals!); context.ClearBuffer(_counts!);

        Begin(Step.Choose);
        BindObjects();
        context.SetComputeBuffer(4, _marks!);
        context.SetComputeWritableBuffer(0, _choices!);
        context.SetComputeWritableBuffer(1, _levels!);
        context.SetComputeWritableBuffer(2, _totals!);
        context.Dispatch(groups);

        Begin(Step.Budget);
        context.SetComputeWritableBuffer(0, _totals!);
        context.Dispatch(1);

        Begin(Step.Count);
        BindObjects();
        context.SetComputeBuffer(4, looks.Parts.Buffer!);
        context.SetComputeBuffer(5, _totals!);
        context.SetComputeBuffer(6, _earlierPlaces!);
        context.SetComputeWritableBuffer(0, _choices!);
        context.SetComputeWritableBuffer(1, _counts!);
        context.SetComputeWritableBuffer(2, _places!);
        context.Dispatch(groups);

        Begin(Step.Arguments);
        context.SetComputeBuffer(1, looks.Groups.Buffer!);
        context.SetComputeWritableBuffer(0, _counts!);
        context.SetComputeWritableBuffer(1, _arguments!);
        context.SetComputeWritableBuffer(2, _totals!);
        context.Dispatch(1);

        Begin(Step.Write);
        BindObjects();
        context.SetComputeBuffer(4, looks.Parts.Buffer!);
        context.SetComputeBuffer(5, _choices!);
        context.SetComputeBuffer(6, _earlierPlaces!);
        context.SetComputeWritableBuffer(0, _counts!);
        context.SetComputeWritableBuffer(1, _rows!);
        context.SetComputeWritableBuffer(2, _motionRows!);
        context.Dispatch(groups);
        KeepCounts(context);

        void Begin(Step step)
        {
            context.SetComputePipeline(_steps[(int)step]);
            context.SetComputeBuffer(0, values, offset);
        }

        void BindObjects()
        {
            context.SetComputeBuffer(1, tables.Objects);
            context.SetComputeBuffer(2, selection.Records.Buffer!);
            context.SetComputeBuffer(3, looks.Looks.Buffer!);
        }
    }

    /// <summary>The places of this picture become the earlier ones of the next.</summary>
    internal void KeepPlaces() => (_places, _earlierPlaces) = (_earlierPlaces, _places);

    private void Reserve(IGraphicsCommandContext context, int objects, int groups, int rows, int motionRows)
    {
        if (_objects < objects || _marks is null)
        {
            _objects = objects;
            Replace(ref _marks, objects * 4); Replace(ref _choices, objects * 4); Replace(ref _levels, objects * 8);
            context.ClearBuffer(_marks!); context.ClearBuffer(_levels!);
        }
        if (_groups < groups || _counts is null)
        {
            _groups = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(groups, SmallestGroups));
            Replace(ref _counts, _groups * CardView.CountedLists * 4); Replace(ref _arguments, _groups * CardView.Count * ArgumentBytes);
        }
        if (_totals is null) Replace(ref _totals, TotalBytes);
        Ensure(ref _rows, rows, WorldTableViews.RowBytes);
        Ensure(ref _motionRows, Math.Max(1, motionRows), WorldTableViews.MotionRowBytes);
        int places = motionRows > 0 ? _objects : 1;
        if (Missing(_places, places, PlaceBytes))
        {
            Replace(ref _places, checked(places * PlaceBytes)); Replace(ref _earlierPlaces, checked(places * PlaceBytes));
            context.ClearBuffer(_places!); context.ClearBuffer(_earlierPlaces!);
        }

        void Ensure(ref IGraphicsBuffer? buffer, int records, int bytes)
        {
            if (Missing(buffer, records, bytes)) Replace(ref buffer, checked((int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(records, 1024)) * bytes));
        }

        static bool Missing(IGraphicsBuffer? buffer, int records, int bytes) => buffer is null || buffer.Description.SizeInBytes < (ulong)records * (ulong)bytes;
    }

    private void Replace(ref IGraphicsBuffer? buffer, int bytes)
    {
        IGraphicsBuffer replacement = _graphics.CreateBuffer(new((ulong)bytes) { Writable = true });
        buffer?.Dispose();
        buffer = replacement;
    }

    // A frame number comes back only after the graphics card has finished the frame that had it before.
    private void ReadCounts(int frameIndex)
    {
        if (!_readbacks.TryGetValue(frameIndex, out var readback) || !readback.Filled) return;
        readback.Buffer.GetData<byte>(_countBytes);
        ReadOnlySpan<int> words = MemoryMarshal.Cast<byte, int>(_countBytes);
        Counts = new(words[16] + words[17] + words[18], words[16], words[17], words[18], words[20] != 0 ? words[8] : words[0], words[21], words[22], words[20] != 0)
        {
            Draws = readback.MainRecorded ? words[19] & 0xffff : 0,
            HighlightDraws = readback.MainRecorded ? words[19] >> 16 & 0xffff : 0,
            SubmittedDraws = readback.Draws, SubmittedHighlights = readback.Highlights
        };
        words[..CardView.RealViews].CopyTo(_viewParts);
        _readbacks[frameIndex] = (readback.Buffer, false, 0, 0, false);
    }

    private void KeepCounts(IGraphicsCommandContext context)
    {
        if (!_readbacks.TryGetValue(context.FrameIndex, out var readback))
            readback.Buffer = _graphics.CreateBuffer(new(CountBytes, GraphicsBufferMemory.Readback));
        context.CopyBuffer(_totals!, readback.Buffer, CountBytes);
        _readbacks[context.FrameIndex] = (readback.Buffer, true, 0, 0, false);
    }

    /// <summary>Pairs actual main-view submissions with the GPU counts copied for this same frame slot.</summary>
    internal void NoteMainDraws(int frameIndex, int draws, int highlights)
    {
        var readback = _readbacks[frameIndex];
        _readbacks[frameIndex] = (readback.Buffer, readback.Filled, draws, highlights, true);
    }

    /// <summary>Forgets everything that a match has left.</summary>
    internal void Reset()
    {
        foreach (var readback in _readbacks.Values) readback.Buffer.Dispose();
        _readbacks.Clear();
        foreach (IGraphicsBuffer? buffer in (IGraphicsBuffer?[])[_marks, _choices, _levels, _totals, _counts, _arguments, _rows, _motionRows, _places, _earlierPlaces]) buffer?.Dispose();
        _marks = _choices = _levels = _totals = _counts = _arguments = _rows = _motionRows = _places = _earlierPlaces = null;
        _objects = _groups = 0; Counts = default; Array.Clear(_viewParts);
        _frame.Clear();
    }

    public void Dispose()
    {
        Reset();
        foreach (IGraphicsComputePipeline? step in _steps) step?.Dispose();
    }
}
