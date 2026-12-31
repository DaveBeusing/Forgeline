using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public enum DuelPlace : byte { Open = 1, Cover = 2, Wood = 3, Village = 4 }

/// <summary>Which units to compare and how often. Null means all units of the game that come from a barracks or a vehicle factory.</summary>
public sealed record UnitDuelOptions
{
    public IReadOnlyList<UnitId>? Units { get; init; }
    public IReadOnlyList<DuelPlace> Places { get; init; } = [DuelPlace.Open, DuelPlace.Cover, DuelPlace.Wood, DuelPlace.Village];
    public IReadOnlyList<int> Distances { get; init; } = [UnitDuels.ShortMeters, UnitDuels.LongMeters];
    public int Seeds { get; init; } = 2;
    /// <summary>How many battles run at the same time. The table does not depend on it.</summary>
    public int Workers { get; init; } = Environment.ProcessorCount;
}

/// <summary>All battles of two units at one place and distance. The first unit attacks in one half of them and defends in the other.</summary>
public sealed record DuelRow(UnitId First, UnitId Second, DuelPlace Place, int Distance, int FirstCount, int SecondCount,
    int Battles, int FirstWins, int SecondWins, double FirstLeft, double SecondLeft, double Seconds, double FirstAmmunition, double SecondAmmunition);

/// <summary>One battle of <see cref="UnitDuels.Attack"/>. The shares say how much of each group is left.</summary>
public readonly record struct DuelBattle(double AttackerLeft, double DefenderLeft, double Seconds);

/// <summary>
/// Lets groups of equal cost fight each other under the normal rules and writes down who wins. Every battle is a match of its own,
/// so its result depends on nothing but its seed.
/// </summary>
public static class UnitDuels
{
    public const int ShortMeters = 80, LongMeters = 250;
    /// <summary>A battle without a winner after this time goes to the side with clearly more left.</summary>
    public const int MaximumSeconds = 150;
    /// <summary>A battle ends early when nobody was hurt for this long.</summary>
    public const int QuietSeconds = 60;
    /// <summary>The share of its group by which a side has to be ahead to win a battle that ran out of time.</summary>
    public const double ClearLead = .25;
    private const int MaximumGroup = 16, SmallestLargerGroup = 3, StepTicks = 5, RoundsPerOrder = 4;
    private const float SpacingMeters = 10, PlaceHalfMeters = 35;
    private const string CompositionKey = "unit-duels.v1";
    private static readonly PlayerId s_attacker = new(1), s_defender = new(2);

    /// <summary>
    /// What a unit costs in raw materials. One unit of steel, fuel or electronics takes one unit of its raw material. Ammunition is made
    /// of steel and electronics and takes 0.8.
    /// </summary>
    public static double Cost(UnitDefinition unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return unit.Costs.Sum(static cost => cost.Quantity * (cost.ResourceId == ResourceIds.Ammunition ? .8 : 1));
    }

    public static bool IsArmed(UnitDefinition unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return unit.WeaponId != default || unit.ArtilleryWeaponId != default;
    }

