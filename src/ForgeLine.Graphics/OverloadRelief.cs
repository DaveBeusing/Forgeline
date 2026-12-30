namespace ForgeLine.Graphics;

/// <summary>What is left out of the picture, in this order, while the graphics card stays overloaded. Each step includes the ones before it.</summary>
public enum ReliefStep
{
    None,
    /// <summary>No light beams and no fog in valleys. The haze of the distance stays.</summary>
    AirLight,
    /// <summary>Puddles mirror only the sky.</summary>
    Reflections,
    /// <summary>No soft darkening in corners and no short shadows under objects.</summary>
    AmbientOcclusion,
    /// <summary>Grass and crops end at half the distance.</summary>
    GroundCover,
    /// <summary>Plants throw shadows only near the camera.</summary>
    PlantShadows
}

/// <summary>
/// Takes parts out of the picture one by one when the graphics card is too slow for seconds, and brings them back later.
/// Units, markers, smoke and warnings are never part of it.
/// </summary>
public sealed class OverloadRelief
{
    /// <summary>Pictures per second below which a match without a held frame rate counts as overloaded.</summary>
    public const int SlowestFrameRate = 30;
    private const double PatienceSeconds = 4, CalmSeconds = 20, LongestCalmSeconds = 160, RegretSeconds = 15;
    // Every step costs at most about a tenth of the time, so this leaves room to bring one back.
    private const double Relaxed = .75;
    private readonly double[] _latest = new double[3];
    private readonly double _frameMilliseconds;
    private int _measured;
    private double _slowSeconds, _calmSeconds, _calm = CalmSeconds, _sinceReturn = double.PositiveInfinity;

    /// <param name="frameMilliseconds">Time for one picture.</param>
    public OverloadRelief(double frameMilliseconds)
    {
        if (!double.IsFinite(frameMilliseconds) || frameMilliseconds <= 0) throw new ArgumentOutOfRangeException(nameof(frameMilliseconds));
        _frameMilliseconds = frameMilliseconds;
    }

    public static ReliefStep Last => ReliefStep.PlantShadows;
    public ReliefStep Step { get; private set; }

    /// <summary>Takes the graphics time of a finished picture.</summary>
    /// <param name="canShrink">The world can still get smaller. That comes first, so the picture counts as neither slow nor calm.</param>
    public void Observe(double milliseconds, bool canShrink = false)
    {
        if (!double.IsFinite(milliseconds) || milliseconds <= 0) return;
        // A single picture never counts for more than a quarter of a second, for example after a pause.
        double seconds = Math.Min(Math.Max(milliseconds, _frameMilliseconds) / 1000, .25);
        _sinceReturn += seconds;
        _latest[_measured++ % _latest.Length] = milliseconds;
        if (_measured < _latest.Length) return;
        double usual = Math.Max(Math.Min(_latest[0], _latest[1]), Math.Min(Math.Max(_latest[0], _latest[1]), _latest[2]));
        if (usual > _frameMilliseconds && !canShrink)
        {
            _calmSeconds = 0;
            _slowSeconds += seconds;
            if (_slowSeconds < PatienceSeconds || Step == Last) return;
            // What was too much right after it came back has to wait longer the next time.
            if (double.IsFinite(_sinceReturn)) _calm = _sinceReturn < RegretSeconds ? Math.Min(LongestCalmSeconds, _calm * 2) : CalmSeconds;
            _sinceReturn = double.PositiveInfinity;
            Move(Step + 1);
            return;
        }
        _slowSeconds = 0;
        if (Step == ReliefStep.None || canShrink || usual > _frameMilliseconds * Relaxed) { _calmSeconds = 0; return; }
        _calmSeconds += seconds;
        if (_calmSeconds < _calm) return;
        Move(Step - 1);
        _sinceReturn = 0;
    }

    private void Move(ReliefStep step)
    {
        Step = step;
        _measured = 0;
        _slowSeconds = _calmSeconds = 0;
    }
}
