using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

/// <summary>
/// Gives the measured graphics time of finished frames to the two controllers: one for the size of the world, if a frame
/// rate is held, and one that takes parts out of the picture in a long overload.
/// </summary>
internal sealed class HeldFrameRate
{
    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsFrameObservation _frames;
    private readonly ResolutionController? _controller;
    private readonly OverloadRelief? _relief;
    private readonly float _scale;
    // Frames that the graphics card has not finished yet.
    private readonly (ulong Fence, float Scale)[] _running = new (ulong, float)[8];
    private int _first, _count;

    internal HeldFrameRate(IGraphicsDevice graphics, in RenderQualityProfile profile)
    {
        _graphics = graphics;
        _frames = (IGraphicsFrameObservation)graphics;
        _scale = profile.ResolutionScale;
        if (profile.VariableScale) _controller = new(profile.SmallestResolutionScale, profile.ResolutionScale, 1000.0 / profile.HeldFrameRate);
        if (profile.RelievesOverload) _relief = new(1000.0 / (profile.HeldFrameRate > 0 ? profile.HeldFrameRate : OverloadRelief.SlowestFrameRate));
    }

    /// <summary>Whether these settings need the graphics time at all.</summary>
    internal static bool Needs(in RenderQualityProfile profile) => profile.VariableScale || profile.RelievesOverload;

    internal float Scale => _controller?.Scale ?? _scale;
    internal ReliefStep Relief => _relief?.Step ?? ReliefStep.None;

    /// <summary>Decides on the next frame.</summary>
    internal void Choose()
    {
        // The device only keeps the last few times, so a frame that was missed must not hold up the ones after it.
        int finished = 0;
        for (int i = 0; i < _count; i++)
        {
            (ulong fence, float scale) = _running[(_first + i) % _running.Length];
            if (!_frames.TryGetPassTimings(fence, out GraphicsPassTimings timings)) continue;
            _controller?.Observe(timings.TotalMilliseconds, scale);
            _relief?.Observe(timings.TotalMilliseconds, canShrink: _controller is { } size && size.Scale > size.Smallest);
            finished = i + 1;
        }
        while (finished-- > 0) Forget();
        if (_controller is not null) _graphics.SetWorldScale(_controller.Scale);
    }

    internal void Submitted()
    {
        if (_count == _running.Length) Forget();
        _running[(_first + _count++) % _running.Length] = (_frames.LastSubmittedFence, Scale);
    }

    private void Forget()
    {
        _first = (_first + 1) % _running.Length;
        _count--;
    }
}
