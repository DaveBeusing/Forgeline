using ForgeLine.Graphics;

namespace ForgeLine.Presentation.WorldSelection;

/// <summary>Finding covered objects costs time in every picture. This decides whether it is worth it at the moment.</summary>
internal sealed class HidingBenefit
{
    /// <summary>Fewer parts than these are drawn faster than they are compared.</summary>
    internal const int FewestParts = 1000;
    /// <summary>One part of so many has to be covered.</summary>
    internal const int Share = 10;
    /// <summary>Pictures until a poor result counts, and until the next attempt.</summary>
    internal const int Patience = 8, Pause = 120;
    private int _poor, _wait;

    internal bool Worthwhile { get; private set; }

    /// <summary>Takes the counts of the last finished picture. They are a few pictures old.</summary>
    internal bool Next(in CardCounts counts)
    {
        if (counts.Parts < FewestParts) { Worthwhile = false; _wait = 0; return false; }
        if (!Worthwhile)
        {
            if (--_wait > 0) return false;
            _poor = 0;
            return Worthwhile = true;
        }
        // Pictures from before the attempt say nothing.
        if (!counts.Compared) return true;
        _poor = (long)counts.CoveredParts * Share < counts.Parts ? _poor + 1 : 0;
        if (_poor < Patience) return true;
        _wait = Pause;
        return Worthwhile = false;
    }

    internal void Reset() { Worthwhile = false; _poor = _wait = 0; }
}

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
        // The scene may become smaller and larger again from frame to frame, which must not create anything.
        (int width, int height) = context.LargestSceneDepthSize;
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
