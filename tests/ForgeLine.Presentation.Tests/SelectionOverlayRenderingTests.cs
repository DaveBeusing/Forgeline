using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SelectionOverlayRenderingTests
{
    [Theory]
    [InlineData(96, false)]
    [InlineData(144, true)]
    [InlineData(192, false)]
    public void MarqueeIsClippedBlendedAndOutlinedWithReusableBuffer(uint dpi, bool reverse)
    {
        using var graphics = new RecordingDevice();
        using var renderer = new RtsInformationOverlayRenderer(graphics);
        var context = new RecordingContext();
        var snapshot = new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 0, []);
        AxisAlignedBounds bounds = new(new(-100f), new(100f));
        var camera = new RtsCamera();
        Vector2 first = new(-100f, -100f);
        Vector2 second = new(1700f, 1000f);
        var view = RtsInformationLayerView.Empty with
        {
            MinimapEnabled = false, IsDragSelecting = true,
            DragStart = reverse ? second : first, DragCurrent = reverse ? first : second
        };
        renderer.Render(context, camera, snapshot, bounds, view, CombatGroupOverviewView.Empty, dpi);
        Assert.True(graphics.Pipeline!.AlphaBlendEnabled);
        Vertex[] vertices = graphics.Buffer!.Vertices;
        Vertex[] fill = vertices.Where(v => v.Color.W == RtsSelectionVisualStyle.MarqueeFillOpacity).ToArray();
        Assert.Equal(6, fill.Length);
        Assert.Contains(fill, v => v.Position == new Vector2(-1, 1));
        Assert.Contains(fill, v => v.Position == new Vector2(1, -1));
        Assert.All(vertices, v =>
        {
            Assert.InRange(v.Position.X, -1f, 1f);
            Assert.InRange(v.Position.Y, -1f, 1f);
        });
        Vertex[] border = vertices.Where(v => v.Color.W == RtsSelectionVisualStyle.MarqueeBorderOpacity).ToArray();
        Assert.Equal(24, border.Length);
        Assert.Equal(30, vertices.Length);
        Assert.All(fill, v => Assert.Equal(new Vector3(RtsSelectionVisualStyle.Selected.X,
            RtsSelectionVisualStyle.Selected.Y, RtsSelectionVisualStyle.Selected.Z),
            new Vector3(v.Color.X, v.Color.Y, v.Color.Z)));
        Assert.All(border, v => Assert.Equal(new Vector3(RtsSelectionVisualStyle.Selected.X,
            RtsSelectionVisualStyle.Selected.Y, RtsSelectionVisualStyle.Selected.Z),
            new Vector3(v.Color.X, v.Color.Y, v.Color.Z)));
        Assert.InRange(RtsSelectionVisualStyle.MarqueeBorderPixels, 1f, 1.5f);
        Assert.Equal(1f - 2f * RtsSelectionVisualStyle.MarqueeBorderPixels / context.Height,
            border[1].Position.Y, 0.00001f);
        var buffer = graphics.Buffer;
        renderer.Render(context, camera, snapshot, bounds, view with { IsDragSelecting = false }, CombatGroupOverviewView.Empty, dpi);
        if (renderer.LastRenderedVertexCount > 0)
        {
            Assert.DoesNotContain(graphics.Buffer!.Vertices,
                v => v.Color.W == RtsSelectionVisualStyle.MarqueeFillOpacity);
        }
        renderer.Render(context, camera, snapshot, bounds, view, CombatGroupOverviewView.Empty, dpi);
        Assert.Same(buffer, graphics.Buffer);
    }

    [Fact]
    public void MarqueeColorAlwaysMatchesPlayerSelectionForAnyDpiOrUiScale()
    {
        Assert.Equal(new Vector4(.25f, 1f, .35f, 1f), RtsSelectionVisualStyle.Selected);
        Assert.InRange(RtsSelectionVisualStyle.MarqueeFillOpacity, .10f, .14f);
        Assert.InRange(RtsSelectionVisualStyle.MarqueeBorderOpacity, .8f, 1f);
        foreach (uint dpi in new uint[] { 96, 144, 192 })
        foreach (float uiScale in new[] { .75f, 1f, 2f })
        {
            using var graphics = new RecordingDevice();
            using var renderer = new RtsInformationOverlayRenderer(graphics);
            var context = new RecordingContext();
            var snapshot = new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 0, []);
            var view = RtsInformationLayerView.Empty with
            {
                MinimapEnabled = false, IsDragSelecting = true,
                DragStart = new(30, 40), DragCurrent = new(230, 240)
            };
            renderer.Render(context, new RtsCamera(), snapshot, new AxisAlignedBounds(new(-100f), new(100f)),
                view, CombatGroupOverviewView.Empty, dpi, uiScale);
            var vertices = graphics.Buffer!.Vertices;
            Assert.Equal(30, vertices.Length);
            Assert.Equal(6, vertices.Count(v => v.Color.W == RtsSelectionVisualStyle.MarqueeFillOpacity));
            Assert.Equal(24, vertices.Count(v => v.Color.W == RtsSelectionVisualStyle.MarqueeBorderOpacity));
        }
    }

    [Fact]
    public void FeedbackExpiresByFrameTimeAndAttackHasAdditionalShape()
    {
        var feedback = new RtsCommandFeedback();
        var draw = new DebugDraw { Enabled = true };
        feedback.Show(Vector3.Zero, valid: true);
        feedback.Draw(draw);
        Assert.Equal(10, draw.Lines.Length); // four corners and a cross
        draw.Clear();
        feedback.Show(Vector3.Zero, valid: true, attack: true);
        feedback.Draw(draw);
        Assert.Equal(10, draw.Lines.Length); // Local intent has no accepted attack circle.
        draw.Clear();
        feedback.TrackSubmission(1, new(1));
        feedback.ObserveSubmission(1, new PlayerCommandSubmissionReceipt(new(1), new(1), PlayerCommandKind.Tactical,
            default, new(1), new(2), 1, true, default));
        feedback.ObserveResult(new PlayerCommandResultReadModel(new(1), new(1), PlayerCommandKind.Tactical,
            PlayerCommandFeedbackState.Accepted, 1, 0, default, default, new(2)));
        feedback.Draw(draw);
        Assert.Equal(22, draw.Lines.Length);
        draw.Clear();
        feedback.Show(Vector3.Zero, valid: false);
        feedback.Draw(draw);
        Assert.Equal(2, draw.Lines.Length);
        feedback.Advance(TimeSpan.FromMilliseconds(801));
        draw.Clear();
        feedback.Draw(draw);
        Assert.Empty(draw.Lines.ToArray());
        feedback.Show(Vector3.Zero, true);
        feedback.Clear();
        Assert.False(feedback.IsVisible);
    }

    [Theory]
    [InlineData(96)]
    [InlineData(192)]
    public void SharedHudGeometryBlocksWorldInputButLeavesTheWorldAvailable(uint dpi)
    {
        var layout = GameplayHudLayout.Create(1920,1080,dpi);
        foreach(var rect in new[]{layout.TopStatusBar,layout.Minimap})
            Assert.True(HudInteractionContext.BlocksWorldPointer(new(rect.X+1,rect.Y+1),layout,true));
        Assert.False(HudInteractionContext.BlocksWorldPointer(new(960,540),layout,true));
        Assert.False(HudInteractionContext.BlocksWorldPointer(new(30,1050),layout,true));
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Vertex(Vector2 Position, Vector4 Color);

    internal sealed class RecordingDevice : IGraphicsDevice
    {
        public List<RecordingBuffer> Buffers { get; } = [];
        public List<GraphicsPipelineDescription> Pipelines { get; } = [];
        public GraphicsPipelineDescription? Pipeline { get; private set; }
        public RecordingBuffer? Buffer { get; private set; }
        public GraphicsDiagnostics Diagnostics => throw new NotSupportedException();
        public IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description)
        {
            Pipeline = description;
            Pipelines.Add(description);
            return new RecordingPipeline(description);
        }
        public IGraphicsBuffer CreateBuffer(GraphicsBufferDescription description)
        {
            Buffer = new(description);
            Buffers.Add(Buffer);
            return Buffer;
        }
        public void RenderFrame(GraphicsColor color, Action<IGraphicsCommandContext>? commands = null) => commands?.Invoke(new RecordingContext());
        public void Resize(int width, int height) { }
        public void WaitForIdle() { }
        public void Dispose() { }
    }

    private sealed class RecordingPipeline(GraphicsPipelineDescription description) : IGraphicsPipeline
    {
        public GraphicsPipelineDescription Description => description;
        public void Dispose() { }
    }

    internal sealed class RecordingBuffer(GraphicsBufferDescription description) : IGraphicsBuffer
    {
        public GraphicsBufferDescription Description => description;
        public Vertex[] Vertices { get; private set; } = [];
        public void SetData<T>(ReadOnlySpan<T> data, int offsetInBytes = 0) where T : unmanaged =>
            Vertices = MemoryMarshal.Cast<byte, Vertex>(MemoryMarshal.AsBytes(data)).ToArray();
        public void Dispose() { }
    }

    internal sealed class RecordingContext : IGraphicsCommandContext
    {
        public int Width { get; init; } = 1600;
        public int Height { get; init; } = 900;
        public int FrameIndex => 0;
        public void SetViewport(float x, float y, float width, float height) { }
        public void SetScissor(int left, int top, int right, int bottom) { }
        public void SetPipeline(IGraphicsPipeline pipeline) { }
        public void SetVertexBuffer(IGraphicsBuffer buffer, int strideInBytes, int offsetInBytes = 0, int inputSlot = 0) { }
        public void SetIndexBuffer(IGraphicsBuffer buffer, GraphicsIndexFormat format, int offsetInBytes = 0) { }
        public void SetVertexConstants(ReadOnlySpan<float> values) { }
        public void SetPixelTexture(int slot, IGraphicsTexture texture) { }
        public void Draw(int vertexCount, int startVertex = 0) { }
        public void DrawIndexed(int indexCount, int startIndex = 0, int baseVertex = 0) { }
        public void DrawIndexedInstanced(int indexCount, int instanceCount, int startIndex = 0, int baseVertex = 0, int startInstance = 0) { }
    }
}
