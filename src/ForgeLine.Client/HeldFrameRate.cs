using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

/// <summary>Gives the measured graphics time of finished frames to the controller, together with the size they were drawn with.</summary>
internal sealed class HeldFrameRate
{
    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsFrameObservation _frames;
    private readonly ResolutionController _controller;
    // Frames that the graphics card has not finished yet.
    private readonly (ulong Fence, float Scale)[] _running = new (ulong, float)[8];
    private int _first, _count;

    internal HeldFrameRate(IGraphicsDevice graphics, in RenderQualityProfile profile)
    {
        _graphics = graphics;
        _frames = (IGraphicsFrameObservation)graphics;
        _controller = new(profile.SmallestResolutionScale, profile.ResolutionScale, 1000.0 / profile.HeldFrameRate);
    }

    internal float Scale => _controller.Scale;

    /// <summary>Sets the size for the next frame.</summary>
    internal void Choose()
    {
        // The device only keeps the last few times, so a frame that was missed must not hold up the ones after it.
        int finished = 0;
        for (int i = 0; i < _count; i++)
        {
            (ulong fence, float scale) = _running[(_first + i) % _running.Length];
            if (!_frames.TryGetPassTimings(fence, out GraphicsPassTimings timings)) continue;
            _controller.Observe(timings.TotalMilliseconds, scale);
            finished = i + 1;
        }
        while (finished-- > 0) Forget();
        _graphics.SetWorldScale(_controller.Scale);
    }

    internal void Submitted()
    {
        if (_count == _running.Length) Forget();
        _running[(_first + _count++) % _running.Length] = (_frames.LastSubmittedFence, _controller.Scale);
    }

    private void Forget()
    {
        _first = (_first + 1) % _running.Length;
        _count--;
    }
}
