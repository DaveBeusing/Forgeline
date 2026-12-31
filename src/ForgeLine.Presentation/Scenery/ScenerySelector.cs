using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.WorldSelection;
using ForgeLine.Presentation.WorldTables;

namespace ForgeLine.Presentation;

/// <summary>The lists that one selection fills. The first five are views, the last one repeats what moves in the main view.</summary>
internal static class SceneryList { internal const int Main = 0, FirstShadow = 1, Views = 5, Motion = 5, Count = 6; }

/// <summary>What the graphics card has counted in the last picture that it has finished.</summary>
internal readonly record struct SceneryCounts(int Visible, int Level0, int Level1, int Level2, int Level3, int Moving, int Parts, int Draws, float KeptShare);

/// <summary>The values that the shader reads at the start of every step.</summary>
internal sealed class SceneryFrame
{
    internal const int Clusters = 0, Groups = 1, ViewScale = 4, LevelScale = 5, PlantDistance = 6, MainRows = 7, ViewDepth = 8, Wind = 12, EarlierWind = 14, Camera = 16,
        Casters = 19, Windy = 20, MotionRows = 21, ThinStart = 22, ThinEnd = 23, CasterHeight = 24, Rows = 25, CropRange = 26;
    private const int Views = 32, ViewWords = 40;
    private readonly uint[] _words = new uint[Views + SceneryList.Views * ViewWords];

    internal ReadOnlySpan<uint> Content => _words;
    internal uint this[int word] { set => _words[word] = value; }
    internal void Set(int word, float value) => _words[word] = BitConverter.SingleToUInt32Bits(value);
    internal void Set(int word, Vector2 value) { Set(word, value.X); Set(word + 1, value.Y); }
    internal void Set(int word, Vector3 value) { Set(word, value.X); Set(word + 1, value.Y); Set(word + 2, value.Z); }
    internal void Set(int word, Vector4 value) { Set(word, value.X); Set(word + 1, value.Y); Set(word + 2, value.Z); Set(word + 3, value.W); }
    internal void Clear() => Array.Clear(_words);

    /// <param name="alone">What the view shows must not depend on the views before it, because they are drawn at other times.</param>
    internal void SetView(int view, in ViewFrustum frustum, in Matrix4x4 projection, float smallestCaster, bool alone)
    {
        Span<uint> target = _words.AsSpan(Views + view * ViewWords, ViewWords);
        SelectionFrameData.WriteView(target, frustum, projection, smallestCaster);
        target[36] = alone ? 1u : 0;
    }
}

/// <summary>Keeps the places of the scenery in graphics memory and creates the visible instances from them.</summary>
internal sealed class ScenerySelector : IDisposable
{
    /// <summary>Room for the parts of the main view. If more are visible, the woods thin out evenly.</summary>
    internal const int MainRows = 196_608;
    /// <summary>Plants that move by themselves are near, so there are never many of them.</summary>
    internal const int MotionRows = 32_768;
    internal const int ArgumentBytes = GraphicsDrawIndexedArguments.SizeInBytes;
    private const int TotalBytes = 128 + 4 * 256 * 4, CountBytes = 128;
    private enum Step { Choose, Budget, Count, Arguments, Write }

    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsComputePipeline[] _steps = new IGraphicsComputePipeline[WorldTableShaders.ScenerySteps];
    private readonly Dictionary<int, (IGraphicsBuffer Buffer, bool Filled)> _readbacks = [];
    private readonly byte[] _countBytes = new byte[CountBytes];
    private readonly int[] _viewParts = new int[SceneryList.Views];
    private IGraphicsBuffer? _items, _clusters, _choices, _totals, _counts, _arguments, _rows, _motionRows;
    private SceneryField? _field;
    private int _groups, _restWords;
    private SettlementBuildingKnowledgeSnapshot? _buildingKnowledge;

    internal ScenerySelector(IGraphicsDevice graphics)
    {
        _graphics = graphics;
        for (int step = 0; step < _steps.Length; step++) _steps[step] = WorldTableShaders.CreateScenery(graphics, step);
    }

    internal SceneryFrame Frame { get; } = new();
    /// <summary>One bit for every place whose item has gone.</summary>
    internal MirroredTable<uint> Removed { get; } = new();
    /// <summary>Two copied faction-authorized bits per original settlement-plan slot, independent of plant population.</summary>
    internal MirroredTable<uint> BuildingStages { get; } = new();
    /// <summary>
    /// What has become of broken items. One word for every cluster names the first of 64 words that hold a
    /// <see cref="SceneryRest"/> for each item. Zero means that nothing in the cluster is broken.
    /// </summary>
    internal MirroredTable<uint> Rests { get; } = new();
    internal MirroredTable<SceneryLook> Looks { get; } = new();
    internal MirroredTable<SceneryGroup> Groups { get; } = new();
    internal IGraphicsBuffer Arguments => _arguments!;
    internal IGraphicsBuffer Rows => _rows!;
    internal IGraphicsBuffer Motion => _motionRows!;
    internal SceneryCounts Counts { get; private set; }
    /// <summary>Parts that a view has drawn in the same picture.</summary>
    internal int PartsIn(int view) => _viewParts[view];
    internal int ArgumentOffset(int list, int group) => (list * _groups + group) * ArgumentBytes;

