using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.WorldSelection;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics;

namespace ForgeLine.Presentation.Tests.WorldSelection;

/// <summary>One instance of a view and the range of the mesh that it shows.</summary>
internal readonly record struct DrawnRow(int IndexCount, int FirstIndex, float[] Words);

/// <summary>Everything that one frame draws. The shadow views come first, then the main view and its motion.</summary>
internal readonly record struct ViewRequest(RtsCamera Camera, RenderWorld World, float Alpha, double? Seconds, int Casters = 1_000_000, int Draws = 1_000_000)
{
    /// <summary>The frame turns out to be a capture, which nobody knew when it was prepared.</summary>
    internal bool Captured { get; init; }
}

/// <summary>Runs the selection of the graphics card and that of the processor and returns what they would draw.</summary>
internal sealed class SelectionStage : IDisposable
{
    internal const int Width = 1600, Height = 900;
    private readonly WindowsPlatform _platform = new();
    private readonly ForgeLine.Platform.IWindow _window;
    private readonly FakeGraphicsDevice _reference;
    private readonly bool _readSceneDepth;
    private readonly Dictionary<(int, ulong), IGraphicsBuffer> _readbacks = [];
    internal IGraphicsDevice Graphics { get; }
    internal int LastMainSubmissionCount { get; private set; }
    internal int LastMainIndirectSubmissionCount { get; private set; }
    internal int LastMainFilledIndirectCount { get; private set; }
    internal int LastMainFilledHighlightCount { get; private set; }
    internal int LastMainLateSubmissionCount { get; private set; }
    internal int LastMainFilledLateCount { get; private set; }

