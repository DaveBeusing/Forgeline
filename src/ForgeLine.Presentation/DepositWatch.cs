using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// What the player knows about one deposit. Its place and its first amount are part of the map. Everything else comes from
/// the own extractor or from sight, and stays as it was once nobody looks any more.
/// </summary>
/// <param name="Holder">Own, Enemy, or Unknown while nobody is known to extract here.</param>
/// <param name="Extractor">The own extractor. Foreign ones never appear here.</param>
/// <param name="Left">Time until the deposit is empty at the current rate. Only known while the amount is current and falls.</param>
/// <param name="Seen">The last tick with a current amount. Null if the player has never seen the deposit.</param>
public readonly record struct DepositView(EntityId Deposit, ResourceId Resource, string Name, Vector3 Position,
    double Remaining, double Total, MapSide Holder, EntityId Extractor, TimeSpan? Left, SimulationTick? Seen, bool IsCurrent)
{
    public double Fraction => Total > 0 ? Math.Clamp(Remaining / Total, 0, 1) : 0;
    public bool IsOwn => Extractor.IsValid;

    /// <summary>"620, 03:20", "1,240, stands still" or "empty", with "old" behind it when nobody looks any more.</summary>
    internal int Write(Span<char> target, bool still)
    {
        int length = Remaining <= 0 ? Copy(HudText.Get("Deposit.Empty"), target) : ReadoutFormat.Amount(target, Remaining, 0, HudText.Language);
        if (Remaining > 0 && Left is { } left)
        {
            length += Copy(", ", target[length..]);
            length += ReadoutFormat.ShortClock(target[length..], left);
        }
        else if (Remaining > 0 && still) { length += Copy(", ", target[length..]); length += Copy(HudText.Get("Deposit.Still"), target[length..]); }
        if (!IsCurrent) { length += Copy(", ", target[length..]); length += Copy(HudText.Get("Deposit.Old"), target[length..]); }
        return length;

        static int Copy(string words, Span<char> target) => words.TryCopyTo(target) ? words.Length : 0;
    }

    /// <summary>Own deposits, the one that is empty first at the top. Those that stand still come last.</summary>
    public static DepositView[] Own(IReadOnlyList<DepositView> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        return [.. all.Where(static item => item.IsOwn).OrderBy(static item => item.Remaining <= 0 ? TimeSpan.MinValue : item.Left ?? TimeSpan.MaxValue)
            .ThenBy(static item => item.Remaining).ThenBy(static item => item.Deposit)];
    }
}

/// <param name="Cause">The deposit, so that the next one counts as a new alert.</param>
/// <param name="Position">The nearest free deposit with the same resource, or else the one that runs out.</param>
public readonly record struct DepositWarning(ulong Cause, string Label, Vector3 Position);

/// <summary>Follows the deposits for one player and never reads more than this player may know.</summary>
public sealed class DepositWatch
{
    /// <summary>The rate is an average over this time, so that a wait for a truck does not stop the clock at once.</summary>
    public const int WindowSeconds = 60;
    public const int WarningSeconds = 180;
    private const int UpdatesPerSecond = 4, FirstSeconds = 5;

    private sealed class Memory
    {
        internal double Remaining;
        internal MapSide Holder = MapSide.Unknown;
        internal SimulationTick? Seen;
        internal readonly List<(ulong Tick, double Remaining)> Samples = new(WindowSeconds + 2);
    }

    private readonly Dictionary<EntityId, Memory> _known = [];
    private readonly Dictionary<EntityId, EntityId> _own = [];
    private readonly HashSet<EntityId> _enemy = [], _unclear = [];
    private SimulationSessionId _session;
    private PlayerId _player;
    private SimulationTick _tick;
    private EntityId _warned;

    public IReadOnlyList<DepositView> Current { get; private set; } = [];
    public DepositWarning? Warning { get; private set; }

    public void Update(EntityRegistry entities, SimulationTick tick, SimulationSessionId session, PlayerId player,
        FactionIntelligenceStore intelligence, ResourceCatalog resources, int ticksPerSecond)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(intelligence);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentOutOfRangeException.ThrowIfLessThan(ticksPerSecond, 1);
        if (session != _session || player != _player || tick < _tick)
        {
            _known.Clear(); _warned = default; Current = []; Warning = null;
        }
        else if (Current.Count > 0 && tick.Value - _tick.Value < (ulong)Math.Max(1, ticksPerSecond / UpdatesPerSecond)) return;
        (_session, _player, _tick) = (session, player, tick);