    internal long GraphicsBytes
    {
        get
        {
            long bytes = Removed.GraphicsBytes + Rests.GraphicsBytes + BuildingStages.GraphicsBytes + Looks.GraphicsBytes + Groups.GraphicsBytes;
            foreach (IGraphicsBuffer? buffer in (IGraphicsBuffer?[])[_items, _clusters, _choices, _totals, _counts, _arguments, _rows, _motionRows]) bytes += (long)(buffer?.Description.SizeInBytes ?? 0);
            return bytes;
        }
    }

    /// <summary>Takes over the scenery of another map. Nothing of the old one stays.</summary>
    internal void Use(SceneryField field)
    {
        if (ReferenceEquals(field, _field)) return;
        Reset();
        _field = field;
        for (int word = (field.Items.Length + 31) / 32; word > 0;) Removed.Set(--word, 0);
        for (int word = field.BuildingStageWordCount; word > 0;)
        {
            // Explicitly upload initial zeroes; newly allocated GPU memory is not a state value.
            BuildingStages.Set(--word, uint.MaxValue); BuildingStages.Set(word, 0);
        }
        _restWords = Math.Max(field.Clusters.Length, 1);
        for (int word = _restWords; word > 0;) { Rests.Set(--word, uint.MaxValue); Rests.Set(word, 0); }
    }

    internal void ObserveBuildings(SettlementBuildingKnowledgeSnapshot? knowledge)
    {
        if (ReferenceEquals(knowledge, _buildingKnowledge)) return;
        SceneryBuildingStages.Update(_field!, BuildingStages, _buildingKnowledge, knowledge);
        _buildingKnowledge = knowledge;
    }

    internal void Remove(int place)
    {
        if (place >= 0) Removed.Set(place >> 5, Removed[place >> 5] | 1u << (place & 31));
    }

    internal void Lay(int place, in SceneryRest rest)
    {
        if (place < 0) return;
        int cluster = place / SceneryCluster.Items;
        if (Rests[cluster] == 0)
        {
            int first = _restWords;
            _restWords += SceneryCluster.Items;
            for (int word = _restWords; word > first;) { Rests.Set(--word, uint.MaxValue); Rests.Set(word, 0); }
            Rests.Set(cluster, (uint)first);
        }
        Rests.Set((int)Rests[cluster] + place % SceneryCluster.Items, rest.Packed);
    }

    /// <param name="shadows">Shadow views of this picture, each with room for the given number of casters.</param>
    internal void Run(IGraphicsCommandContext context, UploadArena arena, TableChanges changes, int groups, int shadows, int casters, bool motion)
    {
        SceneryField field = _field!;
        ReadCounts(context.FrameIndex);
        casters = Math.Clamp(casters, 0, field.Count);
        int main = Math.Min(MainRows, checked(field.Count * 2)), rows = checked(main + shadows * casters), motionRows = motion ? Math.Min(MotionRows, main) : 0;
        Reserve(context, field, groups, rows, motionRows);
        Removed.Upload(context, arena, changes); BuildingStages.Upload(context, arena, changes); Rests.Upload(context, arena, changes);
        Looks.Upload(context, arena, changes); Groups.Upload(context, arena, changes);

        Frame[SceneryFrame.Clusters] = (uint)field.Clusters.Length; Frame[SceneryFrame.Groups] = (uint)_groups;
        Frame[SceneryFrame.MainRows] = (uint)main; Frame[SceneryFrame.Rows] = (uint)rows; Frame[SceneryFrame.Casters] = (uint)casters; Frame[SceneryFrame.MotionRows] = (uint)motionRows;
        (IGraphicsBuffer values, int offset) = arena.Write(Frame.Content);
        context.ClearBuffer(_totals!); context.ClearBuffer(_counts!);

        Begin(Step.Choose);
        context.SetComputeBuffer(1, _items!); context.SetComputeBuffer(2, Looks.Buffer!); context.SetComputeBuffer(3, _clusters!); context.SetComputeBuffer(4, Removed.Buffer!);
        context.SetComputeBuffer(5, BuildingStages.Buffer!); context.SetComputeBuffer(6, Rests.Buffer!);
        context.SetComputeWritableBuffer(0, _choices!); context.SetComputeWritableBuffer(1, _totals!);
        context.Dispatch(field.Clusters.Length);

        Begin(Step.Budget);
        context.SetComputeWritableBuffer(0, _totals!);
        context.Dispatch(1);

        Begin(Step.Count);
        context.SetComputeBuffer(1, _items!); context.SetComputeBuffer(2, Looks.Buffer!); context.SetComputeBuffer(3, _totals!);
        context.SetComputeBuffer(4, BuildingStages.Buffer!); context.SetComputeBuffer(5, Rests.Buffer!);
        context.SetComputeWritableBuffer(0, _choices!); context.SetComputeWritableBuffer(1, _counts!);
        context.Dispatch(field.Clusters.Length);

        Begin(Step.Arguments);
        context.SetComputeBuffer(1, Groups.Buffer!);
        context.SetComputeWritableBuffer(0, _counts!); context.SetComputeWritableBuffer(1, _arguments!); context.SetComputeWritableBuffer(2, _totals!);
        context.Dispatch(1);

        Begin(Step.Write);
        context.SetComputeBuffer(1, _items!); context.SetComputeBuffer(2, Looks.Buffer!); context.SetComputeBuffer(3, _choices!);
        context.SetComputeBuffer(4, BuildingStages.Buffer!); context.SetComputeBuffer(5, Rests.Buffer!);
        context.SetComputeWritableBuffer(0, _counts!); context.SetComputeWritableBuffer(1, _rows!); context.SetComputeWritableBuffer(2, _motionRows!);
        context.Dispatch(field.Clusters.Length);
        KeepCounts(context);

        void Begin(Step step)
        {
            context.SetComputePipeline(_steps[(int)step]);
            context.SetComputeBuffer(0, values, offset);
        }
    }

