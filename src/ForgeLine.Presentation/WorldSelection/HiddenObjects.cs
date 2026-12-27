using ForgeLine.Graphics;

namespace ForgeLine.Presentation.WorldSelection;

/// <summary>Keeps the depth of what has been drawn so far, small enough to ask it about whole objects.</summary>
internal sealed class HiddenObjects(IGraphicsDevice graphics) : IDisposable
{
    private readonly DepthPyramid _pyramid = new(graphics);
    private IGraphicsWritableTexture? _depth;

    internal IGraphicsWritableTexture Depth => _depth!;
    internal long GraphicsBytes
    {
        get
        {
            long bytes = 0;
            for (int mip = 0; _depth is not null && mip < _depth.Description.MipCount; mip++)
                bytes += (long)_depth.Description.MipWidth(mip) * _depth.Description.MipHeight(mip) * _depth.Description.BytesPerPixel;
            return bytes;
        }
    }

    /// <summary>Reads what the world has drawn. Another graphics pipeline has to be set before the next draw.</summary>
    internal void Read(IGraphicsCommandContext context)
    {
        (int width, int height) = context.SceneDepthSize;
        (width, height) = (Math.Max(1, width / 2), Math.Max(1, height / 2));
        if (_depth is null || _depth.Description.Width != width || _depth.Description.Height != height)
        {
            _depth?.Dispose();
            _depth = graphics.CreateWritableTexture(new(width, height, GraphicsWritableTextureFormat.R32Float, GraphicsWritableTextureDescription.FullMipCount(width, height)));
        }
        _pyramid.BuildFromScene(context, _depth);
    }

    internal void Reset() { _depth?.Dispose(); _depth = null; }
    public void Dispose() { Reset(); _pyramid.Dispose(); }
}
