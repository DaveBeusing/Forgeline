using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>Lights the field of a number for a moment when it jumps, for example after a purchase. Slow income stays quiet.</summary>
internal sealed class ValueFlash(int fields)
{
    internal const double SmallestJump = 10, SmallestShare = .02;
    private readonly double[] _values = new double[fields];
    private readonly TimeSpan[] _started = new TimeSpan[fields];
    private readonly bool[] _lit = new bool[fields];
    private SimulationSessionId _session;
    private TimeSpan _now;
    private bool _known, _animate;

    /// <summary>Has to come before the values of a frame.</summary>
    internal void Begin(SimulationSessionId session, TimeSpan now, bool animate)
    {
        // After a pause of the picture the old values say nothing about the new ones.
        _known = session == _session && now >= _now && now - _now <= TimeSpan.FromMilliseconds(250);
        if (!_known || !animate) Array.Clear(_lit);
        _session = session; _now = now; _animate = animate;
    }

    /// <summary>Between 0 and 1.</summary>
    internal float Light(int field, double value)
    {
        double before = _values[field], change = Math.Abs(value - before);
        _values[field] = value;
        if (_known && _animate && change >= SmallestJump && change >= Math.Abs(before) * SmallestShare) { _started[field] = _now; _lit[field] = true; }
        if (!_lit[field]) return 0;
        float light = 1 - UiMotionTimeline.SmoothStep(_now - _started[field], UiMotionTimeline.Longest);
        if (light <= 0) _lit[field] = false;
        return light;
    }
}