    /// <summary>Whether a unit has a weapon for this kind of target. A tank gun, for example, does not aim at soldiers.</summary>
    public static bool CanAttack(MatchContent content, UnitDefinition unit, UnitDefinition target)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(target);
        return unit.ArtilleryWeaponId != default ||
            unit.WeaponId != default && content.Weapons.GetRequired(unit.WeaponId).Effectiveness.CanEngage(target.TargetClass);
    }

    /// <summary>The smallest groups that cost nearly the same.</summary>
    public static (int First, int Second) Groups(double firstCost, double secondCost)
    {
        (int, int) best = default;
        double least = double.MaxValue;
        for (int first = 1; first <= MaximumGroup; first++)
            for (int second = 1; second <= MaximumGroup; second++)
            {
                if (Math.Max(first, second) < SmallestLargerGroup) continue;
                double a = first * firstCost, b = second * secondCost;
                // One more unit is worth it only when the groups come closer to each other by one percent.
                double score = Math.Abs(a - b) / Math.Max(a, b) + .01 * (first + second);
                if (score >= least) continue;
                least = score;
                best = (first, second);
            }
        return best;
    }

    /// <summary>Every unit against every other unit. Two units that cannot attack each other are left out.</summary>
    public static DuelTable Run(MatchComposition composition, UnitDuelOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Seeds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Workers);
        UnitDefinitionCatalog catalog = composition.Content.Units;
        UnitDefinition[] units = [.. (options.Units ?? [.. catalog.Definitions.Where(static unit => unit.RequiredProductionCapability is not (UnitProductionCapability.Field or UnitProductionCapability.Air or UnitProductionCapability.Runway)).Select(static unit => unit.Id)]).Distinct().Order().Select(id => catalog[id])];
        Arena arena = Arena.Find(composition);
        var pairs = (from first in units
                     from second in units
                     where first.Id.CompareTo(second.Id) < 0 && (CanAttack(composition.Content, first, second) || CanAttack(composition.Content, second, first))
                     from place in options.Places
                     from distance in options.Distances
                     select (first, second, place, distance)).ToArray();
        int battles = options.Seeds * 2;
        var outcomes = new Outcome[pairs.Length * battles];
        Parallel.ForEach(Partitioner.Create(Enumerable.Range(0, outcomes.Length), EnumerablePartitionerOptions.NoBuffering),
            new ParallelOptions { MaxDegreeOfParallelism = options.Workers, CancellationToken = cancellationToken }, index =>
            {
                (UnitDefinition first, UnitDefinition second, DuelPlace place, int distance) = pairs[index / battles];
                int battle = index % battles;
                (int firstCount, int secondCount) = Groups(Cost(first), Cost(second));
                bool firstAttacks = battle % 2 == 0;
                // Both units meet the same ground: the seed does not depend on who attacks.
                Outcome outcome = firstAttacks
                    ? Fight(arena, place, distance, battle / 2, first, firstCount, second, secondCount, cancellationToken)
                    : Fight(arena, place, distance, battle / 2, second, secondCount, first, firstCount, cancellationToken);
                outcomes[index] = firstAttacks ? outcome : outcome.Swapped();
            });

        var rows = new DuelRow[pairs.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            (UnitDefinition first, UnitDefinition second, DuelPlace place, int distance) = pairs[i];
            ReadOnlySpan<Outcome> all = outcomes.AsSpan(i * battles, battles);
            var sum = new Outcome();
            int wins = 0, losses = 0;
            foreach (Outcome outcome in all)
            {
                sum = sum.Plus(outcome);
                if (outcome.Winner > 0) wins++;
                else if (outcome.Winner < 0) losses++;
            }
            (int firstCount, int secondCount) = Groups(Cost(first), Cost(second));
            rows[i] = new(first.Id, second.Id, place, distance, firstCount, secondCount, battles, wins, losses,
                sum.Left / battles, sum.OtherLeft / battles, sum.Seconds / battles, sum.Ammunition / battles, sum.OtherAmmunition / battles);
        }
        return new DuelTable(composition.Content, units, rows, options.Seeds);
    }

    /// <summary>One group attacks another in every battle. For questions about a certain situation, so the groups may cost anything.</summary>
    public static IReadOnlyList<DuelBattle> Attack(MatchComposition composition, UnitId attacker, int attackers, UnitId defender, int defenders,
        DuelPlace place, int distance, int seeds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attackers);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(defenders);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(distance);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seeds);
        UnitDefinitionCatalog catalog = composition.Content.Units;
        Arena arena = Arena.Find(composition);
        var battles = new DuelBattle[seeds];
        Parallel.For(0, seeds, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = cancellationToken }, seed =>
        {
            Outcome outcome = Fight(arena, place, distance, seed, catalog[attacker], attackers, catalog[defender], defenders, cancellationToken);
            battles[seed] = new(outcome.Left, outcome.OtherLeft, outcome.Seconds);
        });
        return battles;
    }

    private readonly record struct Outcome(double Left, double OtherLeft, double Seconds, double Ammunition, double OtherAmmunition)
    {
        /// <summary>1 when the first side won, -1 when the other one did, 0 for a draw.</summary>
        public int Winner => Left > 0 && OtherLeft <= 0 ? 1 : OtherLeft > 0 && Left <= 0 ? -1 :
            Left - OtherLeft >= ClearLead ? 1 : OtherLeft - Left >= ClearLead ? -1 : 0;

        public Outcome Swapped() => new(OtherLeft, Left, Seconds, OtherAmmunition, Ammunition);
        public Outcome Plus(Outcome other) => new(Left + other.Left, OtherLeft + other.OtherLeft, Seconds + other.Seconds,
            Ammunition + other.Ammunition, OtherAmmunition + other.OtherAmmunition);
    }

    private static Outcome Fight(Arena arena, DuelPlace place, int distance, int seed, UnitDefinition attacker, int attackers,
        UnitDefinition defender, int defenders, CancellationToken cancellationToken)
    {
        using MatchRuntime match = arena.Create(place, seed);
        EntityRegistry entities = match.Simulation.Entities;
        var random = new SimulationRandom((ulong)seed * 7919 + (ulong)place * 104_729 + (ulong)distance);
        (float sine, float cosine) = MathF.SinCos(random.NextUInt32() / (float)uint.MaxValue * MathF.Tau);
        Vector2 middle = arena.Middle(place), ahead = new(sine, cosine);
        var attack = new Side(match, attacker, attackers, s_attacker, middle - ahead * distance, ahead);
        var defence = new Side(match, defender, defenders, s_defender, middle, -ahead);
        SimulationTick now = match.Simulation.CurrentTick;
        // Artillery drives up only until it sees the enemy.
        float gap = attacker.ArtilleryWeaponId == default ? 0 : MathF.Min(distance, attacker.VisualSensorRangeMeters * .8f);
        Vector3 destination = Ground(match.Terrain, middle - ahead * gap);
        match.Simulation.SubmitCommand(attacker.WeaponId != default
            ? new AttackMoveCommand(s_attacker, attack.Units, destination, now)
            : new MoveEntitiesCommand(s_attacker, attack.Units, destination, now), now.Next());

        int ticksPerSecond = FixedTickClock.DefaultTicksPerSecond, ticks = 0, quiet = 0;
        double left = 1, otherLeft = 1;
        while (ticks < MaximumSeconds * ticksPerSecond && quiet < QuietSeconds * ticksPerSecond && left > 0 && otherLeft > 0)
        {
            attack.OrderFire(defence);
            defence.OrderFire(attack);
            match.Simulation.RunTicks(StepTicks, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ticks += StepTicks;
            (double before, double otherBefore) = (left, otherLeft);
            (left, otherLeft) = (attack.Measure(), defence.Measure());
            quiet = left < before || otherLeft < otherBefore ? 0 : quiet + StepTicks;
        }
        return new(left, otherLeft, ticks / (double)ticksPerSecond, attack.AmmunitionUsed, defence.AmmunitionUsed);
    }

    internal static Vector3 Ground(TerrainWorld terrain, Vector2 place) => terrain.TrySampleHeight(place.X, place.Y, out float height)
        ? new(place.X, height, place.Y)
        : throw new InvalidOperationException("The place of a duel lies outside of the map.");

    private sealed class Side
    {
        private readonly MatchRuntime _match;
        private readonly UnitDefinition _unit;
        private readonly PlayerId _owner;
        private readonly double[] _ammunition;
        private readonly double _started;

        internal Side(MatchRuntime match, UnitDefinition unit, int count, PlayerId owner, Vector2 place, Vector2 ahead)
        {
            _match = match;
            _unit = unit;
            _owner = owner;
            Units = new EntityId[count];
            _ammunition = new double[count];
            EntityRegistry entities = match.Simulation.Entities;
            Vector2 across = new(ahead.Y, -ahead.X);
            int columns = Math.Min(count, 6);
            var heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(ahead.X, ahead.Y));
            for (int i = 0; i < count; i++)
            {
                Vector2 spot = place + across * ((i % columns - (columns - 1) / 2f) * SpacingMeters) - ahead * (i / columns * SpacingMeters);
                EntityId id = Units[i] = match.UnitFactory.Create(unit, Free(spot, unit), owner);
                entities.SetComponent(id, entities.GetComponent<WorldTransform>(id) with { Rotation = heading });
                // Crews set up in the direction in which they stand.
                entities.SetComponent(id, entities.GetComponent<GroundMovementState>(id) with { HeadingRadians = MathF.Atan2(ahead.X, ahead.Y) });
                // Some units hold their fire until someone orders them to shoot. Here everybody fights.
                if (entities.HasComponent<FirePolicyState>(id)) entities.SetComponent(id, new FirePolicyState(FirePolicy.FireAtWill));
                // Nobody leaves the battle to fetch supplies.
                if (entities.HasComponent<AutomaticResupplyPolicy>(id)) entities.RemoveComponent<AutomaticResupplyPolicy>(id);
            }
            Measure();
            _started = _ammunition.Sum();
        }

        internal EntityId[] Units { get; }

        /// <summary>
        /// Artillery and mortars shoot only on orders. Whoever has nothing to do gets one against the nearest enemy that the own side sees,
        /// as a player would give it.
        /// </summary>
        internal void OrderFire(Side enemy)
        {
            if (_unit.ArtilleryWeaponId == default) return;
            EntityRegistry entities = _match.Simulation.Entities;
            SimulationTick now = _match.Simulation.CurrentTick;
            foreach (EntityId gun in Units)
            {
                if (!entities.IsAlive(gun) || entities.TryGetComponent(gun, out FireMissionState mission) && mission.Status is not (FireMissionStatus.Complete or FireMissionStatus.Cancelled)) continue;
                Vector3 position = entities.GetComponent<WorldTransform>(gun).Position;
                Vector3? nearest = null;
                foreach (EntityId target in enemy.Units)
                {
                    if (!entities.IsAlive(target) || !_match.Intelligence.IsEntityCurrentlyIdentified(new((uint)_owner.Value), target)) continue;
                    Vector3 place = entities.GetComponent<WorldTransform>(target).Position;
                    if (nearest is not { } known || Vector3.DistanceSquared(place, position) < Vector3.DistanceSquared(known, position)) nearest = place;
                }
                if (nearest is { } aim) _match.Simulation.SubmitCommand(new FireMissionCommand(_owner, [gun], aim, RoundsPerOrder, now), now.Next());
            }
        }

        internal double AmmunitionUsed => Math.Max(0, _started - _ammunition.Sum());

        /// <summary>The share of the group that is left. Each unit counts by its health.</summary>
        internal double Measure()
        {
            EntityRegistry entities = _match.Simulation.Entities;
            double left = 0;
            for (int i = 0; i < Units.Length; i++)
            {
                if (!entities.IsAlive(Units[i]) || !entities.TryGetComponent(Units[i], out HealthState health) || health.Current <= 0) continue;
                left += health.Current / health.Maximum;
                if (entities.TryGetComponent(Units[i], out AmmunitionState state))
                    _ammunition[i] = _match.Inventories.GetQuantity(state.InventoryId, ResourceIds.Ammunition);
            }
            return left / Units.Length;
        }

        private Vector3 Free(Vector2 place, UnitDefinition unit)
        {
            NavigationGrid grid = _match.Services.Navigation.World.Grid;
            NavigationCapabilities feet = NavigationCapabilities.For(unit.MovementClass);
            for (int i = 0; i < 400; i++)
            {
                (float sine, float cosine) = MathF.SinCos(i * 2.4f);
                Vector3 spot = Ground(_match.Terrain, place + new Vector2(sine, cosine) * i * .7f);
                if (grid.TryWorldToCell(spot, out NavigationCellCoordinate cell) && grid.IsTraversable(cell, feet)) return spot;
            }
            throw new InvalidOperationException($"There is no room for {unit.Key} at the place of the duel.");
        }
    }

    /// <summary>One map with its places: flat open ground, the same ground with cover or a wood on it, and a village.</summary>
    internal sealed class Arena(MatchComposition composition, Vector2 field, Vector2 village)
    {
        internal Vector2 Middle(DuelPlace place) => place == DuelPlace.Village ? village : field;

        internal MatchRuntime Create(DuelPlace place, int seed)
        {
            BattlefieldDefinition map = composition.Battlefield;
            var area = new AxisAlignedBounds(new(field.X - PlaceHalfMeters, -64, field.Y - PlaceHalfMeters),
                new(field.X + PlaceHalfMeters, 128, field.Y + PlaceHalfMeters));
            // The same values as the drawn cover and groves of the maps.
            TacticalAreaSet areas = place switch
            {
                DuelPlace.Cover => new([new("cover.duel", "Cover", area, .65, false)]),
                DuelPlace.Wood => new([new("screen.duel", "Wood", area, 1, true)]),
                _ => TacticalAreaSet.Empty
            };
            var battlefield = new BattlefieldDefinition(map.Metadata, [.. map.Starts], [.. map.Resources], [.. map.WorldObjects], [.. map.Sites],
                [.. map.RoadNodes], [.. map.RoadEdges], [.. map.Crossings], [.. map.Objectives], [.. map.StaticNavigationObstacles], map.TerrainVisual)
            { Settlement = map.Settlement, TacticalAreas = areas, MapRevision = map.MapRevision };
            return MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, (ulong)seed + 1,
                composition: composition with { Key = CompositionKey, Battlefield = battlefield, Identity = null }) with
            { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) });
        }

        internal static Arena Find(MatchComposition composition)
        {
            BattlefieldDefinition map = composition.Battlefield;
            TerrainWorld terrain = composition.CreateTerrain(map);
            Vector2[] objects = [.. map.Settlement.Objects.Select(static item => new Vector2(item.X, item.Z) / 1000)];
            Vector2[] starts = [.. map.Starts.Select(static start => new Vector2(start.Position.X, start.Position.Z))];
            const float reach = LongMeters + 50, step = 32;
            Vector2 field = default;
            float flattest = float.MaxValue;
            for (float z = reach; z <= map.Metadata.HeightMeters - reach; z += step)
                for (float x = reach; x <= map.Metadata.WidthMeters - reach; x += step)
                {
                    Vector2 place = new(x, z);
                    if (starts.Any(start => Vector2.Distance(start, place) < 2 * LongMeters)) continue;
                    float bumps = Bumps(terrain, map, objects, place, reach);
                    if (bumps >= flattest) continue;
                    flattest = bumps;
                    field = place;
                }
            Vector2 village = map.Settlement.Places.Where(static place => place.Kind == SettlementKind.Village)
                .Select(static place => new Vector2(place.X, place.Z) / 1000)
                .Where(place => place.X > reach && place.Y > reach && place.X < map.Metadata.WidthMeters - reach && place.Y < map.Metadata.HeightMeters - reach)
                .OrderByDescending(place => objects.Count(item => Vector2.Distance(item, place) < 90)).ThenBy(static place => place.X).ThenBy(static place => place.Y).First();
            return new(composition, field, village);
        }

        /// <summary>How uneven the ground around a place is. Houses and rocks count like hills.</summary>
        private static float Bumps(TerrainWorld terrain, BattlefieldDefinition map, Vector2[] objects, Vector2 place, float reach)
        {
            float middle = Ground(terrain, place).Y, bumps = 0;
            for (int turn = 0; turn < 16; turn++)
                for (int ring = 1; ring <= 5; ring++)
                {
                    (float sine, float cosine) = MathF.SinCos(turn * MathF.Tau / 16);
                    bumps += MathF.Abs(Ground(terrain, place + new Vector2(sine, cosine) * reach * ring / 5).Y - middle);
                }
            bumps += objects.Count(item => Vector2.Distance(item, place) < reach) * 5;
            foreach (AxisAlignedBounds item in map.StaticNavigationObstacles)
                if (Vector2.Distance(Vector2.Clamp(place, new(item.Minimum.X, item.Minimum.Z), new(item.Maximum.X, item.Maximum.Z)), place) < reach) bumps += 50;
            return bumps;
        }
    }
}

