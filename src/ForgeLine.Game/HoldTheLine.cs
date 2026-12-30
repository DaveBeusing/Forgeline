using System.Collections.ObjectModel;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>The units of one attack on Standard.</summary>
public sealed record HoldTheLineWave(UnitRank Rank, IReadOnlyList<(UnitId Unit, int Count)> Units)
{
    public int Size => Units.Sum(entry => entry.Count);

    /// <summary>The same mix for another difficulty. Every kind of unit keeps at least one.</summary>
    public HoldTheLineWave Scale(double share) =>
        this with { Units = [.. Units.Select(entry => (entry.Unit, Math.Max(1, (int)Math.Round(entry.Count * share, MidpointRounding.AwayFromZero))))] };
}

/// <summary>The difficulties change size and timing, never the values of a unit.</summary>
public sealed record HoldTheLineDifficulty(OpponentDifficultyId Id, double Size, int PauseSeconds, int AttackSeconds);

public static class HoldTheLineRules
{
    public const int PreparationSeconds = 6 * 60;
    /// <summary>The attackers must stand alone in the center of the town for so long.</summary>
    public const int CaptureSeconds = 30;
    public const float CenterMeters = 60;
    /// <summary>An attack is beaten when at most this share of it is left.</summary>
    public const double BeatenShare = .1;
    /// <summary>The attackers never arrive closer to the base or the town than this.</summary>
    public const float MinimumArrivalMeters = 500;
    /// <summary>Tanks get 1,000 m out of a full tank, and soldiers need about three minutes for this way.</summary>
    public const float LongestWayMeters = 850;
    public const int Attacks = 10;
    /// <summary>Everything the town has when the match starts.</summary>
    public static IReadOnlyList<(UnitId Unit, int Count)> Garrison { get; } =
        [(UnitIds.RifleSquad, 6), (UnitIds.MachineGunTeam, 2), (UnitIds.AntiTankTeam, 2), (UnitIds.CombatEngineer, 1), (UnitIds.SupplyTruck, 1), (UnitIds.MainBattleTank, 2)];

    public static ReadOnlyCollection<HoldTheLineWave> Waves { get; } = Array.AsReadOnly<HoldTheLineWave>(
    [
        new(UnitRank.None, [(UnitIds.RifleSquad, 2)]),
        new(UnitRank.None, [(UnitIds.RifleSquad, 3), (UnitIds.ScoutVehicle, 1)]),
        new(UnitRank.None, [(UnitIds.RifleSquad, 3), (UnitIds.MachineGunTeam, 1), (UnitIds.ScoutVehicle, 1)]),
        new(UnitRank.Seasoned, [(UnitIds.RifleSquad, 4), (UnitIds.MainBattleTank, 1), (UnitIds.AntiTankTeam, 1)]),
        new(UnitRank.Seasoned, [(UnitIds.RifleSquad, 4), (UnitIds.MainBattleTank, 1), (UnitIds.MortarTeam, 1)]),
        new(UnitRank.Seasoned, [(UnitIds.RifleSquad, 4), (UnitIds.MainBattleTank, 1), (UnitIds.MachineGunTeam, 1), (UnitIds.InfantryFightingVehicle, 1)]),
        new(UnitRank.Veteran, [(UnitIds.RifleSquad, 6), (UnitIds.MainBattleTank, 2), (UnitIds.AntiTankTeam, 1), (UnitIds.MortarTeam, 1)]),
        new(UnitRank.Veteran, [(UnitIds.RifleSquad, 6), (UnitIds.MainBattleTank, 2), (UnitIds.InfantryFightingVehicle, 1), (UnitIds.MobileArtillery, 1)]),
        new(UnitRank.Veteran, [(UnitIds.RifleSquad, 7), (UnitIds.MainBattleTank, 2), (UnitIds.MachineGunTeam, 1), (UnitIds.MortarTeam, 1)]),
        new(UnitRank.Elite, [(UnitIds.RifleSquad, 8), (UnitIds.MainBattleTank, 3), (UnitIds.InfantryFightingVehicle, 1), (UnitIds.AntiTankTeam, 1), (UnitIds.MobileArtillery, 1)])
    ]);

    public static ReadOnlyCollection<OpponentDifficultyId> Difficulties { get; } =
        Array.AsReadOnly([OpponentDifficultyId.Easy, OpponentDifficultyId.Standard, OpponentDifficultyId.Hard]);

