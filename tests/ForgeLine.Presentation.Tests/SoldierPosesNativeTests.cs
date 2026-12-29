using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.Simulation;
using Xunit;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class SoldierPosesNativeTests
{
    private const int Width = 480, Height = 320;

    [Theory]
    [InlineData(InfantryAction.Walk, 26, 1, 0)]
    [InlineData(InfantryAction.CrouchFire, 26, 1, 0)]
    [InlineData(InfantryAction.Pinned, 60, 1, 1)]
    public void ThePictureEqualsOneWithVerticesMovedByTheProcessor(InfantryAction action, float distance, double phase, double change)
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Soldiers", Width, Height));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        using var renderer = new SimpleInstanceRenderer(graphics, CardSelectionTests.Assets.Value, unitHighlights: true);
        InfantryAnimationPose pose = new(true, action, .37 * phase, action != InfantryAction.CrouchFire) { From = InfantryAction.Run, FromPhase = .3, FromLoop = true, FromShare = .5 * change };
        var camera = new RtsCamera(new() { InitialDistance = distance });
        RenderInstance squad = SoldierPosesTests.Instance(1, camera.Target, pose);
        RenderWorld world = SoldierPosesTests.World(squad);
        renderer.ConfigureHighlights(new(new PlayerId(1), Selected: [squad.Entity]), new(), 1);
        using var plain = new PlainPipelines(graphics);

        byte[] card = Capture(null), again = Capture(null), processor = Capture(plain);
        Assert.Equal(card, again);
        Assert.Equal(2, plain.Draws.Distinct().Count());
        byte[] standing = Capture(plain with { Pose = false });
        int different = Different(card, processor, 6), moved = Different(card, standing, 6);
        Assert.True(moved > 40, $"The pose changes only {moved} pixels.");
        // Rounding may move an edge by one sample.
        Assert.True(different * 40 <= moved, $"{different} of {moved} pixels differ.");

        byte[] Capture(PlainPipelines? replaced)
        {
            byte[] result = [];
            for (int i = 0; i < 3; i++)
                result = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
                    renderer.Render(replaced is null ? context : new ProcessorContext(context, graphics, replaced, SoldierPosesTests.Squad(squad)), camera, world, 1));
            return result;
        }

        static int Different(byte[] left, byte[] right, int tolerance)
        {
            int count = 0;
            for (int pixel = 0; pixel < left.Length; pixel += 4)
                if (Math.Abs(left[pixel] - right[pixel]) > tolerance || Math.Abs(left[pixel + 1] - right[pixel + 1]) > tolerance || Math.Abs(left[pixel + 2] - right[pixel + 2]) > tolerance) count++;
            return count;
        }
    }

    [Fact]
    public void JointsOnTheGraphicsCardAreReadableBeforeTheyAreBound()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Soldiers", Width, Height));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = true });
        using var renderer = new SimpleInstanceRenderer(graphics, CardSelectionTests.Assets.Value, unitHighlights: true) { WritesFromTables = true };
        var camera = new RtsCamera(new() { InitialDistance = 26 });
        RenderWorld world = SoldierPosesTests.World(SoldierPosesTests.Instance(1, camera.Target, new(true, InfantryAction.Walk, .37, true)));
        int posed = 0;
        for (int i = 0; i < 4; i++)
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, context => { renderer.Render(context, camera, world, 1); posed += (int)renderer.PreparationReuse.DeformedPoses; });
        graphics.WaitForIdle();
        Assert.True(posed > 0);
        // Machines without the debug layer only check that the pictures are drawn.
        Assert.Equal(0, graphics.Diagnostics.Debug.ErrorCount);
    }

    /// <summary>The same pipelines without the joints, and the vertices that belong to them.</summary>
    private sealed record PlainPipelines : IDisposable
    {
        internal PlainPipelines(IGraphicsDevice graphics)
        {
            Material = InstanceMaterialPipeline.CreateTexturedPipeline(graphics, new WorldEnvironmentSettings());
            Hidden = UnitHighlightPipeline.Create(graphics, hiddenOnly: true);
            Outline = UnitHighlightPipeline.Create(graphics, hiddenOnly: false);
        }

        internal IGraphicsPipeline Material { get; }
        internal IGraphicsPipeline Hidden { get; }
        internal IGraphicsPipeline Outline { get; }
        internal bool Pose { get; init; } = true;
        internal List<string> Draws { get; } = [];
        internal List<IGraphicsBuffer> Buffers { get; } = [];

        internal IGraphicsPipeline Of(GraphicsPipelineDescription posed)
        {
            Draws.Add(posed.VertexShader.SourceName);
            return posed.VertexShader.SourceName.StartsWith("InstanceMaterial", StringComparison.Ordinal) ? Material
                : posed.DepthTest == GraphicsDepthTest.HiddenReadOnly ? Hidden : Outline;
        }

        public void Dispose()
        {
            Material.Dispose(); Hidden.Dispose(); Outline.Dispose();
            foreach (IGraphicsBuffer buffer in Buffers) buffer.Dispose();
        }
    }

    /// <summary>Draws posed soldiers with vertices that the processor has moved.</summary>
    private sealed class ProcessorContext(IGraphicsCommandContext inner, IGraphicsDevice graphics, PlainPipelines plain, Func<RuntimeSkinBinding, SoldierSquad> squad) : IGraphicsCommandContext
    {
        private bool _posed;
        public int Width => inner.Width;
        public int Height => inner.Height;
        public int FrameIndex => inner.FrameIndex;
        public void SetViewport(float x, float y, float width, float height) => inner.SetViewport(x, y, width, height);
        public void SetScissor(int left, int top, int right, int bottom) => inner.SetScissor(left, top, right, bottom);
        public void SetPipeline(IGraphicsPipeline pipeline)
        {
            _posed = pipeline.Description.VertexShaderBuffer;
            inner.SetPipeline(_posed ? plain.Of(pipeline.Description) : pipeline);
        }
        public void SetVertexShaderBuffer(IGraphicsBuffer buffer, int offsetInBytes = 0) => Assert.True(_posed);
        public void SetVertexBuffer(IGraphicsBuffer buffer, int strideInBytes, int offsetInBytes = 0, int inputSlot = 0)
        {
            if (inputSlot > 1) return;
            if (!_posed || inputSlot != 0) { inner.SetVertexBuffer(buffer, strideInBytes, offsetInBytes, inputSlot); return; }
            RuntimeSkinBinding skin = SoldierPosesTests.Levels.Value.Single(level => (ulong)level.Data.Mesh.Vertices.Count * 48 == buffer.Description.SizeInBytes);
            RuntimeMeshVertex[] vertices = [.. skin.Data.Mesh.Vertices];
            if (plain.Pose)
            {
                var joints = new Vector4[skin.Parents.Length * 3];
                SoldierPoses.Pose(squad(skin), joints);
                var palette = new Matrix4x4[RuntimeSkinData.MaximumJoints];
                for (int joint = 0; joint < skin.Parents.Length; joint++)
                {
                    Vector4 x = joints[joint * 3], y = joints[joint * 3 + 1], z = joints[joint * 3 + 2];
                    palette[joint] = new(x.X, y.X, z.X, 0, x.Y, y.Y, z.Y, 0, x.Z, y.Z, z.Z, 0, x.W, y.W, z.W, 1);
                }
                skin.Data.Deform(palette, vertices);
            }
            IGraphicsBuffer moved = graphics.CreateBuffer(new(buffer.Description.SizeInBytes, GraphicsBufferMemory.Upload));
            moved.SetData<RuntimeMeshVertex>(vertices);
            plain.Buffers.Add(moved);
            inner.SetVertexBuffer(moved, 48);
        }
        public void SetIndexBuffer(IGraphicsBuffer buffer, GraphicsIndexFormat format, int offsetInBytes = 0) => inner.SetIndexBuffer(buffer, format, offsetInBytes);
        public void SetVertexConstants(ReadOnlySpan<float> values) => inner.SetVertexConstants(values);
        public void SetPixelTexture(int slot, IGraphicsTexture texture) => inner.SetPixelTexture(slot, texture);
        public void SetPixelTexture(int slot, IGraphicsWritableTexture texture) => inner.SetPixelTexture(slot, texture);
        public void Draw(int vertexCount, int startVertex = 0) => inner.Draw(vertexCount, startVertex);
        public void DrawIndexed(int indexCount, int startIndex = 0, int baseVertex = 0) => inner.DrawIndexed(indexCount, startIndex, baseVertex);
        public void DrawIndexedInstanced(int indexCount, int instanceCount, int startIndex = 0, int baseVertex = 0, int startInstance = 0) =>
            inner.DrawIndexedInstanced(indexCount, instanceCount, startIndex, baseVertex, startInstance);
    }
}
