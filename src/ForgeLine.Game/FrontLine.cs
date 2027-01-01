using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>How a match is won. A destroyed Command Core ends every match.</summary>
public enum SkirmishMatchType : byte
{
    /// <summary>Only a destroyed Command Core or a surrender decides.</summary>
    Annihilation = 0,
    /// <summary>Held sectors add points as well.</summary>
    FrontLine = 1,
    /// <summary>One side holds a town against ten attacks. See <see cref="HoldTheLineSystem"/>.</summary>
    HoldTheLine = 2
}

/// <summary>The rules for ownership and points. Everything is counted in whole evaluations, so it never drifts.</summary>
public static class FrontLineRules
{
    public const int EvaluationTicks = FixedTickClock.DefaultTicksPerSecond;
    /// <summary>How long a side must be alone in a sector that it supplies.</summary>
    public const int ClaimSeconds = 45;
    /// <summary>How long a sector stays with its owner after its supply was cut.</summary>
    public const int CutOffSeconds = 45;
    public const int PointsEverySeconds = 10;
    public const int SectorPoints = 1, SitePoints = 2;
    public const int MinimumPointGoal = 100, MaximumPointGoal = 20_000, DefaultPointGoal = 1_500;
    /// <summary>The choices in New Game.</summary>
    public static IReadOnlyList<int> PointGoals { get; } = [750, DefaultPointGoal, 3_000];
}

/// <summary>One sector. <paramref name="Claimed"/> and <paramref name="CutOff"/> count seconds.</summary>
public readonly record struct FrontLineSector(PlayerId Owner, PlayerId Claimant, int Claimed, int CutOff);

/// <summary>What both sides may know: who owns which sector, and the points. Claims and presence stay secret.</summary>
public readonly record struct FrontLineSample(SimulationTick Tick, IReadOnlyList<PlayerId> Owners, IReadOnlyList<int> Points);

/// <summary>The public state of a Front Line match.</summary>
public sealed record FrontLineReadModel(int PointGoal, IReadOnlyList<PlayerId> Players, IReadOnlyList<int> Points,
    IReadOnlyList<PlayerId> Owners, IReadOnlyList<int> SectorPoints);

/// <summary>Decides who owns the sectors of a map and adds the points. It only runs in Front Line matches.</summary>
public sealed class FrontLineSystem : ISimulationSystem
{
    /// <summary>One sample per minute is enough for the report. Long matches keep every second one.</summary>
    private const int SampleSeconds = 60, MaximumSamples = 240;

    private readonly EntityId _match;
    private readonly BattlefieldSectors _map;
    private readonly InventoryStore _inventories;
    private readonly PlayerId[] _players;
    private readonly bool[,] _neighbours;
    private readonly int[] _value;
    private readonly FrontLineSector[] _sectors;
    private readonly int[] _points;
    private readonly bool[,] _present, _supplied;
    private readonly int[] _home;
    private readonly Queue<int> _open = new();
    private readonly List<FrontLineSample> _history = [];
    private int _seconds, _sampleSeconds = SampleSeconds;