        var faction = new FactionId(checked((uint)player.Value));
        _own.Clear(); _enemy.Clear(); _unclear.Clear();
        foreach (EntityId entity in entities.Query<ResourceExtractor>(QueryIterationOrder.StableByEntityIndex))
        {
            ResourceExtractor extractor = entities.GetComponent<ResourceExtractor>(entity);
            if (extractor.Owner == faction) _own.TryAdd(extractor.Deposit, entity);
            else if (intelligence.IsEntityCurrentlyIdentified(faction, entity)) _enemy.Add(extractor.Deposit);
            else _unclear.Add(extractor.Deposit);
        }

        var views = new List<DepositView>(Current.Count);
        foreach (EntityId entity in entities.Query<ResourceDeposit, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            ResourceDeposit deposit = entities.GetComponent<ResourceDeposit>(entity);
            Vector3 position = entities.GetComponent<WorldTransform>(entity).Position;
            if (!_known.TryGetValue(entity, out Memory? memory)) _known.Add(entity, memory = new() { Remaining = deposit.TotalQuantity });
            _own.TryGetValue(entity, out EntityId extractor);
            bool visible = intelligence.GetTerrainState(faction, intelligence.WorldToCell(position)) == IntelligenceState.Visible;
            bool current = extractor.IsValid || visible;
            if (current)
            {
                memory.Remaining = deposit.RemainingQuantity;
                memory.Seen = tick;
                Sample(memory.Samples, tick.Value, deposit.RemainingQuantity, ticksPerSecond);
            }
            else memory.Samples.Clear();
            if (extractor.IsValid) memory.Holder = MapSide.Own;
            else if (_enemy.Contains(entity)) memory.Holder = MapSide.Enemy;
            // An extractor that is not identified yet stays unmentioned, and nothing changes out of sight.
            else if (memory.Holder == MapSide.Own || visible && !_unclear.Contains(entity)) memory.Holder = MapSide.Unknown;
            views.Add(new(entity, deposit.ResourceId, resources.TryGet(deposit.ResourceId, out var resource) ? resource.DisplayName : "", position,
                memory.Remaining, deposit.TotalQuantity, memory.Holder, extractor, current ? Left(memory.Samples, ticksPerSecond) : null, memory.Seen, current));
        }
        Current = views.ToArray();
        Warning = Warn();
    }

    private static void Sample(List<(ulong Tick, double Remaining)> samples, ulong tick, double remaining, int rate)
    {
        // The newest sample always is the current amount. The older ones are a second apart.
        if (samples.Count > 1 && samples[^1].Tick - samples[^2].Tick < (ulong)rate) samples.RemoveAt(samples.Count - 1);
        samples.Add((tick, remaining));
        int old = 0;
        while (samples.Count - old > 2 && tick - samples[old].Tick > (ulong)(WindowSeconds * rate)) old++;
        samples.RemoveRange(0, old);
    }

    private static TimeSpan? Left(List<(ulong Tick, double Remaining)> samples, int rate)
    {
        // Before the first load there was no rate, so this time does not count.
        int first = 0;
        while (first + 1 < samples.Count && samples[first + 1].Remaining >= samples[first].Remaining) first++;
        double used = samples[first].Remaining - samples[^1].Remaining;
        ulong ticks = samples[^1].Tick - samples[first].Tick;
        if (samples[^1].Remaining <= 0) return TimeSpan.Zero;
        return used <= 0 || ticks < (ulong)(FirstSeconds * rate) ? null : TimeSpan.FromSeconds(Math.Min(359_999, samples[^1].Remaining * ticks / (used * rate)));
    }

    private DepositWarning? Warn()
    {
        // Who was warned stays warned while the extractor waits for a truck, unless another deposit is more urgent.
        DepositView? warned = null, next = null;
        foreach (DepositView item in Current)
        {
            if (!item.IsOwn || item.Remaining <= 0) continue;
            if (item.Deposit == _warned) warned = item;
            else if (item.Left is { TotalSeconds: < WarningSeconds } left && (next is not { Left: { } other } || left < other)) next = item;
        }
        if (warned is not { Left.TotalSeconds: < 2 * WarningSeconds }) warned = next ?? warned;
        _warned = warned?.Deposit ?? default;
        if (warned is not { } empty) return null;

        DepositView? free = null;
        foreach (DepositView item in Current)
            if (item.Resource == empty.Resource && item.Seen.HasValue && item.Holder == MapSide.Unknown && item.Remaining > 0 &&
                (free is not { } best || Away(item) < Away(best))) free = item;
        string label = "DEPOSIT RUNS OUT / " + empty.Name;
        return new(IntelligenceContactKey.FromEntity(empty.Deposit).Value, free is null ? label : label + " / NEXT FREE ONE", (free ?? empty).Position);

        float Away(in DepositView item) => Vector2.DistanceSquared(new(item.Position.X, item.Position.Z), new(empty.Position.X, empty.Position.Z));
    }
}
