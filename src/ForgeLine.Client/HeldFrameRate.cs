using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

/// <summary>Gives the measured graphics time of finished frames to the controller, together with the size they were drawn with.</summary>
internal sealed class HeldFrameRate
{
    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsFrameObservation _frames;
    private readonly ResolutionController _controller;
    // Frames that the graphics card has not finished yet. Those without a measurement are dropped after a while.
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
        while (_count > 0 && _frames.TryGetPassTimings(_running[_first].Fence, out GraphicsPassTimings timings))
        {
            _controller.Observe(timings.TotalMilliseconds, _running[_first].Scale);
            Forget();
        }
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