    public static HoldTheLineDifficulty Get(OpponentDifficultyId id) => id switch
    {
        OpponentDifficultyId.Easy => new(id, .7, 120, 420),
        OpponentDifficultyId.Standard => new(id, 1, 90, 360),
        OpponentDifficultyId.Hard => new(id, 1.5, 60, 300),
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    /// <summary>The attacks of one match. They must grow in number, or in quality with at least the same number.</summary>
    public static IReadOnlyList<HoldTheLineWave> Plan(OpponentDifficultyId id)
    {
        HoldTheLineDifficulty difficulty = Get(id);
        HoldTheLineWave[] waves = [.. Waves.Select(wave => wave.Scale(difficulty.Size))];
        for (int i = 1; i < waves.Length; i++)
            if (waves[i].Size < waves[i - 1].Size || waves[i].Rank < waves[i - 1].Rank)
                throw new InvalidOperationException($"Attack {i + 1} is weaker than the one before.");
        return waves;
    }

    /// <summary>One to five stars for a town that was held, by the losses of the defenders. None for a lost one.</summary>
    public static int Rate(bool held, int fielded, int lost) =>
        !held ? 0 : fielded <= 0 ? 5 : Math.Clamp(5 - (int)(5.0 * lost / fielded), 1, 5);
}

public enum HoldTheLinePhase : byte { Preparation, Attack, Pause, Over }

/// <summary>What the defender knows: the next direction and time, and how the town stands.</summary>
public sealed record HoldTheLineReadModel(HoldTheLinePhase Phase, int Attack, int Attacks, int SecondsLeft, string Direction, Vector3 Arrival,
    Vector3 Town, int CaptureSeconds, bool Held, int Rating);

/// <summary>
/// Sends ten attacks against a town. The attackers arrive at the edge of the map with their own ammunition and fuel.
/// The opponent system leads them, see <see cref="SkirmishOpponentSystem"/>.
/// </summary>
public sealed class HoldTheLineSystem : ISimulationSystem
{
    private const float EdgeMeters = 48;

    private readonly EntityId _match, _core;
    private readonly UnitFactory _factory;
    private readonly UnitDefinitionCatalog _units;
    private readonly HierarchicalPathfinder _paths;
    private readonly AxisAlignedBounds _bounds;
    private readonly IReadOnlyList<HoldTheLineWave> _plan;
    private readonly ulong _seed;
    private readonly HashSet<EntityId> _wave = [], _defenders = [];
    private (string Name, Vector3 Place)[] _arrivals = [];
    private int _attack, _seconds, _waveSize, _captured, _fielded, _lost;
    private (string Name, Vector3 Place) _next;
    private HoldTheLinePhase _phase;
    private bool _held;

    public HoldTheLineSystem(EntityId match, EntityId core, PlayerId defender, PlayerId attacker, Vector3 town, OpponentDifficultyId difficulty,
        UnitFactory factory, UnitDefinitionCatalog units, HierarchicalPathfinder paths, in AxisAlignedBounds bounds, Vector3 home, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(units);
        ArgumentNullException.ThrowIfNull(paths);
        _match = match;
        _core = core;
        Defender = defender;
        Attacker = attacker;
        Town = town;
        Home = home;
        Difficulty = HoldTheLineRules.Get(difficulty);
        _plan = HoldTheLineRules.Plan(difficulty);
        _factory = factory;
        _units = units;
        _paths = paths;
        _bounds = bounds;
        _seed = seed;
        _seconds = HoldTheLineRules.PreparationSeconds;
    }

    public SimulationPhase Phase => SimulationPhase.SnapshotEvents;
    public PlayerId Defender { get; }
    public PlayerId Attacker { get; }
    public Vector3 Town { get; }
    public Vector3 Home { get; }
    public HoldTheLineDifficulty Difficulty { get; }
    /// <summary>Where the running attack came from.</summary>
    public Vector3 Arrival { get; private set; }
    /// <summary>How many units of each attack have reached the town. For reports.</summary>
    public IReadOnlyList<int> Reached => _reached;
    private readonly int[] _reached = new int[HoldTheLineRules.Attacks];
    private readonly HashSet<EntityId> _there = [];

