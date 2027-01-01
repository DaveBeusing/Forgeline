using System.Numerics;
using System.Text.Json.Serialization;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>What the losses and the production of a match are counted by.</summary>
public enum MatchForceKind : byte { Infantry, Tanks, Vehicles, Artillery, Trucks, Buildings }

/// <summary>The strength of both sides at one time. It is the health of all units together, so a damaged unit counts less.</summary>
public sealed record MatchHistorySample(ulong Tick, double Own, double Enemy);

public sealed record MatchHistoryLosses(MatchForceKind Kind, int Own, int Enemy);

/// <summary>What one group of units lost and what damage it did to the other side. Without a group these are the buildings. Drones count here.</summary>
public sealed record MatchHistoryGroup(UnitGroup? Group, int OwnLosses, int EnemyLosses, double OwnDamage, double EnemyDamage);

/// <summary>Losses that belong together in place and time. The place is given in meters from the north-west corner of the map.</summary>
public sealed record MatchHistoryBattle(ulong FirstTick, ulong LastTick, float X, float Z, int OwnLosses, int EnemyLosses, double OwnStrength, double EnemyStrength);

/// <summary>What one side did besides fighting. Shares lie between 0 and 1.</summary>
/// <param name="UnitsBuilt">Units after the start, without drones.</param>
/// <param name="BuildingsBuilt">Buildings after the start.</param>
/// <param name="Extracted">Raw materials from the ground, all kinds together.</param>
/// <param name="ShortSupply">The share of units that lacked fuel or ammunition, on average.</param>
/// <param name="IdleFactories">The share of unit factories that did not work, on average.</param>
/// <param name="ShortPower">The share of the time with too little energy for a building.</param>
public sealed record MatchHistorySide(int UnitsBuilt, int BuildingsBuilt, double Extracted, double ShortSupply, double IdleFactories, double ShortPower);

/// <summary>The course of a finished match as one player may see it afterwards.</summary>
public sealed record MatchHistory(float WidthMeters, float DepthMeters, IReadOnlyList<MatchHistorySample> Samples, IReadOnlyList<MatchHistoryLosses> Losses,
    IReadOnlyList<MatchHistoryBattle> Battles, MatchHistorySide Own, MatchHistorySide Enemy)
{
    public const int MaximumSamples = 128, MaximumBattles = 6;

    /// <summary>Losses and damage by unit group, the buildings last. Older reports have none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<MatchHistoryGroup>? Groups { get; init; }

    internal bool IsValid(ulong first, ulong last)
    {
        if (!Amount(WidthMeters) || !Amount(DepthMeters) || WidthMeters <= 0 || DepthMeters <= 0 || Samples is null || Losses is null || Battles is null ||
            Samples.Count > MaximumSamples || Battles.Count > MaximumBattles || Losses.Count > Enum.GetValues<MatchForceKind>().Length || !Side(Own) || !Side(Enemy)) return false;
        ulong tick = first;
        foreach (MatchHistorySample sample in Samples)
        {
            if (sample is null || sample.Tick < tick || sample.Tick > last || !Amount(sample.Own) || !Amount(sample.Enemy)) return false;
            tick = sample.Tick;
        }
        if (Groups is { } groups && (groups.Count > UnitGroups.Count + 1 || groups.Any(static item => item is null || item.Group is { } group && !Enum.IsDefined(group) ||
            item.OwnLosses < 0 || item.EnemyLosses < 0 || !Amount(item.OwnDamage) || !Amount(item.EnemyDamage)) || groups.Select(static item => item.Group).Distinct().Count() != groups.Count)) return false;
        tick = first;
        foreach (MatchHistoryBattle battle in Battles)
        {
            if (battle is null || battle.FirstTick < tick || battle.LastTick < battle.FirstTick || battle.LastTick > last || battle.OwnLosses < 0 || battle.EnemyLosses < 0 ||
                !Amount(battle.OwnStrength) || !Amount(battle.EnemyStrength) || !Amount(battle.X) || !Amount(battle.Z) || battle.X > WidthMeters || battle.Z > DepthMeters) return false;
            tick = battle.FirstTick;
        }
        return Losses.All(static item => item is not null && Enum.IsDefined(item.Kind) && item.Own >= 0 && item.Enemy >= 0) && Losses.Select(static item => item.Kind).Distinct().Count() == Losses.Count;

        static bool Side(MatchHistorySide side) => side is not null && side.UnitsBuilt >= 0 && side.BuildingsBuilt >= 0 && Amount(side.Extracted) &&
            side.ShortSupply is >= 0 and <= 1 && side.IdleFactories is >= 0 and <= 1 && side.ShortPower is >= 0 and <= 1;
        static bool Amount(double value) => double.IsFinite(value) && value >= 0;
    }
}

