using System.Numerics;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation.WorldTables;

/// <summary>What every part needs to know to find its place at one moment.</summary>
internal readonly record struct WorldMoment(float Alpha, Vector2 Wind, Vector4 ViewDepth, float ViewScale)
{
    internal static WorldMoment Create(float alpha, double? presentationSeconds, in CameraMatrices camera) => new(
        float.IsFinite(alpha) ? Math.Clamp(alpha, 0, 1) : 1, VegetationVisualMotion.Wind(presentationSeconds),
        new(camera.View.M13, camera.View.M23, camera.View.M33, camera.View.M43),
        camera.Projection.M22 * RtsVisualReference.Height);
}

/// <summary>
/// Lets the graphics card write the instances of every view from the tables. A view sends the numbers of its parts, and
/// only those that differ from the picture before.
/// </summary>
internal sealed class WorldTableViews : IDisposable
{
    /// <summary>Marks an entry that names a row of this frame instead of a part.</summary>
    internal const uint CopyFlag = 0x8000_0000;
    internal const int RowBytes = 112, MotionRowBytes = 128, PlaceBytes = 48;
    private const int GroupSize = 64, SmallestList = 1024;

    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsComputePipeline _instances;
    private readonly IGraphicsComputePipeline? _instancesWithPlaces, _motion;
    private readonly View?[] _views = new View?[1 + GraphicsShadowCascades.MaximumCount];
    private IGraphicsBuffer? _places, _earlierPlaces, _motionRows;

    internal WorldTableViews(IGraphicsDevice graphics, bool motion)
    {
        _graphics = graphics;
        _instances = WorldTableShaders.CreateInstances(graphics, keepsPlaces: false);
        if (!motion) return;
        _instancesWithPlaces = WorldTableShaders.CreateInstances(graphics, keepsPlaces: true);
        _motion = WorldTableShaders.CreateMotion(graphics);
    }

    internal static int Groups(int count) => (count + GroupSize - 1) / GroupSize;

    internal long GraphicsBytes
    {
        get
        {
            long bytes = Size(_places) + Size(_earlierPlaces) + Size(_motionRows);
            foreach (View? view in _views) if (view is not null) bytes += Size(view.List) + Size(view.Rows);
            return bytes;
            static long Size(IGraphicsBuffer? buffer) => (long)(buffer?.Description.SizeInBytes ?? 0);
        }
    }

    /// <summary>Memory for the numbers of the parts of a view, in the order in which they are drawn.</summary>
    internal uint[] List(int view, int count)
    {
        View target = _views[view] ??= new();
        if (target.Next.Length < count) target.Next = new uint[Capacity(count)];
        return target.Next;
    }

    /// <summary>Writes the instances of a view and returns them.</summary>
    /// <param name="copies">Finished rows that no part stands for.</param>
    /// <param name="keepsPlaces">Remembers where the parts stand, for <see cref="WriteMotion"/>.</param>
    internal IGraphicsBuffer WriteInstances(IGraphicsCommandContext context, UploadArena arena, WorldObjectTables tables, int view, int count,
        ReadOnlySpan<byte> copies, in WorldMoment moment, bool keepsPlaces)
    {
        View target = _views[view]!;
        SendList(context, arena, target, count);
        if (Missing(target.Rows, count, RowBytes)) Replace(ref target.Rows, Capacity(count), RowBytes);
        keepsPlaces &= _instancesWithPlaces is not null;
        if (keepsPlaces && Missing(_places, tables.PartCapacity, PlaceBytes)) Replace(ref _places, tables.PartCapacity, PlaceBytes);

        (IGraphicsBuffer copied, int copiedOffset) = copies.IsEmpty ? (tables.Parts, 0) : arena.Write(copies);
        context.SetComputePipeline(keepsPlaces ? _instancesWithPlaces! : _instances);
        context.SetComputeConstants([(uint)count, Bits(moment.Alpha), Bits(moment.Wind.X), Bits(moment.Wind.Y),
            Bits(moment.ViewDepth.X), Bits(moment.ViewDepth.Y), Bits(moment.ViewDepth.Z), Bits(moment.ViewDepth.W), Bits(moment.ViewScale)]);
        context.SetComputeBuffer(0, tables.Objects);
        context.SetComputeBuffer(1, tables.Parts);
        context.SetComputeBuffer(2, target.List!);
        context.SetComputeBuffer(3, copied, copiedOffset);
        context.SetComputeWritableBuffer(0, target.Rows!);
        if (keepsPlaces) context.SetComputeWritableBuffer(1, _places!);
        context.Dispatch(Groups(count));
        return target.Rows!;

        static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
    }