    /// <summary>The town that is held: the nearest one, a smaller settlement without a town, or else the nearest site.</summary>
    /// <remarks>Narrow rows of houses can close the middle of a town for tanks. Then the nearest place counts that they reach.</remarks>
    public static Vector3 FindTown(BattlefieldDefinition battlefield, Vector3 home, HierarchicalPathfinder paths)
    {
        ArgumentNullException.ThrowIfNull(battlefield);
        ArgumentNullException.ThrowIfNull(paths);
        // Something this close belongs to the base.
        const float outside = 180;
        IEnumerable<Vector3> Places(SettlementKind kind) => battlefield.Settlement.Places.Where(place => place.Kind == kind)
            .Select(place => new Vector3(place.X / 1000f, home.Y, place.Z / 1000f));
        var tank = NavigationCapabilities.For(NavigationMovementClass.Tracked);
        foreach (IEnumerable<Vector3> group in new[] { Places(SettlementKind.Town), Places(SettlementKind.Village), battlefield.Sites.Select(site => site.Position) })
            foreach (Vector3 place in group.Where(place => Distance(place, home) >= outside).OrderBy(place => Distance(place, home)).ThenBy(place => place.X).ThenBy(place => place.Z))
                for (int step = 0; step < 60; step++)
                {
                    Vector3 center = place + Spiral(step) * 16;
                    if (paths.World.Grid.IsOpenGround(center, tank) && paths.FindPath(home + Vector3.Normalize(center - home) * 90, center, tank, projectBlockedEndpoints: true).Succeeded)
                        return center;
                }

        throw new InvalidOperationException("This map has nothing to hold.");
    }

    public HoldTheLineReadModel Capture() => new(_phase, _attack, HoldTheLineRules.Attacks, _seconds, _next.Name ?? "", _next.Place, Town,
        _captured, _held, HoldTheLineRules.Rate(_held, _fielded, _lost));

    /// <summary>Lets tests skip a waiting time.</summary>
    internal void Hurry() => _seconds = Math.Min(_seconds, 1);

    internal object CaptureAuthoritative() => new
    {
        Phase = _phase, Attack = _attack, Seconds = _seconds, WaveSize = _waveSize, Captured = _captured, Fielded = _fielded, Lost = _lost,
        Next = _next.Name, Wave = _wave.Order().Select(unit => unit.ToString()).ToArray()
    };

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (context.Tick.Value % FixedTickClock.DefaultTicksPerSecond != 0 || _phase == HoldTheLinePhase.Over ||
            !entities.TryGetComponent(_match, out MatchState state)) return;
        if (state.HasResult) { _phase = HoldTheLinePhase.Over; return; }
        if (state.Lifecycle != MatchLifecyclePhase.Running) return;
        if (_arrivals.Length == 0) { _arrivals = FindArrivals(); Announce(); }
        CountDefenders(entities);
        _wave.RemoveWhere(unit => !entities.IsAlive(unit) || entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted);
        foreach (EntityId unit in _wave)
            if (_attack > 0 && Distance(entities.GetComponent<WorldTransform>(unit).Position, Town) <= HoldTheLineRules.CenterMeters * 3 && _there.Add(unit))
                _reached[_attack - 1]++;

        if (!entities.IsAlive(_core) || !entities.HasComponent<CommandFacility>(_core)) { Lose(context, MatchTerminationReason.CommandCoreDestroyed); return; }
        _captured = IsCenterTaken(entities) ? _captured + 1 : 0;
        if (_captured >= HoldTheLineRules.CaptureSeconds) { Lose(context, MatchTerminationReason.TownLost); return; }

        _seconds = Math.Max(0, _seconds - 1);
        if (_phase == HoldTheLinePhase.Attack)
        {
            bool last = _attack >= HoldTheLineRules.Attacks;
            bool beaten = _wave.Count <= _waveSize * HoldTheLineRules.BeatenShare;
            // The survivors of an attack go on, but they do not hold up the next one. The town is also held when the last attack does not take it in time.
            if (!beaten && _seconds > 0) return;
            if (last)
            {
                _phase = HoldTheLinePhase.Over;
                _held = true;
                MatchLifecycle.ResolveVictory(entities, _match, Defender, Attacker, MatchTerminationReason.TownHeld, context.Tick);
                return;
            }

            _phase = HoldTheLinePhase.Pause;
            _seconds = Difficulty.PauseSeconds;
            Announce();
            return;
        }

        if (_seconds == 0) SendAttack(entities);
    }