/// <summary>The result of all duels as a table for a spreadsheet and for reading.</summary>
public sealed class DuelTable
{
    /// <summary>A unit beats another one when it wins at least this share of their battles.</summary>
    public const double BeatsShare = .55;
    private readonly UnitDefinition[] _units;
    private readonly UnitDefinition[] _fighters;

    internal DuelTable(MatchContent content, UnitDefinition[] units, DuelRow[] rows, int seeds)
    {
        _units = units;
        // Someone who can shoot at aircraft only is no opponent for the units on the ground.
        UnitDefinition[] armed = [.. units.Where(UnitDuels.IsArmed)];
        _fighters = [.. armed.Where(unit => armed.Any(other => UnitDuels.CanAttack(content, unit, other)))];
        Rows = Array.AsReadOnly(rows);
        Seeds = seeds;
    }

    public IReadOnlyList<DuelRow> Rows { get; }
    public int Seeds { get; }

    /// <summary>The share of all battles against another unit that a unit wins, or null when both never met. A draw is no win for either.</summary>
    public double? WinShare(UnitId unit, UnitId other, DuelPlace? place = null)
    {
        int battles = 0, wins = 0;
        foreach (DuelRow row in Rows)
        {
            if (place is not null && row.Place != place) continue;
            if (row.First == unit && row.Second == other) wins += row.FirstWins;
            else if (row.First == other && row.Second == unit) wins += row.SecondWins;
            else continue;
            battles += row.Battles;
        }
        return battles == 0 ? null : wins / (double)battles;
    }

