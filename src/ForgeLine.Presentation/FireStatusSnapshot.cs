using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>Why the selected own units do not fire, copied from one tick. Reasons that change quickly are left out.</summary>
public sealed class FireStatusSnapshot
{
    private readonly Dictionary<EntityId, FireObstacle> _units;

    internal FireStatusSnapshot(SimulationTick tick, int armed, Dictionary<EntityId, FireObstacle> units, string summary, EntityId hoverTarget, string hover, FireObstacle hoverObstacle = FireObstacle.None, bool hoverSettled = true)
    {
        Tick = tick;
        Armed = armed;
        _units = units;
        Summary = summary;
        HoverTarget = hoverTarget;
        Hover = hover;
        HoverObstacle = hoverObstacle;
        HoverSettled = hoverSettled;
    }

    public SimulationTick Tick { get; }
    /// <summary>Selected units that have a weapon.</summary>
    public int Armed { get; }
    /// <summary>Why a missile just missed, or else the most common reason for the current orders and targets, with what helps.</summary>
    public string Summary { get; }
    /// <summary>The identified enemy under the pointer.</summary>
    public EntityId HoverTarget { get; }
    /// <summary>What would keep the selection from firing at the enemy under the pointer.</summary>
    public string Hover { get; }
    /// <summary>The kind of that reason.</summary>
    public FireObstacle HoverObstacle { get; }
    /// <summary>False while a reason has not lasted long enough to be told.</summary>
    public bool HoverSettled { get; }

    /// <summary>The reason for one unit. Reloading is part of every fight and gets no mark.</summary>
    public FireObstacle Find(EntityId unit) => _units.GetValueOrDefault(unit);
}

/// <summary>Asks for the reasons and holds them back until they have lasted for half a second.</summary>
internal sealed class FireStatusCapture
{
    /// <summary>Larger selections are examined over several ticks.</summary>
    internal const int UnitsPerTick = 32;
    internal const double SettleSeconds = .5;
    /// <summary>So long the player reads why a missile missed.</summary>
    internal const double MissileLossSeconds = 5;
    private static readonly int Reasons = Enum.GetValues<FireObstacle>().Length;

    private struct Memory
    {
        public FireReport Report;
        public ulong Since;
        public ulong Seen;
        public bool Closing;

        // Since a reason of a new unit is new too, an empty memory needs no special case.
        public readonly Memory With(FireReport report, bool closing, ulong tick) => this with
        { Report = report, Closing = closing, Since = report.Obstacle == Report.Obstacle ? Since : tick };
    }

    private readonly Dictionary<EntityId, Memory> _orders = [];
    private readonly Dictionary<EntityId, Memory> _hovers = [];
    private readonly List<EntityId> _gone = [];
    private SimulationSessionId _session;
    private EntityId _hover;
    private ulong _tick;