/// <summary>
/// Watches a match for the report at its end and changes nothing in it. It is not saved: loading replays the match and with it this record.
/// </summary>
public sealed class MatchHistoryRecorder : ISimulationTickObserver
{
    private const int MaximumRawBattles = 48;
    /// <summary>Losses belong to one battle if they lie this close to it and follow each other this fast.</summary>
    private const float BattleMeters = 260;
    private const uint BattleTicks = 40 * FixedTickClock.DefaultTicksPerSecond;

    private readonly EntityRegistry _entities;
    private readonly PlayerId[] _players;
    private readonly Counters[] _sides;
    private readonly List<(ulong Tick, double[] Strength)> _samples = [];
    private readonly List<Battle> _battles = [];
    private readonly HashSet<PlayerId> _dark = [];
    // A shot can hit after the unit that fired it was lost.
    private readonly Dictionary<EntityId, (int Side, int Group)> _gone = [];
    private uint _interval = 5 * FixedTickClock.DefaultTicksPerSecond;
    private ulong _next;

    internal MatchHistoryRecorder(EntityRegistry entities, IEnumerable<PlayerId> players)
    {
        _entities = entities;
        _players = [.. players];
        _sides = [.. _players.Select(static _ => new Counters())];
    }

    public void OnTickCompleted(SimulationContext context)
    {
        if (context.Tick.Value < _next) return;
        _next = context.Tick.Value + _interval;
        Sample(context.Tick.Value);
        if (_samples.Count < MatchHistory.MaximumSamples) return;
        // A long match keeps every second value and takes half as many from now on.
        for (int i = _samples.Count - 1; i > 0; i--) if ((i & 1) == 1) _samples.RemoveAt(i);
        _interval *= 2;
        _next = context.Tick.Value + _interval;
    }

    internal static MatchForceKind KindOf(UnitRole roles) =>
        roles.Has(UnitRole.Infantry) ? MatchForceKind.Infantry : roles.Has(UnitRole.BattleTank) ? MatchForceKind.Tanks :
        roles.Has(UnitRole.Artillery) ? MatchForceKind.Artillery : roles.Has(UnitRole.Truck) ? MatchForceKind.Trucks : MatchForceKind.Vehicles;

    /// <summary>The side and the group of a unit. The buildings come after the last group.</summary>
    private bool TryGroup(EntityId entity, out (int Side, int Group) found)
    {
        found = (-1, UnitGroups.Count);
        if (_entities.TryGetComponent(entity, out UnitIdentity unit) && _entities.TryGetComponent(entity, out Combatant combatant))
            found = (SideOf(combatant.Faction), (int)UnitGroups.Of(_entities.TryGetComponent(entity, out Targetable target) ? target.Class : default, unit.Roles));
        else if (IsBuilding(entity, out CompletedBuilding building)) found = (Array.IndexOf(_players, building.Owner), UnitGroups.Count);
        return found.Side >= 0 || _gone.TryGetValue(entity, out found);
    }

    /// <summary>Counts for the group that fired. Hits on the own side do not count.</summary>
    internal void RecordDamage(EntityId source, EntityId target, double damage)
    {
        if (TryGroup(source, out var from) && TryGroup(target, out var to) && from.Side != to.Side) _sides[from.Side].Damage[from.Group] += damage;
    }

    /// <summary>Has to come before the entity is removed.</summary>
    internal void RecordLoss(SimulationTick tick, EntityId entity)
    {
        if (TryGroup(entity, out var lost))
        {
            _sides[lost.Side].GroupLosses[lost.Group]++;
            _gone[entity] = lost;
        }

        int side;
        MatchForceKind kind;
        if (_entities.TryGetComponent(entity, out UnitIdentity unit))
        {
            if (unit.Roles.Has(UnitRole.Drone) || !_entities.TryGetComponent(entity, out Combatant combatant)) return;
            side = SideOf(combatant.Faction);
            kind = KindOf(unit.Roles);
        }
        else if (IsBuilding(entity, out CompletedBuilding building))
        {
            side = Array.IndexOf(_players, building.Owner);
            kind = MatchForceKind.Buildings;
        }
        else return;
        if (side < 0) return;
        _sides[side].Lost[(int)kind]++;
        if (!_entities.TryGetComponent(entity, out WorldTransform transform)) return;
        double strength = _entities.TryGetComponent(entity, out HealthState health) ? health.Maximum : 0;
        var place = new Vector2(transform.Position.X, transform.Position.Z);
        Battle? battle = _battles.FindLast(item => tick.Value <= item.Last + BattleTicks && Vector2.Distance(item.Center, place) <= BattleMeters);
        if (battle is null)
        {
            // The smallest battle gives way. Six of them are shown in the end.
            if (_battles.Count == MaximumRawBattles) _battles.Remove(_battles.MinBy(static item => item.Strength.Sum())!);
            _battles.Add(battle = new(tick.Value, _sides.Length));
        }
        battle.Add(tick.Value, side, place, strength);
    }