    public FrontLineSystem(EntityId match, BattlefieldSectors map, BattlefieldDefinition battlefield, InventoryStore inventories, int pointGoal, bool rareFields = false)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(battlefield);
        ArgumentNullException.ThrowIfNull(inventories);
        ArgumentOutOfRangeException.ThrowIfLessThan(pointGoal, FrontLineRules.MinimumPointGoal);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pointGoal, FrontLineRules.MaximumPointGoal);
        _match = match;
        _map = map;
        _inventories = inventories;
        PointGoal = pointGoal;
        _players = [.. battlefield.Starts.Select(s => s.Player).OrderBy(p => p.Value)];
        int count = map.Sectors.Length;
        _sectors = new FrontLineSector[count];
        _points = new int[_players.Length];
        _present = new bool[_players.Length, count];
        _supplied = new bool[_players.Length, count];
        _home = new int[_players.Length];
        _neighbours = new bool[count, count];
        foreach (BattlefieldSectorBorder border in map.Borders)
            _neighbours[border.First, border.Second] = _neighbours[border.Second, border.First] = true;
        _value = new int[count];
        Array.Fill(_value, FrontLineRules.SectorPoints);
        // The yard of a field is a site too. Without this check every field would count double.
        foreach (BattlefieldSiteDefinition site in battlefield.Sites)
            if (!rareFields || !ProceduralStrategicLayoutGenerator.IsField(site))
                _value[map.Find(site.Position.X, site.Position.Z)] = FrontLineRules.SitePoints;
        if (!rareFields) return;
        foreach (BattlefieldResourceDepositDefinition deposit in battlefield.Resources)
            if (deposit.ResourceId == ResourceIds.RareElements)
                _value[map.Find(deposit.Center.X, deposit.Center.Z)] = FrontLineRules.SitePoints;
    }

    public SimulationPhase Phase => SimulationPhase.SnapshotEvents;

    public int PointGoal { get; }

    public BattlefieldSectors Map => _map;

    /// <summary>Owners and points over time, oldest first.</summary>
    public IReadOnlyList<FrontLineSample> History => _history;

    public FrontLineReadModel Capture() =>
        new(PointGoal, [.. _players], [.. _points], [.. _sectors.Select(s => s.Owner)], [.. _value]);

    /// <summary>True when the player can supply troops in the sector. For the own side only.</summary>
    public bool Supplies(PlayerId player, int sector) => Array.IndexOf(_players, player) is >= 0 and var index && _supplied[index, sector];

    public PlayerId OwnerOf(int sector) => _sectors[sector].Owner;

    public int ValueOf(int sector) => _value[sector];

    internal object CaptureAuthoritative() => new { PointGoal, Seconds = _seconds, Sectors = _sectors, Points = _points };

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Tick.Value % FrontLineRules.EvaluationTicks != 0 ||
            !context.Entities.TryGetComponent(_match, out MatchState state) || state.Lifecycle != MatchLifecyclePhase.Running) return;
        _seconds++;
        FindPresence(context.Entities);
        for (int player = 0; player < _players.Length; player++) FindSupply(context.Entities, player);
        for (int sector = 0; sector < _sectors.Length; sector++) _sectors[sector] = Advance(sector);
        if (_seconds % FrontLineRules.PointsEverySeconds == 0) AddPoints();
        if (_seconds % _sampleSeconds == 0) Sample(context.Tick);
        Decide(context);
    }

    private void FindPresence(EntityRegistry entities)
    {
        Array.Clear(_present);
        foreach (EntityId entity in entities.Query<ControllableEntity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            int player = Array.IndexOf(_players, entities.GetComponent<ControllableEntity>(entity).Owner);
            // An empty trench holds no ground.
            if (player < 0 || entities.TryGetComponent(entity, out HealthState health) && health.IsDepleted ||
                entities.TryGetComponent(entity, out Fortification fortification) && fortification.Kind != FortificationKind.WeaponPosition) continue;
            var position = entities.GetComponent<WorldTransform>(entity).Position;
            int sector = _map.Find(position.X, position.Z);
            _present[player, sector] = true;
            if (entities.HasComponent<CommandFacility>(entity)) _home[player] = sector;
        }
    }

    // Supply comes from a stocked provider in the sector or in the next one. The provider itself needs a way back to
    // the Command Core that does not lead through enemy sectors.
    private void FindSupply(EntityRegistry entities, int player)
    {
        int count = _sectors.Length;
        Span<bool> reached = stackalloc bool[count];
        reached.Clear();
        PlayerId side = _players[player];
        reached[_home[player]] = true;
        _open.Enqueue(_home[player]);
        while (_open.TryDequeue(out int from))
            for (int to = 0; to < count; to++)
                if (!reached[to] && _neighbours[from, to] && (!_sectors[to].Owner.IsSpecified || _sectors[to].Owner == side))
                {
                    reached[to] = true;
                    _open.Enqueue(to);
                }

        for (int sector = 0; sector < count; sector++) _supplied[player, sector] = false;
        foreach (EntityId entity in entities.Query<SupplyProvider, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            SupplyProvider provider = entities.GetComponent<SupplyProvider>(entity);
            if (provider.Owner != side || !provider.Enabled || entities.TryGetComponent(entity, out HealthState health) && health.IsDepleted ||
                _inventories.GetQuantity(provider.InventoryId, ResourceIds.Fuel) <= 0 && _inventories.GetQuantity(provider.InventoryId, ResourceIds.Ammunition) <= 0) continue;
            var position = entities.GetComponent<WorldTransform>(entity).Position;
            int at = _map.Find(position.X, position.Z);
            // What comes through the air needs no way on the ground, but it only reaches the troops around it.
            if (entities.HasComponent<SupplyCrate>(entity)) { _supplied[player, at] = true; continue; }
            // A truck may already stand in the sector that its troops are about to take.
            bool connected = reached[at];
            for (int near = 0; near < count && !connected; near++) connected = _neighbours[at, near] && reached[near];
            if (!connected) continue;
            _supplied[player, at] = true;
            for (int near = 0; near < count; near++) _supplied[player, near] |= _neighbours[at, near];
        }
    }

    private FrontLineSector Advance(int index)
    {
        FrontLineSector sector = _sectors[index];
        int only = -1, sides = 0;
        for (int player = 0; player < _players.Length; player++)
            if (_present[player, index]) { only = player; sides++; }

        if (sector.Owner.IsSpecified)
        {
            bool supplied = _supplied[Array.IndexOf(_players, sector.Owner), index];
            int cutOff = supplied ? 0 : sector.CutOff + 1;
            sector = sector with { CutOff = cutOff };
            if (cutOff >= FrontLineRules.CutOffSeconds) sector = default;
        }

        if (sides != 1 || !_supplied[only, index] || _players[only] == sector.Owner) return sector with { Claimant = PlayerId.None, Claimed = 0 };
        PlayerId claimant = _players[only];
        int claimed = sector.Claimant == claimant ? sector.Claimed + 1 : 1;
        return claimed >= FrontLineRules.ClaimSeconds ? new(claimant, PlayerId.None, 0, 0) : sector with { Claimant = claimant, Claimed = claimed };
    }

    private void AddPoints()
    {
        for (int sector = 0; sector < _sectors.Length; sector++)
            if (Array.IndexOf(_players, _sectors[sector].Owner) is >= 0 and var owner) _points[owner] += _value[sector];
    }

    private void Sample(SimulationTick tick)
    {
        _history.Add(new(tick, [.. _sectors.Select(s => s.Owner)], [.. _points]));
        if (_history.Count < MaximumSamples) return;
        for (int i = _history.Count - 2; i >= 0; i -= 2) _history.RemoveAt(i);
        _sampleSeconds *= 2;
    }

    private void Decide(SimulationContext context)
    {
        int best = 0, second = -1;
        for (int player = 1; player < _points.Length; player++)
            if (_points[player] > _points[best]) { second = best; best = player; }
            else if (second < 0 || _points[player] > _points[second]) second = player;
        // With equal points the match goes on until one side is ahead.
        if (second < 0 || _points[best] < PointGoal || _points[best] == _points[second]) return;
        MatchLifecycle.ResolveVictory(context.Entities, _match, _players[best], _players[second], MatchTerminationReason.PointGoalReached, context.Tick);
        Sample(context.Tick);
    }
}