    private void Lose(SimulationContext context, MatchTerminationReason reason)
    {
        _phase = HoldTheLinePhase.Over;
        MatchLifecycle.ResolveVictory(context.Entities, _match, Attacker, Defender, reason, context.Tick);
    }

    private bool IsCenterTaken(EntityRegistry entities)
    {
        bool attackers = false;
        foreach (EntityId unit in entities.Query<ControllableEntity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (Distance(entities.GetComponent<WorldTransform>(unit).Position, Town) > HoldTheLineRules.CenterMeters ||
                !entities.HasComponent<GroundMovement>(unit) || entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted) continue;
            PlayerId owner = entities.GetComponent<ControllableEntity>(unit).Owner;
            if (owner == Defender) return false;
            attackers |= owner == Attacker;
        }

        return attackers;
    }

    private void CountDefenders(EntityRegistry entities)
    {
        _lost += _defenders.RemoveWhere(unit => !entities.IsAlive(unit) || entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted);
        foreach (EntityId unit in entities.Query<ControllableEntity, WeaponState>())
            if (entities.GetComponent<ControllableEntity>(unit).Owner == Defender && entities.HasComponent<GroundMovement>(unit) && _defenders.Add(unit)) _fielded++;
    }

    // Eight directions from the town to the edge of the map. On a large map the attackers would need too much time and fuel from there,
    // so they appear on their way, as if they had already driven a part of it.
    private (string, Vector3)[] FindArrivals()
    {
        var found = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        var tank = NavigationCapabilities.For(NavigationMovementClass.Tracked);
        Vector3 low = _bounds.Minimum + new Vector3(EdgeMeters, 0, EdgeMeters), high = _bounds.Maximum - new Vector3(EdgeMeters, 0, EdgeMeters);
        for (int direction = 0; direction < Names.Length; direction++)
        {
            float angle = direction * MathF.Tau / Names.Length;
            var way = new Vector3(MathF.Sin(angle), 0, -MathF.Cos(angle));
            float alongX = MathF.Abs(way.X) < .01f ? float.MaxValue : ((way.X > 0 ? high.X : low.X) - Town.X) / way.X;
            float alongZ = MathF.Abs(way.Z) < .01f ? float.MaxValue : ((way.Z > 0 ? high.Z : low.Z) - Town.Z) / way.Z;
            Vector3 edge = Town + way * MathF.Min(alongX, alongZ);
            Vector3 side = alongX < alongZ ? Vector3.UnitZ : Vector3.UnitX;
            // The exact edge may be a mountain or a river, so places beside it are tried too.
            for (int step = 0; step < 13; step++)
            {
                Vector3 place = Vector3.Clamp(edge + side * ((step + 1) / 2 * (step % 2 == 0 ? 1 : -1) * 48f), low with { Y = 0 }, high with { Y = 0 });
                if (!_paths.World.Grid.IsOpenGround(place, tank)) continue;
                if (!TryShorten(ref place) || !IsFarEnough(place)) continue;
                // The player reads the direction from which the attack comes in the end.
                found.TryAdd(Name(place), place);
                break;
            }
        }

        return found.Count > 0 ? [.. found.Select(arrival => (arrival.Key, arrival.Value))] : throw new InvalidOperationException("No attack can reach the town on this map.");
    }

    private static readonly string[] Names = ["NORTH", "NORTHEAST", "EAST", "SOUTHEAST", "SOUTH", "SOUTHWEST", "WEST", "NORTHWEST"];

    private string Name(Vector3 place) =>
        Names[(int)MathF.Round(MathF.Atan2(place.X - Town.X, Town.Z - place.Z) / MathF.Tau * Names.Length + Names.Length) % Names.Length];

    // From a place on the way the attackers can get another way than from the edge, so the last search has to fit.
    private bool TryShorten(ref Vector3 place)
    {
        var tank = NavigationCapabilities.For(NavigationMovementClass.Tracked);
        for (int search = 0; search < 4; search++)
        {
            if (_paths.FindPath(place, Town, tank, projectBlockedEndpoints: true).Path is not { } path) return false;
            float length = 0;
            for (int i = 0; i < path.Waypoints.Count; i++) length += Distance(i > 0 ? path.Waypoints[i - 1] : place, path.Waypoints[i]);
            if (length <= HoldTheLineRules.LongestWayMeters + 1) return true;
            place = Shorten(place, path.Waypoints);
        }

        return false;
    }