    internal void RecordExtraction(EntityId extractor, double quantity)
    {
        if (_entities.TryGetComponent(extractor, out ControllableEntity owner) && Array.IndexOf(_players, owner.Owner) is >= 0 and var side) _sides[side].Extracted += quantity;
    }

    /// <summary>What a player has now, for the list of saves.</summary>
    public MatchSaveSummary? Summarize(PlayerId player)
    {
        int own = Array.IndexOf(_players, player);
        if (own < 0) return null;
        var alive = _sides.Select(static _ => new int[2]).ToArray();
        CountAlive(alive);
        return new(alive[own][0], alive[own][1], _sides[own].Lost.Sum());
    }

    /// <summary>Null as long as nothing was observed.</summary>
    internal MatchHistory? Capture(PlayerId player, float width, float depth, ulong end)
    {
        int own = Array.IndexOf(_players, player);
        if (own < 0 || _samples.Count == 0) return null;
        var samples = _samples.Where(item => item.Tick <= end).ToList();
        double[] now = Strength();
        if (samples.Count > 0 && samples[^1].Tick < end)
        {
            if (samples.Count == MatchHistory.MaximumSamples) samples.RemoveAt(samples.Count - 1);
            samples.Add((end, now));
        }
        var alive = _sides.Select(static _ => new int[2]).ToArray();
        CountAlive(alive);
        MatchHistoryBattle[] battles = [.. _battles.OrderByDescending(static item => item.Strength.Sum()).ThenBy(static item => item.First).Take(MatchHistory.MaximumBattles)
            .OrderBy(static item => item.First).Select(item => new MatchHistoryBattle(item.First, Math.Min(item.Last, end), Math.Clamp(item.Center.X, 0, width), Math.Clamp(item.Center.Y, 0, depth),
                item.Losses[own], item.Losses.Sum() - item.Losses[own], Round(item.Strength[own]), Round(item.Strength.Sum() - item.Strength[own])))];
        return new(width, depth, [.. samples.Select(item => new MatchHistorySample(item.Tick, Round(item.Strength[own]), Round(item.Strength.Sum() - item.Strength[own])))],
            [.. Enum.GetValues<MatchForceKind>().Select(kind => new MatchHistoryLosses(kind, _sides[own].Lost[(int)kind], _sides.Where((_, i) => i != own).Sum(side => side.Lost[(int)kind])))],
            battles, SideReport([own]), SideReport([.. Enumerable.Range(0, _sides.Length).Where(i => i != own)]))
        {
            Groups = [.. Enumerable.Range(0, UnitGroups.Count + 1).Select(group => new MatchHistoryGroup(group == UnitGroups.Count ? null : (UnitGroup)group,
                _sides[own].GroupLosses[group], _sides.Where((_, i) => i != own).Sum(side => side.GroupLosses[group]),
                Round(_sides[own].Damage[group]), Round(_sides.Where((_, i) => i != own).Sum(side => side.Damage[group]))))]
        };

        MatchHistorySide SideReport(int[] sides)
        {
            int units = 0, buildings = 0;
            foreach (int i in sides)
            {
                Counters side = _sides[i];
                int lostBuildings = side.Lost[(int)MatchForceKind.Buildings];
                units += Math.Max(0, alive[i][0] + side.Lost.Sum() - lostBuildings - side.StartUnits);
                buildings += Math.Max(0, alive[i][1] + lostBuildings - side.StartBuildings);
            }
            return new(units, buildings, Round(sides.Sum(i => _sides[i].Extracted)), Share(static side => (side.ShortSupply, side.Units)),
                Share(static side => (side.IdleFactories, side.Factories)), Share(static side => (side.Dark, side.Samples)));

            double Share(Func<Counters, (long Part, long Whole)> of)
            {
                var values = sides.Select(i => of(_sides[i])).ToArray();
                long whole = values.Sum(static value => value.Whole);
                return whole == 0 ? 0 : Math.Round(values.Sum(static value => value.Part) / (double)whole, 3);
            }
        }
    }

