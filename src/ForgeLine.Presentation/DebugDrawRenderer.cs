using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

public sealed class DebugDrawRenderer : IDisposable
{
    private const int MaxLines = 32_768;
    private const int VertexStride = 28;
    private const int RootConstantCount = 16;

    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsPipeline _pipeline;
    private readonly Dictionary<int, IGraphicsBuffer> _vertexBuffers = new(4);
    private readonly DebugVertex[] _vertices;
    private bool _disposed;
    private readonly ScreenLineVertex[]? _screenVertices;
    private readonly float _lineWidthPixels;
    private readonly int _maximumLines;
    private readonly float _edgePixels;

    public DebugDrawRenderer(
        IGraphicsDevice graphics,
        bool depthEnabled = true,
        float lineWidthPixels = 0.0f,
        int maximumLines = MaxLines,
        float edgePixels = 0.0f)
    {
        ArgumentNullException.ThrowIfNull(graphics);

        _graphics = graphics;
        if (!float.IsFinite(lineWidthPixels) || lineWidthPixels < 0.0f || lineWidthPixels > 8.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(lineWidthPixels));
        }
        if (!float.IsFinite(edgePixels) || edgePixels < 0.0f || edgePixels > 4.0f || (edgePixels > 0.0f && lineWidthPixels == 0.0f))
        {
            throw new ArgumentOutOfRangeException(nameof(edgePixels));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumLines, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumLines, MaxLines);
        _maximumLines = maximumLines;
        _lineWidthPixels = lineWidthPixels;
        _edgePixels = edgePixels;
        _vertices = lineWidthPixels > 0.0f ? [] : new DebugVertex[maximumLines * 2];
        if (lineWidthPixels > 0.0f)
        {
            _screenVertices = new ScreenLineVertex[maximumLines * (edgePixels > 0.0f ? 12 : 6)];
        }
        _pipeline =
            _screenVertices is not null ? CreateScreenLinePipeline(graphics, depthEnabled) : CreatePipeline(
                graphics,
                depthEnabled);
    }

    public DebugDrawRenderDiagnostics LastDiagnostics { get; private set; }

    public void Render(
        IGraphicsCommandContext context,
        RtsCamera camera,
        DebugDraw debugDraw,
        float uiScale = 1.0f)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(debugDraw);

        ReadOnlySpan<DebugLine> lines = debugDraw.Lines;
        if (!debugDraw.Enabled || lines.IsEmpty)
        {
            LastDiagnostics = default;
            return;
        }

        int renderedLines = Math.Min(lines.Length, _maximumLines);
        if (_screenVertices is not null)
        {
            RenderScreenLines(context, camera, lines, renderedLines, uiScale);
            return;
        }
        int vertexCount = renderedLines * 2;

        for (int index = 0; index < renderedLines; index++)
        {
            DebugLine line = lines[index];
            int vertexIndex = index * 2;
            _vertices[vertexIndex] =
                new DebugVertex(line.Start, line.Color);
            _vertices[vertexIndex + 1] =
                new DebugVertex(line.End, line.Color);
        }

        IGraphicsBuffer vertexBuffer = GetFrameVertexBuffer(context.FrameIndex);
        vertexBuffer.SetData<DebugVertex>(
            _vertices.AsSpan(0, vertexCount));

        CameraMatrices matrices =
            camera.GetMatrices(context.Width, context.Height);

        Span<float> constants =
            stackalloc float[RootConstantCount];
        WriteMatrix(matrices.ViewProjection, constants);

        context.SetPipeline(_pipeline);
        context.SetVertexConstants(constants);
        context.SetVertexBuffer(vertexBuffer, VertexStride);
        context.Draw(vertexCount);

        LastDiagnostics = new DebugDrawRenderDiagnostics(
            lines.Length,
            renderedLines,
            lines.Length - renderedLines,
            1);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (IGraphicsBuffer vertexBuffer in _vertexBuffers.Values)
        {
            vertexBuffer.Dispose();
        }

        _vertexBuffers.Clear();
        _pipeline.Dispose();
        _disposed = true;
    }

    private IGraphicsBuffer GetFrameVertexBuffer(int frameIndex)
    {
        if (_vertexBuffers.TryGetValue(frameIndex, out IGraphicsBuffer? buffer))
        {
            return buffer;
        }

        buffer = _graphics.CreateBuffer(
            new GraphicsBufferDescription(
                _screenVertices is null
                    ? checked((ulong)_vertices.Length * VertexStride)
                    : checked((ulong)_screenVertices.Length * 40),
                GraphicsBufferMemory.Upload));
        _vertexBuffers.Add(frameIndex, buffer);
        return buffer;
    }

    private void RenderScreenLines(
        IGraphicsCommandContext context, RtsCamera camera, ReadOnlySpan<DebugLine> lines, int count, float uiScale)
    {
        if (context.Width <= 0 || context.Height <= 0)
        {
            LastDiagnostics = default;
            return;
        }
        Matrix4x4 viewProjection = camera.GetMatrices(context.Width, context.Height).ViewProjection;
        float pixels = float.IsFinite(uiScale) ? Math.Clamp(uiScale, 0.5f, 4.0f) : 1.0f;
        float halfWidth = _lineWidthPixels * pixels * 0.5f, edgeWidth = halfWidth + _edgePixels * pixels;
        // The dark edges of all lines come first, so that no edge covers a line.
        int lineStart = _edgePixels > 0.0f ? count * 6 : 0, drawn = 0;
        for (int index = 0; index < count; index++)
        {
            DebugLine line = lines[index];
            Vector4 first = Vector4.Transform(new Vector4(line.Start, 1.0f), viewProjection);
            Vector4 second = Vector4.Transform(new Vector4(line.End, 1.0f), viewProjection);
            if (first.W <= 1e-5f || second.W <= 1e-5f || first.Z < 0.0f || second.Z < 0.0f)
            {
                continue;
            }
            Vector2 delta = new((second.X / second.W - first.X / first.W) * context.Width,
                (second.Y / second.W - first.Y / first.W) * context.Height);
            if (!float.IsFinite(delta.LengthSquared()) || delta.LengthSquared() <= 1e-8f)
            {
                continue;
            }
            Vector2 perpendicular = Vector2.Normalize(new Vector2(-delta.Y, delta.X));
            Vector4 offset = new(perpendicular.X * 2.0f / context.Width, perpendicular.Y * 2.0f / context.Height, 0.0f, 0.0f);
            if (_edgePixels > 0.0f)
                AddQuad(drawn * 6, first, second, offset * edgeWidth, RtsSelectionVisualStyle.Edge with { W = RtsSelectionVisualStyle.Edge.W * line.Color.W });
            AddQuad(lineStart + drawn++ * 6, first, second, offset * halfWidth, line.Color);
        }
        int vertexCount = drawn * 6;
        if (lineStart > 0)
        {
            _screenVertices.AsSpan(lineStart, vertexCount).CopyTo(_screenVertices.AsSpan(vertexCount));
            vertexCount *= 2;
        }
        if (vertexCount > 0)
        {
            IGraphicsBuffer buffer = GetFrameVertexBuffer(context.FrameIndex);
            buffer.SetData<ScreenLineVertex>(_screenVertices.AsSpan(0, vertexCount));
            context.SetPipeline(_pipeline);
            context.SetVertexBuffer(buffer, 40);
            context.Draw(vertexCount);
        }
        LastDiagnostics = new(lines.Length, drawn, lines.Length - drawn, vertexCount > 0 ? 1 : 0);
    }

    private void AddQuad(int start, Vector4 first, Vector4 second, Vector4 offset, Vector4 color)
    {
        Vector4 firstOffset = offset * first.W, secondOffset = offset * second.W;
        Span<ScreenLineVertex> quad = _screenVertices.AsSpan(start, 6);
        quad[0] = new(first - firstOffset, color, new Vector2(-1.0f, 0.0f));
        quad[1] = new(first + firstOffset, color, new Vector2(1.0f, 0.0f));
        quad[2] = new(second + secondOffset, color, new Vector2(1.0f, 0.0f));
        quad[3] = quad[0];
        quad[4] = quad[2];
        quad[5] = new(second - secondOffset, color, new Vector2(-1.0f, 0.0f));
    }

    internal static IGraphicsPipeline CreateScreenLinePipeline(IGraphicsPipelineFactory graphics, bool depthEnabled)
    {
        return graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            PresentationShaders.Vertex("WorldLine.hlsl", "PlayerWorldLineVertex.hlsl"),
            PresentationShaders.Pixel("WorldLine.hlsl", "PlayerWorldLinePixel.hlsl"))
        {
            VertexElements =
            [
                new("POSITION", 0, GraphicsVertexElementFormat.Float4, 0),
                new("COLOR", 0, GraphicsVertexElementFormat.Float4, 16),
                new("TEXCOORD", 0, GraphicsVertexElementFormat.Float2, 32)
            ],
            CullMode = GraphicsCullMode.None,
            AlphaBlendEnabled = true,
            DepthEnabled = depthEnabled
        });
    }

    internal static IGraphicsPipeline CreatePipeline(
        IGraphicsPipelineFactory graphics,
        bool depthEnabled)
    {
        return graphics.CreateGraphicsPipeline(
            new GraphicsPipelineDescription(
                PresentationShaders.Vertex("DebugLine.vs.hlsl", "DebugLineVertex.hlsl"),
                PresentationShaders.Pixel("FlatColor.ps.hlsl", "DebugLinePixel.hlsl"))
            {
                VertexElements =
                [
                    new GraphicsVertexElement(
                        "POSITION",
                        0,
                        GraphicsVertexElementFormat.Float3,
                        0),
                    new GraphicsVertexElement(
                        "COLOR",
                        0,
                        GraphicsVertexElementFormat.Float4,
                        12)
                ],
                VertexRootConstantCount = RootConstantCount,
                PrimitiveTopology = GraphicsPrimitiveTopology.LineList,
                DepthEnabled = depthEnabled
            });
    }

    private static void WriteMatrix(
        Matrix4x4 matrix,
        Span<float> destination)
    {
        destination[0] = matrix.M11;
        destination[1] = matrix.M12;
        destination[2] = matrix.M13;
        destination[3] = matrix.M14;
        destination[4] = matrix.M21;
        destination[5] = matrix.M22;
        destination[6] = matrix.M23;
        destination[7] = matrix.M24;
        destination[8] = matrix.M31;
        destination[9] = matrix.M32;
        destination[10] = matrix.M33;
        destination[11] = matrix.M34;
        destination[12] = matrix.M41;
        destination[13] = matrix.M42;
        destination[14] = matrix.M43;
        destination[15] = matrix.M44;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DebugVertex(
        Vector3 Position,
        Vector4 Color);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ScreenLineVertex(Vector4 Position, Vector4 Color, Vector2 Edge);
}