    /// <summary>Armed units that no other unit beats at equal cost.</summary>
    public IReadOnlyList<UnitDefinition> WithoutCounter => [.. _units.Where(unit => UnitDuels.IsArmed(unit) && !_units.Any(other => WinShare(other.Id, unit.Id) >= BeatsShare))];

    /// <summary>Armed units that beat no other armed unit at equal cost.</summary>
    public IReadOnlyList<UnitDefinition> WithoutVictory => [.. _units.Where(unit => UnitDuels.IsArmed(unit) &&
        !_units.Any(other => UnitDuels.IsArmed(other) && WinShare(unit.Id, other.Id) >= BeatsShare))];

    /// <summary>The mean share of wins against all units that can fight, or null when it met none of them.</summary>
    public double? MeanShare(UnitId unit)
    {
        double[] shares = [.. _fighters.Where(other => other.Id != unit).Select(other => WinShare(unit, other.Id)).OfType<double>()];
        return shares.Length == 0 ? null : shares.Average();
    }

    /// <summary>The armed units that beat a unit at equal cost.</summary>
    public IReadOnlyList<UnitDefinition> Counters(UnitId unit) => [.. _fighters.Where(other => WinShare(other.Id, unit) >= BeatsShare)];

    public string ToCsv()
    {
        var text = new StringBuilder("first,second,place,distance_m,first_count,second_count,battles,first_wins,second_wins,draws,first_left,second_left,seconds,first_ammunition,second_ammunition\n");
        foreach (DuelRow row in Rows)
            text.Append(CultureInfo.InvariantCulture, $"{Key(row.First)},{Key(row.Second)},{Name(row.Place)},{row.Distance},{row.FirstCount},{row.SecondCount},{row.Battles},{row.FirstWins},{row.SecondWins},{row.Battles - row.FirstWins - row.SecondWins},{row.FirstLeft:0.000},{row.SecondLeft:0.000},{row.Seconds:0.0},{row.FirstAmmunition:0.0},{row.SecondAmmunition:0.0}\n");
        return text.ToString();
    }

