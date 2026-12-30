namespace ForgeLine.Graphics;

/// <summary>
/// Chooses the size of the world so that the graphics card finishes a picture in time. It gives up size at once and gets
/// it back in small steps, so that a battle neither stutters nor visibly pumps.
/// </summary>
public sealed class ResolutionController
{
    /// <summary>Sizes are multiples of this, which keeps them from changing all the time.</summary>
    public const float Step = .02f;
    // Part of the time that may be used, and part that has to stay free before the size grows.
    private const double Budget = .92, Relaxed = .82;
    private const double PatienceSeconds = .5, LongestPatienceSeconds = 8, RegretSeconds = 3;
    private readonly double[] _latest = new double[3];
    private readonly double _frameMilliseconds;
    private readonly int _smallest, _largest;
    private int _steps, _measured;
    private double _worst, _calmSeconds, _sinceRaise = double.PositiveInfinity, _patience = PatienceSeconds;

    /// <param name="smallest">Smallest size of the world relative to the window.</param>
    /// <param name="frameMilliseconds">Time for one picture.</param>
    public ResolutionController(float smallest, float largest, double frameMilliseconds)
    {
        if (!float.IsFinite(smallest) || !float.IsFinite(largest) || smallest <= 0 || largest < smallest) throw new ArgumentOutOfRangeException(nameof(smallest));
        if (!double.IsFinite(frameMilliseconds) || frameMilliseconds <= 0) throw new ArgumentOutOfRangeException(nameof(frameMilliseconds));
        Smallest = smallest; Largest = largest;
        _frameMilliseconds = frameMilliseconds;
        _smallest = (int)MathF.Ceiling(smallest / Step - .001f);
        _largest = Math.Max(_smallest, (int)MathF.Ceiling(largest / Step - .001f));
        _steps = _largest;
    }

    public float Smallest { get; }
    public float Largest { get; }
    /// <summary>Size for the next picture.</summary>
    public float Scale => Math.Clamp(_steps * Step, Smallest, Largest);

    /// <summary>Takes the graphics time of a finished picture and the size it was drawn with.</summary>
    public void Observe(double milliseconds, float scale)
    {
        if (!double.IsFinite(milliseconds) || milliseconds <= 0) return;
        double seconds = Math.Max(milliseconds, _frameMilliseconds) / 1000;
        _sinceRaise += seconds;
        // Pictures drawn before the last change say nothing about the size chosen since.
        if (scale != Scale) return;
        _latest[_measured++ % _latest.Length] = milliseconds;
        _worst = Math.Max(_worst, milliseconds);
        if (_measured < _latest.Length) return;

        // The middle of three, so that a single slow picture changes nothing.
        double usual = Math.Max(Math.Min(_latest[0], _latest[1]), Math.Min(Math.Max(_latest[0], _latest[1]), _latest[2]));
        if (usual > _frameMilliseconds * Budget)
        {
            if (_steps == _smallest) { Restart(); return; }
            // The number of pixels decides about most of the time.
            int fitting = (int)(_steps * Math.Sqrt(_frameMilliseconds * Budget / usual));
            // A larger size that was too much has to wait longer the next time.
            _patience = _sinceRaise < RegretSeconds ? Math.Min(LongestPatienceSeconds, _patience * 2) : PatienceSeconds;
            _steps = Math.Clamp(Math.Min(fitting, _steps - 1), _smallest, _largest);
            Restart();
            return;
        }
        _calmSeconds += seconds;
        if (_calmSeconds < _patience) return;
        double growth = (_steps + 1.0) / _steps;
        if (_steps < _largest && _worst * growth * growth <= _frameMilliseconds * Relaxed)
        {
            _steps++;
            _sinceRaise = 0;
        }
        Restart();
    }

    private void Restart()
    {
        _measured = 0;
        _worst = _calmSeconds = 0;
    }
}