    private void Sample(ulong tick)
    {
        _dark.Clear();
        foreach (EntityId entity in _entities.Query<UnitSupplyState>())
            if (_entities.TryGetComponent(entity, out Combatant combatant) && SideOf(combatant.Faction) is >= 0 and var side && !IsDrone(entity))
            {
                _sides[side].Units++;
                if (_entities.GetComponent<UnitSupplyState>(entity).Status is BattlefieldSupplyStatus.Critical or BattlefieldSupplyStatus.Unsupplied) _sides[side].ShortSupply++;
            }
        foreach (EntityId entity in _entities.Query<UnitProductionFacility>())
            if (_entities.TryGetComponent(entity, out ControllableEntity owner) && Array.IndexOf(_players, owner.Owner) is >= 0 and var side)
            {
                _sides[side].Factories++;
                if (_entities.GetComponent<UnitProductionFacility>(entity).Status != UnitProductionStatus.Running) _sides[side].IdleFactories++;
            }
        foreach (EntityId entity in _entities.Query<PowerConsumer>())
            if (_entities.GetComponent<PowerConsumer>(entity) is { Enabled: true, State: not PowerOperationalState.Powered } && _entities.TryGetComponent(entity, out ControllableEntity owner)) _dark.Add(owner.Owner);
        for (int i = 0; i < _players.Length; i++)
        {
            _sides[i].Samples++;
            if (_dark.Contains(_players[i])) _sides[i].Dark++;
        }
        if (_samples.Count == 0)
        {
            var alive = _sides.Select(static _ => new int[2]).ToArray();
            CountAlive(alive);
            // Whatever fell before the first look belongs to the start as well.
            for (int i = 0; i < _sides.Length; i++)
                (_sides[i].StartUnits, _sides[i].StartBuildings) = (alive[i][0] + _sides[i].Lost.Sum() - _sides[i].Lost[(int)MatchForceKind.Buildings], alive[i][1] + _sides[i].Lost[(int)MatchForceKind.Buildings]);
        }
        _samples.Add((tick, Strength()));
    }

    private double[] Strength()
    {
        var strength = new double[_sides.Length];
        foreach (EntityId entity in _entities.Query<UnitIdentity>())
            if (_entities.TryGetComponent(entity, out Combatant combatant) && SideOf(combatant.Faction) is >= 0 and var side && !IsDrone(entity) &&
                _entities.TryGetComponent(entity, out HealthState health)) strength[side] += health.Current;
        return strength;
    }

    private void CountAlive(int[][] alive)
    {
        foreach (EntityId entity in _entities.Query<UnitIdentity>())
            if (_entities.TryGetComponent(entity, out Combatant combatant) && SideOf(combatant.Faction) is >= 0 and var side && !IsDrone(entity)) alive[side][0]++;
        foreach (EntityId entity in _entities.Query<CompletedBuilding>())
            if (IsBuilding(entity, out CompletedBuilding building) && Array.IndexOf(_players, building.Owner) is >= 0 and var side) alive[side][1]++;
    }

    private bool IsDrone(EntityId entity) => _entities.TryGetComponent(entity, out UnitIdentity unit) && unit.Roles.Has(UnitRole.Drone);

    private bool IsBuilding(EntityId entity, out CompletedBuilding building) =>
        _entities.TryGetComponent(entity, out building) && !_entities.HasComponent<ConveyorPiece>(entity) && !_entities.HasComponent<BridgeCombat>(entity);

    private int SideOf(FactionId faction)
    {
        for (int i = 0; i < _players.Length; i++) if (UnitFactory.ToFactionId(_players[i]) == faction) return i;
        return -1;
    }

    private static double Round(double value) => Math.Round(value, 1);

    private sealed class Counters
    {
        internal readonly int[] Lost = new int[Enum.GetValues<MatchForceKind>().Length];
        internal readonly int[] GroupLosses = new int[UnitGroups.Count + 1];
        internal readonly double[] Damage = new double[UnitGroups.Count + 1];
        internal int StartUnits, StartBuildings;
        internal double Extracted;
        internal long Units, ShortSupply, Factories, IdleFactories, Samples, Dark;
    }

    private sealed class Battle(ulong first, int sides)
    {
        private Vector2 _sum;
        internal ulong First { get; } = first;
        internal ulong Last { get; private set; } = first;
        internal int[] Losses { get; } = new int[sides];
        internal double[] Strength { get; } = new double[sides];
        internal Vector2 Center { get; private set; }

        internal void Add(ulong tick, int side, Vector2 place, double strength)
        {
            Last = tick;
            Losses[side]++;
            Strength[side] += strength;
            _sum += place;
            Center = _sum / Losses.Sum();
        }
    }
}