    internal FireStatusSnapshot? Capture(SimulationContext context, PresentationExtractionContext extraction, IReadOnlyList<EntityId> selected, EntityId hover)
    {
        SimulationSessionId session = extraction.Scenario.Simulation.SessionId;
        ulong tick = context.Tick.Value;
        if (session != _session || tick < _tick) { _orders.Clear(); _hovers.Clear(); _session = session; }
        if (hover != _hover) { _hovers.Clear(); _hover = hover; }
        _tick = tick;
        if (selected.Count == 0) { _orders.Clear(); _hovers.Clear(); return null; }

        EntityRegistry entities = context.Entities;
        FireObstacleFinder finder = extraction.Scenario.Services.FireObstacles;
        ulong settle = (ulong)Math.Ceiling(SettleSeconds / context.TickDuration.TotalSeconds), stride = 1 + (ulong)(selected.Count / UnitsPerTick);
        var units = new Dictionary<EntityId, FireObstacle>();
        Span<int> orderCounts = stackalloc int[Reasons], hoverCounts = stackalloc int[Reasons];
        Span<float> orderMeters = stackalloc float[orderCounts.Length], hoverMeters = stackalloc float[orderCounts.Length];
        orderCounts.Clear(); hoverCounts.Clear(); orderMeters.Clear(); hoverMeters.Clear();
        int armed = 0, closing = 0;
        bool settled = true;
        MissileReport lost = default;
        ulong readable = (ulong)Math.Ceiling(MissileLossSeconds / context.TickDuration.TotalSeconds);
        for (int i = 0; i < selected.Count; i++)
        {
            EntityId unit = selected[i];
            if (!entities.IsAlive(unit) || !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != extraction.Player ||
                !entities.TryGetComponent(unit, out WeaponState weapon)) continue;
            armed++;
            if (entities.TryGetComponent(unit, out MissileReport missile) && missile.Loss != MissileLoss.None && tick - missile.EndedAt.Value < readable && missile.EndedAt >= lost.EndedAt) lost = missile;
            bool due = (tick + (ulong)i) % stride == 0;
            if (!_orders.TryGetValue(unit, out Memory order) || due)
            {
                EntityId target = entities.TryGetComponent(unit, out CombatOrderState command) && command.Kind == CombatOrderKind.Attack && command.ExplicitTarget.IsValid
                    ? command.ExplicitTarget : weapon.Target;
                bool moves = entities.TryGetComponent(unit, out TacticalCombatState state) && state.Status == CombatOrderStatus.Pursuing;
                order = order.With(target.IsValid ? finder.Find(entities, context.Tick, unit, target) : finder.FindWithoutTarget(entities, unit), moves, tick);
            }
            order.Seen = tick;
            _orders[unit] = order;
            if (order.Report.Obstacle != FireObstacle.None && tick - order.Since >= settle)
            {
                Count(order.Report, orderCounts, orderMeters);
                if (order.Closing) closing++;
                if (order.Report.Obstacle is not (FireObstacle.Reloading or FireObstacle.LockingOn)) units[unit] = order.Report.Obstacle;
            }
            if (!hover.IsValid) continue;
            if (!_hovers.TryGetValue(unit, out Memory before) || due)
                before = before.With(finder.Find(entities, context.Tick, unit, hover), false, tick);
            before.Seen = tick;
            _hovers[unit] = before;
            if (before.Report.Obstacle == FireObstacle.None) continue;
            if (tick - before.Since >= settle) Count(before.Report, hoverCounts, hoverMeters);
            else settled &= before.Report.Obstacle is FireObstacle.Reloading or FireObstacle.LockingOn;
        }
        Forget(_orders, tick);
        Forget(_hovers, tick);
        string summary = FireObstacleText.Of(lost.Loss);
        return new(context.Tick, armed, units, summary.Length > 0 ? summary : Sum(orderCounts, orderMeters, armed, closing), hover, Sum(hoverCounts, hoverMeters, armed, 0), Most(hoverCounts), settled);
    }

    private void Forget(Dictionary<EntityId, Memory> all, ulong tick)
    {
        _gone.Clear();
        foreach (var (unit, memory) in all) if (memory.Seen != tick) _gone.Add(unit);
        foreach (EntityId unit in _gone) all.Remove(unit);
    }

    private static void Count(FireReport report, Span<int> counts, Span<float> meters)
    {
        int index = (int)report.Obstacle;
        counts[index]++;
        meters[index] = MathF.Max(meters[index], report.Meters);
    }

    private static FireObstacle Most(ReadOnlySpan<int> counts)
    {
        int best = 0;
        for (int i = 1; i < counts.Length; i++)
            // A group is never told that some of it reload while something else is wrong.
            if (counts[i] > 0 && (best == 0 || counts[i] > counts[best] && i != (int)FireObstacle.Reloading)) best = i;
        return (FireObstacle)best;
    }

    /// <summary>The reason of most units. Among equals the one that comes first in <see cref="FireObstacle"/>.</summary>
    private static string Sum(ReadOnlySpan<int> counts, ReadOnlySpan<float> meters, int armed, int closing)
    {
        int best = (int)Most(counts);
        if (best == 0 || best == (int)FireObstacle.Reloading && armed > 1) return "";
        return FireObstacleText.Get(new((FireObstacle)best, meters[best]), counts[best], armed, closing >= counts[best]);
    }
}
