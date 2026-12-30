using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Draws the printed part of the map. The sheets go to the graphics card once, when the painting is finished.</summary>
internal sealed class MapChartLayer(IGraphicsDevice graphics) : IDisposable
{
    private const int Stride = 32;
    // Beyond this the small sheet would look blurred.
    private const float SmallLimit = MapChart.SmallPixels * 1.5f;
    private readonly IGraphicsPipeline _pipeline = UiSkinBatch.CreatePipeline(graphics);
    private readonly Dictionary<int, IGraphicsBuffer> _buffers = new(4);
    private readonly Corner[] _corners = new Corner[6];
    private IGraphicsTexture? _detail, _small;

    /// <summary>The painting, which may still be in progress.</summary>
    internal Task<MapChart>? Chart
    {
        get;
        set
        {
            if (field == value) return;
            // Another map needs other sheets.
            _detail?.Dispose();
            _small?.Dispose();
            _detail = _small = null;
            field = value;
        }
    }

    internal bool Ready => Chart is { IsCompletedSuccessfully: true };

    internal bool Draw(IGraphicsCommandContext context, in HudRect map)
    {
        if (!Ready || map.IsEmpty) return false;
        IGraphicsTexture sheet = MathF.Max(map.Width, map.Height) > SmallLimit ? _detail ??= Upload(Chart!.Result.Detail) : _small ??= Upload(Chart!.Result.Small);
        if (!_buffers.TryGetValue(context.FrameIndex, out IGraphicsBuffer? buffer))
            _buffers.Add(context.FrameIndex, buffer = graphics.CreateBuffer(new((ulong)(_corners.Length * Stride), GraphicsBufferMemory.Upload)));
        Vector2 a = new(map.X / context.Width * 2 - 1, 1 - map.Y / context.Height * 2), b = new(map.Right / context.Width * 2 - 1, 1 - map.Bottom / context.Height * 2);
        _corners[0] = _corners[3] = new(a, Vector4.One, Vector2.Zero);
        _corners[1] = new(new(b.X, a.Y), Vector4.One, Vector2.UnitX);
        _corners[2] = _corners[4] = new(b, Vector4.One, Vector2.One);
        _corners[5] = new(new(a.X, b.Y), Vector4.One, Vector2.UnitY);
        buffer.SetData<Corner>(_corners);
        context.SetPipeline(_pipeline);
        context.SetVertexBuffer(buffer, Stride);
        context.SetPixelTexture(0, sheet);
        context.Draw(_corners.Length);
        return true;
    }

    private IGraphicsTexture Upload(MapChartSheet sheet) => graphics.CreateTexture(new(
        new(sheet.Width, sheet.Height, GraphicsTextureFormat.Rgba8Unorm, GraphicsTextureColorSpace.Linear, 1) { DeferUploadWait = true },
        [new(sheet.Width, sheet.Height, sheet.Width * 4, sheet.Pixels)]));

    public void Dispose()
    {
        foreach (IGraphicsBuffer buffer in _buffers.Values) buffer.Dispose();
        _detail?.Dispose();
        _small?.Dispose();
        _pipeline.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Corner(Vector2 Position, Vector4 Color, Vector2 Uv);
}