    /// <summary>Writes where the parts are and where the last picture has shown them. Both pictures must have kept their places.</summary>
    internal IGraphicsBuffer WriteMotion(IGraphicsCommandContext context, UploadArena arena, ReadOnlySpan<uint> parts)
    {
        if (Missing(_motionRows, parts.Length, MotionRowBytes)) Replace(ref _motionRows, Capacity(parts.Length), MotionRowBytes);
        (IGraphicsBuffer list, int offset) = arena.Write(parts);
        context.SetComputePipeline(_motion!);
        context.SetComputeConstants([(uint)parts.Length]);
        context.SetComputeBuffer(0, list, offset);
        context.SetComputeBuffer(1, _places!);
        context.SetComputeBuffer(2, _earlierPlaces!);
        context.SetComputeWritableBuffer(0, _motionRows!);
        context.Dispatch(Groups(parts.Length));
        return _motionRows!;
    }

    /// <summary>The places of this picture become the earlier ones of the next.</summary>
    internal void KeepPlaces() => (_places, _earlierPlaces) = (_earlierPlaces, _places);

    private void SendList(IGraphicsCommandContext context, UploadArena arena, View view, int count)
    {
        if (Missing(view.List, count, sizeof(uint))) { Replace(ref view.List, Capacity(count), sizeof(uint)); view.SentCount = 0; }
        ReadOnlySpan<uint> next = view.Next.AsSpan(0, count), sent = view.Sent.AsSpan(0, Math.Min(count, view.SentCount));
        int first = next.CommonPrefixLength(sent), last = count - 1;
        if (count <= view.SentCount) while (last >= first && next[last] == sent[last]) last--;
        if (last >= first)
        {
            (IGraphicsBuffer source, int offset) = arena.Write(next[first..(last + 1)]);
            context.CopyBuffer(source, view.List!, (last - first + 1) * sizeof(uint), offset, first * sizeof(uint));
        }
        (view.Sent, view.Next) = (view.Next, view.Sent);
        view.SentCount = count;
    }

    private static bool Missing(IGraphicsBuffer? buffer, int records, int recordBytes) =>
        buffer is null || buffer.Description.SizeInBytes < (ulong)records * (ulong)recordBytes;

    private void Replace(ref IGraphicsBuffer? buffer, int records, int recordBytes)
    {
        IGraphicsBuffer replacement = _graphics.CreateBuffer(new(checked((ulong)records * (ulong)recordBytes)) { Writable = true });
        buffer?.Dispose();
        buffer = replacement;
    }

    private static int Capacity(int count) => Math.Max(SmallestList, (int)BitOperations.RoundUpToPowerOf2((uint)count));

    /// <summary>Forgets everything that a match has left.</summary>
    internal void Reset()
    {
        foreach (View? view in _views) { view?.List?.Dispose(); view?.Rows?.Dispose(); }
        Array.Clear(_views);
        _places?.Dispose(); _earlierPlaces?.Dispose(); _motionRows?.Dispose();
        _places = _earlierPlaces = _motionRows = null;
    }

    public void Dispose()
    {
        Reset();
        _instances.Dispose(); _instancesWithPlaces?.Dispose(); _motion?.Dispose();
    }

    private sealed class View
    {
        internal uint[] Next = [], Sent = [];
        internal int SentCount;
        internal IGraphicsBuffer? List, Rows;
    }
}
