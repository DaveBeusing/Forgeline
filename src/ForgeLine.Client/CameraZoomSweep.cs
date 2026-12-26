using ForgeLine.Presentation;

namespace ForgeLine.Client;

/// <summary>Turns the mouse wheel evenly from the closest view to the complete map and back, without a player.</summary>
internal sealed class CameraZoomSweep
{
    /// <summary>A brisk hand: the whole range of about 40 steps takes about five seconds.</summary>
    internal const float StepsPerSecond = 8;

    private float _pending;
    private int _direction = 1;

    internal float Next(float seconds, RtsCamera camera)
    {
        if (camera.Distance >= camera.Settings.MaximumDistance * .999f) _direction = -1;
        else if (camera.Distance <= camera.Settings.MinimumDistance * 1.001f) _direction = 1;
        _pending += seconds * StepsPerSecond;
        float steps = MathF.Floor(_pending);
        _pending -= steps;
        // A positive wheel step zooms in.
        return -_direction * steps;
    }
}