    public string ToMarkdown()
    {
        var text = new StringBuilder("# Unit duels\n\n");
        text.Append(CultureInfo.InvariantCulture, $"Groups of equal cost fight each other, {Rows.Sum(static row => row.Battles)} battles in total. A number is the share of its battles that the unit of the row wins against the unit of the column. Bold means that it beats the other unit, which takes {BeatsShare * 100:0} %. An empty field means that the two units cannot attack each other.\n");
        Matrix(text, "All places", null);
        text.Append("\n## Notes\n\n");
        List(text, "Units that nothing beats at equal cost", WithoutCounter);
        List(text, "Armed units that beat no other armed unit", WithoutVictory);
        text.Append("\n## Overall\n\nThe mean share of wins against all units that can fight on the ground, who beats the unit, and who beats it only on some kinds of ground.\n\n| Unit | Wins | Beaten by | Beaten in places by |\n| --- | ---: | --- | --- |\n");
        foreach ((UnitDefinition unit, double share) in _fighters.Select(unit => (unit, MeanShare(unit.Id) ?? 0)).OrderByDescending(static entry => entry.Item2).ThenBy(static entry => entry.unit.Id))
            text.Append(CultureInfo.InvariantCulture, $"| {unit.DisplayName} | {share * 100:0} % | {string.Join(", ", Counters(unit.Id).Select(static other => other.DisplayName))} | {string.Join(", ", PartialCounters(unit.Id))} |\n");
        foreach (DuelPlace place in Rows.Select(static row => row.Place).Distinct().Order()) Matrix(text, char.ToUpperInvariant(Name(place)[0]) + Name(place)[1..], place);
        text.Append("\n## Units\n\n| Unit | Cost in raw materials |\n| --- | ---: |\n");
        foreach (UnitDefinition unit in _units) text.Append(CultureInfo.InvariantCulture, $"| {unit.DisplayName} | {UnitDuels.Cost(unit):0} |\n");
        return text.ToString();
    }

