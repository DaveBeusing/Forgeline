using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>Whether the strip has a field for Rare Elements. It appears with the first unit in stock and then stays for the match.</summary>
internal sealed class RareElementsField
{
    private SimulationSessionId _session;
    private bool _shown;

    internal bool Update(SimulationSessionId session, double amount)
    {
        if (session != _session) _shown = false;
        _session = session;
        return _shown |= amount > 0;
    }
}

internal enum TrendDirection : sbyte { Falling = -1, Steady = 0, Rising = 1 }

/// <summary>
/// The change of every resource over the last seconds, read from the amounts the player sees anyway.
/// Changes below half a unit in ten seconds count as steady, so the arrows do not flicker.
/// </summary>
internal sealed class ResourceTrend
{
    internal const int Samples = 11;
    internal static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
    /// <summary>A resource is short if it is empty or will be within this time.</summary>
    internal static readonly TimeSpan ShortWithin = TimeSpan.FromSeconds(60);
    private readonly double[,] _amounts = new double[Samples, ResourceStripLayout.Resources];
    private readonly double[] _seconds = new double[Samples];
    private int _count, _next;
    private SimulationSessionId _session;
    private double _now;

    internal void Update(SimulationSessionId session, SimulationTick tick, TimeSpan tickDuration, in PlayerResourceSummary amounts)
    {
        double now = tick.Value * tickDuration.TotalSeconds;
        if (session != _session || now < _now) _count = _next = 0;
        _session = session; _now = now;
        if (_count > 0 && now - _seconds[(_next + Samples - 1) % Samples] < Step.TotalSeconds) return;
        for (int i = 0; i < ResourceStripLayout.Resources; i++) _amounts[_next, i] = ResourcePowerHudModel.GetResourceQuantity(amounts, i);
        _seconds[_next] = now;
        _next = (_next + 1) % Samples;
        _count = Math.Min(Samples, _count + 1);
    }

    /// <summary>Units per second, or 0 until two samples exist.</summary>
    internal double Rate(int resource)
    {
        if (_count < 2) return 0;
        int newest = (_next + Samples - 1) % Samples, oldest = (_next + Samples - _count) % Samples;
        double rate = (_amounts[newest, resource] - _amounts[oldest, resource]) / Math.Max(.001, _seconds[newest] - _seconds[oldest]);
        return double.IsFinite(rate) ? rate : 0;
    }

    internal TrendDirection Direction(int resource) => Rate(resource) switch
    { > .05 => TrendDirection.Rising, < -.05 => TrendDirection.Falling, _ => TrendDirection.Steady };

    internal bool IsShort(int resource, double amount)
    {
        double rate = Rate(resource);
        return amount <= 0 && rate <= 0 || rate < -.05 && amount / -rate < ShortWithin.TotalSeconds;
    }
}