    private bool IsFarEnough(Vector3 place) => Distance(place, Town) >= HoldTheLineRules.MinimumArrivalMeters && Distance(place, Home) >= HoldTheLineRules.MinimumArrivalMeters &&
        _paths.World.Grid.IsOpenGround(place, NavigationCapabilities.For(NavigationMovementClass.Tracked));

    private static Vector3 Shorten(Vector3 start, IReadOnlyList<Vector3> way)
    {
        float left = HoldTheLineRules.LongestWayMeters;
        for (int i = way.Count - 1; i >= 0; i--)
        {
            Vector3 from = i > 0 ? way[i - 1] : start;
            float length = Distance(from, way[i]);
            if (length > left) return Vector3.Lerp(way[i], from, left / length) with { Y = 0 };
            left -= length;
        }

        return start;
    }

    // The seed decides the directions, and none comes twice in a row.
    private void Announce()
    {
        string? last = _next.Name;
        int first = (int)(Mix(_seed + (ulong)_attack * 0x9E3779B97F4A7C15UL) % (ulong)_arrivals.Length);
        if (_arrivals.Length > 1 && _arrivals[first].Name == last) first = (first + 1) % _arrivals.Length;
        _next = _arrivals[first];
        // Ruins and obstacles of the match can close a way. Then the attackers start closer, or come from another side.
        for (int i = 0; i < _arrivals.Length; i++)
        {
            (string name, Vector3 place) = _arrivals[(first + i) % _arrivals.Length];
            if (name == last && _arrivals.Length > 1 || !TryShorten(ref place) || !IsFarEnough(place)) continue;
            _next = (name, place);
            return;
        }
    }

    private void SendAttack(EntityRegistry entities)
    {
        HoldTheLineWave wave = _plan[_attack++];
        _phase = HoldTheLinePhase.Attack;
        _seconds = _attack == HoldTheLineRules.Attacks ? Difficulty.AttackSeconds * 2 : Difficulty.AttackSeconds;
        Arrival = _next.Place;
        _waveSize = _wave.Count + wave.Size;
        var grid = _paths.World.Grid;
        int spot = 0;
        foreach ((UnitId type, int count) in wave.Units)
            for (int i = 0; i < count; i++)
            {
                UnitDefinition definition = _units[type] with { InitialFuelFraction = 1, InitialAmmunitionFraction = 1 };
                var capabilities = NavigationCapabilities.For(definition.MovementClass);
                Vector3 place = Arrival;
                for (; spot < 400; spot++)
                {
                    Vector3 candidate = Arrival + Spiral(spot) * 11;
                    if (candidate.X < _bounds.Minimum.X + 12 || candidate.Z < _bounds.Minimum.Z + 12 || candidate.X > _bounds.Maximum.X - 12 || candidate.Z > _bounds.Maximum.Z - 12 ||
                        !grid.IsOpenGround(candidate, capabilities) || !grid.IsOpenLine(Arrival, candidate, definition.MovementClass != NavigationMovementClass.Infantry)) continue;
                    place = candidate;
                    spot++;
                    break;
                }

                EntityId unit = _factory.Create(definition, place, Attacker);
                if (wave.Rank > UnitRank.None && entities.TryGetComponent(unit, out UnitExperience experience))
                    entities.SetComponent(unit, experience with { Points = UnitExperienceRules.PointsFor(wave.Rank) });
                _wave.Add(unit);
            }
    }

    // Square rings around the middle.
    private static Vector3 Spiral(int index)
    {
        if (index == 0) return Vector3.Zero;
        int ring = (int)Math.Ceiling((Math.Sqrt(index + 1) - 1) / 2), side = ring * 2, first = (side - 1) * (side - 1), step = index - first;
        (int x, int z) = (step / side) switch
        {
            0 => (-ring + step, -ring),
            1 => (ring, -ring + step - side),
            2 => (ring - (step - side * 2), ring),
            _ => (-ring, ring - (step - side * 3))
        };
        return new(x, 0, z);
    }

    private static ulong Mix(ulong value)
    {
        value = (value ^ value >> 30) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ value >> 27) * 0x94D049BB133111EBUL;
        return value ^ value >> 31;
    }

    internal static float Distance(Vector3 first, Vector3 second) => Vector2.Distance(new(first.X, first.Z), new(second.X, second.Z));
}