    private IEnumerable<string> PartialCounters(UnitId unit)
    {
        DuelPlace[] places = [.. Rows.Select(static row => row.Place).Distinct().Order()];
        foreach (UnitDefinition other in _fighters.Except(Counters(unit)))
        {
            string[] won = [.. places.Where(place => WinShare(other.Id, unit, place) >= BeatsShare).Select(Name)];
            if (won.Length > 0) yield return $"{other.DisplayName} ({string.Join(", ", won)})";
        }
    }

    private void Matrix(StringBuilder text, string title, DuelPlace? place)
    {
        text.Append(CultureInfo.InvariantCulture, $"\n## {title}\n\n| Wins against |");
        foreach (UnitDefinition unit in _units) text.Append(CultureInfo.InvariantCulture, $" {unit.DisplayName} |");
        text.Append("\n| --- |").Insert(text.Length, " ---: |", _units.Length).Append('\n');
        foreach (UnitDefinition unit in _units.Where(UnitDuels.IsArmed))
        {
            text.Append(CultureInfo.InvariantCulture, $"| {unit.DisplayName} |");
            foreach (UnitDefinition other in _units)
            {
                if (WinShare(unit.Id, other.Id, place) is not { } share) text.Append(" |");
                else if (share >= BeatsShare) text.Append(CultureInfo.InvariantCulture, $" **{share * 100:0} %** |");
                else text.Append(CultureInfo.InvariantCulture, $" {share * 100:0} % |");
            }
            text.Append('\n');
        }
    }

    private static void List(StringBuilder text, string title, IReadOnlyList<UnitDefinition> units) =>
        text.Append(CultureInfo.InvariantCulture, $"- {title}: {(units.Count == 0 ? "none" : string.Join(", ", units.Select(static unit => unit.DisplayName)))}.\n");

    private string Key(UnitId id) => _units.First(unit => unit.Id == id).Key;
    private static string Name(DuelPlace place) => place.ToString().ToLowerInvariant();
}