    internal SelectionStage(DirectionalShadowQuality shadows = DirectionalShadowQuality.Medium, bool software = true, bool readSceneDepth = false)
    {
        _readSceneDepth = readSceneDepth;
        _window = _platform.CreateWindow(new("FORGELINE World Selection Test", 64, 64));
        Graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = software, EnableVSync = false, EnableDebugLayer = false });
        Graphics.ConfigureDirectionalShadows(new(shadows));
        Graphics.ConfigureSceneOutput(new(true, 1, false));
        Graphics.ConfigureParticleDepth(true);
        Graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
        _reference = new() { CaptureUploads = true, TemporalAntialiasing = true, DirectionalShadows = new(shadows) };
    }

    internal SimpleInstanceRenderer CreateRenderer(RuntimeAssetCatalog? assets = null) =>
        new(Graphics, assets, unitHighlights: true) { SelectsOnCard = true, WritesFromTables = true, BlendsLevels = false };

    /// <summary>Loads the models of a climate in both devices. Call it before a renderer is created.</summary>
    internal void Use(BiomeLook climate) { climate.Configure(Graphics); climate.Configure(_reference); }

    internal SimpleInstanceRenderer CreateReference(RuntimeAssetCatalog? assets = null) => new(_reference, assets, unitHighlights: true) { SelectsOnCard = false };

    internal static GraphicsShadowCascades Shadows(in ViewRequest request, IGraphicsDevice graphics) =>
        DirectionalShadowProjection.Create(request.Camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows);

    internal List<DrawnRow>[] DrawReference(SimpleInstanceRenderer renderer, ViewRequest request)
    {
        GraphicsShadowCascades shadows = Shadows(request, _reference);
        renderer.Prepare(request.Camera, request.World, new(Width, Height, request.Alpha, shadows, request.Casters, request.Seconds));
        var views = new List<DrawnRow>[shadows.Count + 2];
        for (int view = 0; view < views.Length; view++)
        {
            var context = new FakeGraphicsCommandContext { CaptureDraws = true };
            Record(renderer, context, request, shadows, view);
            views[view] = [];
            foreach (DrawRecord draw in context.Draws)
                AddRows(views[view], draw.IndexCount, draw.StartIndex, MemoryMarshal.Cast<byte, float>(((FakeGraphicsBuffer)draw.Instances).LastUpload),
                    draw.InstanceOffset / 4, draw.InstanceStride / 4, draw.InstanceCount);
        }
        renderer.Submit(); renderer.Retire();
        return views;
    }

    internal List<DrawnRow>[] Draw(SimpleInstanceRenderer renderer, ViewRequest request)
    {
        GraphicsShadowCascades shadows = Shadows(request, Graphics);
        renderer.Prepare(request.Camera, request.World, new(Width, Height, request.Alpha, shadows, request.Casters, request.Seconds));
        var views = new List<DrawnRow>[shadows.Count + 2];
        var records = new List<Call>[views.Length];
        var copies = new Dictionary<IGraphicsBuffer, IGraphicsBuffer>[views.Length];
        Graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            int copied = 0;
            for (int view = 0; view < views.Length; view++)
            {
                var probe = new Probe(context) { MayUseEarlierFrames = !request.Captured, ReadSceneDepth = _readSceneDepth };
                Record(renderer, probe, request, shadows, view);
                records[view] = probe.Calls;
                copies[view] = [];
                // The next view may write the same buffers again.
                foreach (IGraphicsBuffer? buffer in probe.Calls.SelectMany(static call => (IGraphicsBuffer?[])[call.Rows, call.Arguments]))
                {
                    if (buffer is null || copies[view].ContainsKey(buffer)) continue;
                    ulong size = buffer.Description.SizeInBytes;
                    if (!_readbacks.TryGetValue((copied, size), out IGraphicsBuffer? copy)) _readbacks.Add((copied, size), copy = Graphics.CreateBuffer(new(size, GraphicsBufferMemory.Readback)));
                    copied++;
                    context.CopyBuffer(buffer, copy, (int)size);
                    copies[view].Add(buffer, copy);
                }
            }
        });
        renderer.Submit(); renderer.Retire();
        Graphics.WaitForIdle();
        LastMainSubmissionCount = records[shadows.Count].Count;
        LastMainIndirectSubmissionCount = records[shadows.Count].Count(static call => call.Arguments is not null);
        LastMainFilledIndirectCount = LastMainFilledHighlightCount = 0;
        LastMainLateSubmissionCount = LastMainFilledLateCount = 0;
        for (int view = 0; view < views.Length; view++)
        {
            views[view] = [];
            var read = copies[view].ToDictionary(static pair => pair.Key, static pair =>
            {
                var words = new float[pair.Value.Description.SizeInBytes / 4];
                pair.Value.GetData<float>(words);
                return words;
            });
            foreach (Call call in records[view])
            for (int draw = 0; draw < call.Draws; draw++)
            {
                (int indices, int first, int count, int start) = (call.IndexCount, call.FirstIndex, call.Count, 0);
                if (call.Arguments is { } arguments)
                {
                    int offset = call.ArgumentOffset + draw * CardSelector.ArgumentBytes;
                    ReadOnlySpan<int> words = MemoryMarshal.Cast<float, int>(read[arguments].AsSpan(offset / 4, CardSelector.ArgumentBytes / 4));
                    (indices, count, first, start) = (words[0], words[1], words[2], words[4]);
                    // The scenery has lists of its own.
                    if (view == shadows.Count && renderer.Selector is { } selector && ReferenceEquals(arguments, selector.Arguments))
                    {
                        int list = offset / selector.ArgumentOffset(1, 0);
                        if (list == CardView.Late) LastMainLateSubmissionCount++;
                        if (count > 0)
                        {
                            LastMainFilledIndirectCount++;
                            if (list is CardView.Silhouette or CardView.Outline) LastMainFilledHighlightCount++;
                            if (list == CardView.Late) LastMainFilledLateCount++;
                        }
                    }
                }
                AddRows(views[view], indices, first, read[call.Rows], call.Offset / 4 + start * call.Stride / 4, call.Stride / 4, count);
            }
        }
        return views;
    }

    /// <summary>Only runs the selection and reads nothing back.</summary>
    internal void Select(SimpleInstanceRenderer renderer, ViewRequest request)
    {
        GraphicsShadowCascades shadows = Shadows(request, Graphics);
        renderer.Prepare(request.Camera, request.World, new(Width, Height, request.Alpha, shadows, request.Casters, request.Seconds));
        Graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            var probe = new Probe(context) { MayUseEarlierFrames = true };
            for (int view = 0; view < shadows.Count + 2; view++) Record(renderer, probe, request, shadows, view);
        });
        renderer.Submit(); renderer.Retire();
    }

    internal T[] Read<T>(IGraphicsBuffer buffer, int count) where T : unmanaged
    {
        var values = new T[count];
        int bytes = count * Marshal.SizeOf<T>();
        using IGraphicsBuffer copy = Graphics.CreateBuffer(new((ulong)bytes, GraphicsBufferMemory.Readback));
        Graphics.RenderFrame(GraphicsColor.ForgeLineClear, context => context.CopyBuffer(buffer, copy, bytes));
        Graphics.WaitForIdle();
        copy.GetData<T>(values);
        return values;
    }

    private static void Record(SimpleInstanceRenderer renderer, IGraphicsCommandContext context, in ViewRequest request, in GraphicsShadowCascades shadows, int view)
    {
        if (view < shadows.Count) renderer.RenderShadow(context, request.Camera, request.World, request.Alpha, shadows[view], request.Casters, request.Draws, request.Seconds);
        else if (view == shadows.Count) renderer.Render(context, request.Camera, request.World, request.Alpha, request.Seconds);
        else renderer.RenderMotion(context, new(Matrix4x4.Identity, Matrix4x4.Identity));
    }

    private static void AddRows(List<DrawnRow> rows, int indices, int first, ReadOnlySpan<float> words, int offset, int stride, int count)
    {
        for (int i = 0; i < count; i++) rows.Add(new(indices, first, words.Slice(offset + i * stride, stride).ToArray()));
    }

    public void Dispose()
    {
        foreach (IGraphicsBuffer buffer in _readbacks.Values) buffer.Dispose();
        Graphics.Dispose(); _window.Dispose(); _platform.Dispose(); _reference.Dispose();
    }

    private readonly record struct Call(IGraphicsBuffer Rows, int Offset, int Stride, int IndexCount, int FirstIndex, int Count, IGraphicsBuffer? Arguments, int ArgumentOffset, int Draws = 1);

    /// <summary>Runs all compute work, but only remembers the draws.</summary>
    private sealed class Probe(IGraphicsCommandContext inner) : IGraphicsCommandContext
    {
        private IGraphicsBuffer? _rows;
        private int _offset, _stride;
        internal List<Call> Calls { get; } = [];
        public int Width => SelectionStage.Width;
        public int Height => SelectionStage.Height;
        public int FrameIndex => inner.FrameIndex;
        public bool MayUseEarlierFrames { get; init; }
        public bool ReadSceneDepth { get; init; }
        public bool CanReadSceneDepth => ReadSceneDepth && inner.CanReadSceneDepth;
        public (int Width, int Height) SceneDepthSize => inner.SceneDepthSize;
        public void BeginSceneDepthReading() => inner.BeginSceneDepthReading();
        public void EndSceneDepthReading() => inner.EndSceneDepthReading();
        public void SetComputeSceneDepth(int slot) => inner.SetComputeSceneDepth(slot);
        public void SetViewport(float x, float y, float width, float height) { }
        public void SetScissor(int left, int top, int right, int bottom) { }
        public void SetPipeline(IGraphicsPipeline pipeline) { }
        // Refuses pictures that are gone already.
        public void SetPixelTexture(int slot, IGraphicsTexture texture) => ObjectDisposedException.ThrowIf(
            (bool)texture.GetType().GetProperty("IsDisposed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.GetValue(texture)!, texture);
        public void SetIndexBuffer(IGraphicsBuffer buffer, GraphicsIndexFormat format, int offsetInBytes = 0) { }
        public void SetVertexShaderBuffer(IGraphicsBuffer buffer, int offsetInBytes = 0) { }
        public void SetVertexConstants(ReadOnlySpan<float> values) { }
        public void Draw(int vertexCount, int startVertex = 0) => throw new NotSupportedException();
        public void DrawIndexed(int indexCount, int startIndex = 0, int baseVertex = 0) => throw new NotSupportedException();
        public void SetVertexBuffer(IGraphicsBuffer buffer, int strideInBytes, int offsetInBytes = 0, int inputSlot = 0)
        {
            if (inputSlot == 1) (_rows, _offset, _stride) = (buffer, offsetInBytes, strideInBytes);
        }
        public void DrawIndexedInstanced(int indexCount, int instanceCount, int startIndex = 0, int baseVertex = 0, int startInstance = 0) =>
            Calls.Add(new(_rows!, _offset, _stride, indexCount, startIndex, instanceCount, null, 0));
        public void DrawIndexedIndirect(IGraphicsBuffer arguments, int maximumDraws = 1, int offsetInBytes = 0, IGraphicsBuffer? count = null, int countOffsetInBytes = 0) =>
            Calls.Add(new(_rows!, _offset, _stride, 0, 0, 0, arguments, offsetInBytes, maximumDraws));
        public void SetComputePipeline(IGraphicsComputePipeline pipeline) => inner.SetComputePipeline(pipeline);
        public void SetComputeConstants(ReadOnlySpan<uint> values) => inner.SetComputeConstants(values);
        public void SetComputeBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0) => inner.SetComputeBuffer(slot, buffer, offsetInBytes);
        public void SetComputeWritableBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0) => inner.SetComputeWritableBuffer(slot, buffer, offsetInBytes);
        public void SetComputeTexture(int slot, IGraphicsWritableTexture texture, int? mip = null) => inner.SetComputeTexture(slot, texture, mip);
        public void SetComputeWritableTexture(int slot, IGraphicsWritableTexture texture, int mip = 0) => inner.SetComputeWritableTexture(slot, texture, mip);
        public void Dispatch(int groupsX, int groupsY = 1, int groupsZ = 1) => inner.Dispatch(groupsX, groupsY, groupsZ);
        public void ClearBuffer(IGraphicsBuffer buffer, uint value = 0) => inner.ClearBuffer(buffer, value);
        public void CopyBuffer(IGraphicsBuffer source, IGraphicsBuffer target, int sizeInBytes, int sourceOffsetInBytes = 0, int targetOffsetInBytes = 0) =>
            inner.CopyBuffer(source, target, sizeInBytes, sourceOffsetInBytes, targetOffsetInBytes);
    }
}