    private void Reserve(IGraphicsCommandContext context, SceneryField field, int groups, int rows, int motionRows)
    {
        if (_items is null)
        {
            _items = Store<SceneryItem>(field.Items); _clusters = Store<SceneryCluster>(field.Clusters);
            _choices = Writable(field.Items.Length * 4);
            _totals = Writable(TotalBytes);
        }
        if (_groups < groups || _counts is null)
        {
            _groups = Math.Max(groups, 1);
            _counts?.Dispose(); _arguments?.Dispose();
            _counts = Writable(_groups * SceneryList.Count * 4); _arguments = Writable(_groups * SceneryList.Count * ArgumentBytes);
        }
        Ensure(ref _rows, Math.Max(rows, 1), WorldTableViews.RowBytes);
        Ensure(ref _motionRows, Math.Max(motionRows, 1), WorldTableViews.MotionRowBytes);

        IGraphicsBuffer Store<T>(T[] content) where T : unmanaged
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes<T>(content);
            IGraphicsBuffer target = Writable(bytes.Length);
            using IGraphicsBuffer source = _graphics.CreateBuffer(new((ulong)bytes.Length, GraphicsBufferMemory.Upload));
            source.SetData(bytes);
            context.CopyBuffer(source, target, bytes.Length);
            return target;
        }

        void Ensure(ref IGraphicsBuffer? buffer, int records, int bytes)
        {
            if (buffer is not null && buffer.Description.SizeInBytes >= (ulong)records * (ulong)bytes) return;
            buffer?.Dispose();
            buffer = Writable(checked(records * bytes));
        }

        IGraphicsBuffer Writable(int bytes) => _graphics.CreateBuffer(new((ulong)bytes) { Writable = true });
    }

    // A frame number comes back only after the graphics card has finished the frame that had it before.
    private void ReadCounts(int frameIndex)
    {
        if (!_readbacks.TryGetValue(frameIndex, out var readback) || !readback.Filled) return;
        readback.Buffer.GetData<byte>(_countBytes);
        ReadOnlySpan<int> words = MemoryMarshal.Cast<byte, int>(_countBytes);
        Counts = new(words[5], words[6], words[7], words[8], words[9], words[10], words[17], words[22], words[11] / 256f);
        words.Slice(17, SceneryList.Views).CopyTo(_viewParts);
        _readbacks[frameIndex] = (readback.Buffer, false);
    }

    private void KeepCounts(IGraphicsCommandContext context)
    {
        if (!_readbacks.TryGetValue(context.FrameIndex, out var readback)) readback.Buffer = _graphics.CreateBuffer(new(CountBytes, GraphicsBufferMemory.Readback));
        context.CopyBuffer(_totals!, readback.Buffer, CountBytes);
        _readbacks[context.FrameIndex] = (readback.Buffer, true);
    }

    internal void Reset()
    {
        foreach (var readback in _readbacks.Values) readback.Buffer.Dispose();
        _readbacks.Clear();
        foreach (IGraphicsBuffer? buffer in (IGraphicsBuffer?[])[_items, _clusters, _choices, _totals, _counts, _arguments, _rows, _motionRows]) buffer?.Dispose();
        _items = _clusters = _choices = _totals = _counts = _arguments = _rows = _motionRows = null;
        Removed.Reset(); Rests.Reset(); BuildingStages.Reset(); Looks.Reset(); Groups.Reset(); _buildingKnowledge = null;
        _field = null; _groups = 0; Counts = default; Array.Clear(_viewParts);
        Frame.Clear();
    }

    public void Dispose()
    {
        Reset();
        foreach (IGraphicsComputePipeline? step in _steps) step?.Dispose();
    }
}
