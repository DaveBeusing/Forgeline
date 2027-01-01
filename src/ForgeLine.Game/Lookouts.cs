using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <param name="IdentificationRange">Radar tells from this distance on what it sees.</param>
/// <param name="OnlySky">Nothing on the ground is looked for.</param>
internal readonly record struct SensorScan(EntityId Sensor, FactionId Faction, Sight Sight, int TraceBudget, int Interval,
    float IdentificationRange, bool IsVisual, bool OnlySky);

/// <summary>
/// Looks for the enemies in range of each sensor. Nothing changes meanwhile, so many sensors look at the same time.
/// What they make of it, such as who spends a trace on whom, is decided afterwards one by one.
/// </summary>
internal sealed class Lookouts
{
    private const int ScansPerBatch = 48;

    public readonly record struct Sighting(EntityId Entity, Vector3 Position);

    private readonly List<Lookout> _batches = [];
    private readonly Surroundings _surroundings = new();

    /// <summary>Everybody in range of the last sensors, friends included.</summary>
    public int Inspected { get; private set; }

    public void Look(SimulationContext context, SpatialGridIndex? index, SensorTargets targets, List<EntityId> bridges,
        List<SensorScan> scans, bool rotates)
    {
        int batches = (scans.Count + ScansPerBatch - 1) / ScansPerBatch;
        Surroundings? surroundings = index is null ? null : _surroundings;
        surroundings?.Collect(index!, targets, scans, context.Tick);
        while (_batches.Count < batches) _batches.Add(new());
        context.Jobs.Run(batches, batch =>
        {
            Lookout lookout = _batches[batch];
            lookout.Clear();
            int last = Math.Min(scans.Count, (batch + 1) * ScansPerBatch);
            for (int number = batch * ScansPerBatch; number < last; number++)
            {
                SensorScan scan = scans[number];
                if (!scan.OnlySky)
                    lookout.Look(context.Entities, surroundings, targets, bridges, scan,
                        rotates ? context.Tick.Value / (ulong)scan.Interval + scan.Sensor.Index : 0);
                lookout.Ends.Add(lookout.Sightings.Count);
            }
        });
        Inspected = 0;
        for (int batch = 0; batch < batches; batch++) Inspected += _batches[batch].Inspected;
    }

    /// <summary>What a sensor sees unless something stands in between, in the order in which it may trace.</summary>
    public ReadOnlySpan<Sighting> Of(int scan)
    {
        Lookout lookout = _batches[scan / ScansPerBatch];
        int place = scan % ScansPerBatch, start = place == 0 ? 0 : lookout.Ends[place - 1];
        return CollectionsMarshal.AsSpan(lookout.Sightings)[start..lookout.Ends[place]];
    }

    /// <summary>
    /// The places of everybody at this moment, in the order of the entities. Each sensor compares itself with all of
    /// them, eight or more at a time. That is faster than gathering the few that are near from the cells of the map.
    /// </summary>
    private sealed class Surroundings
    {
        private readonly List<SpatialEntry> _entries = [];
        private readonly Dictionary<FactionId, ulong[]> _enemies = [];
        private EntityId[] _entities = [];
        private float[] _minimumX = [], _maximumX = [], _minimumZ = [], _maximumZ = [];
        private SpatialGridIndex? _index;
        private ulong? _tick;

        public int Count => _entries.Count;

        public int Words => (Count + 63) / 64;

        public EntityId this[int place] => _entities[place];

        public void Collect(SpatialGridIndex index, SensorTargets targets, List<SensorScan> scans, SimulationTick tick)
        {
            if (_tick != tick.Value || _index != index)
            {
                (_index, _tick) = (index, tick.Value);
                _entries.Clear();
                _enemies.Clear();
                index.CopyEntries(_entries);
                _entries.Sort(static (left, right) => left.Entity.CompareTo(right.Entity));
                if (_entities.Length < Count)
                {
                    // Room for whole vectors at the end.
                    int capacity = (Count + 127) / 64 * 64;
                    _entities = new EntityId[capacity];
                    (_minimumX, _maximumX, _minimumZ, _maximumZ) = (new float[capacity], new float[capacity], new float[capacity], new float[capacity]);
                }

                for (int place = 0; place < Count; place++)
                {
                    SpatialEntry entry = _entries[place];
                    _entities[place] = entry.Entity;
                    (_minimumX[place], _maximumX[place]) = (entry.Bounds.Minimum.X, entry.Bounds.Maximum.X);
                    (_minimumZ[place], _maximumZ[place]) = (entry.Bounds.Minimum.Z, entry.Bounds.Maximum.Z);
                }

                // Nothing is near to what is not a number.
                for (int place = Count; place < _entities.Length; place++) _minimumX[place] = _maximumX[place] = float.NaN;
            }

            foreach (SensorScan scan in scans)
            {
                if (_enemies.ContainsKey(scan.Faction)) continue;
                var enemies = new ulong[Words];
                for (int place = 0; place < Count; place++)
                    if (targets.IsEnemy(_entities[place], scan.Faction)) enemies[place >> 6] |= 1UL << (place & 63);
                _enemies.Add(scan.Faction, enemies);
            }
        }

        public ReadOnlySpan<ulong> EnemiesOf(FactionId faction) => _enemies[faction];

        /// <summary>Which of the 64 places of a word are in range.</summary>
        public ulong InRange(int word, Vector3 center, float radius)
        {
            ulong near = 0;
            var (x, z, farthest) = (Vector256.Create(center.X), Vector256.Create(center.Z), Vector256.Create(radius * radius));
            ref float minimumX = ref _minimumX[word * 64], maximumX = ref _maximumX[word * 64];
            ref float minimumZ = ref _minimumZ[word * 64], maximumZ = ref _maximumZ[word * 64];
            for (nuint place = 0; place < 64; place += (nuint)Vector256<float>.Count)
            {
                var awayX = x - Vector256.Max(Vector256.Min(x, Vector256.LoadUnsafe(ref maximumX, place)), Vector256.LoadUnsafe(ref minimumX, place));
                var awayZ = z - Vector256.Max(Vector256.Min(z, Vector256.LoadUnsafe(ref maximumZ, place)), Vector256.LoadUnsafe(ref minimumZ, place));
                near |= (ulong)Vector256.LessThanOrEqual(awayX * awayX + awayZ * awayZ, farthest).ExtractMostSignificantBits() << (int)place;
            }

            return near;
        }
    }

    private sealed class Lookout
    {
        public readonly List<Sighting> Sightings = new(1024);
        public readonly List<int> Ends = new(ScansPerBatch);
        private readonly List<EntityId> _ordered = new(512);

        public int Inspected { get; private set; }

        public void Clear()
        {
            Sightings.Clear();
            Ends.Clear();
            Inspected = 0;
        }

        /// <summary>
        /// The order of the entities, starting at another place each time. Traces are limited, so it decides who is
        /// found first. Friends count as places in it.
        /// </summary>
        public void Look(EntityRegistry entities, Surroundings? surroundings, SensorTargets targets, List<EntityId> bridges,
            in SensorScan scan, ulong rotation)
        {
            SensorScan looking = scan;
            Sight sight = scan.Sight;
            if (surroundings is null)
            {
                // Match indexed admission order without retaining entity identities across
                // scans. The temporary set is bounded by the current in-range population.
                _ordered.Clear();
                foreach (EntityId candidate in entities.Query<IntelligenceSignature, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
                    if (IsInRange(candidate)) _ordered.Add(candidate);
                Inspected += _ordered.Count;
                int offset = _ordered.Count == 0 ? 0 : (int)(rotation % (ulong)_ordered.Count);
                Add(offset, _ordered.Count);
                Add(0, offset);
                return;
            }

            int words = surroundings.Words, total = 0;
            Span<ulong> near = words <= 256 ? stackalloc ulong[words] : new ulong[words];
            for (int word = 0; word < words; word++)
            {
                near[word] = surroundings.InRange(word, sight.From, sight.FarthestMeters);
                total += BitOperations.PopCount(near[word]);
            }

            Inspected += total;
            int places = total + bridges.Count;
            int first = places == 0 ? 0 : (int)(rotation % (ulong)places), firstBridge = Math.Max(0, first - total);
            int split = Order(surroundings, near, scan.Faction, first);
            AddBridges(firstBridge, first < total ? 0 : bridges.Count);
            Add(split, _ordered.Count);
            if (first < total) AddBridges(0, bridges.Count);
            Add(0, split);
            AddBridges(0, firstBridge);

            void AddBridges(int from, int to)
            {
                for (int number = from; number < to; number++)
                {
                    if (!IsInRange(bridges[number])) continue;
                    Inspected++;
                    AddIfSeen(bridges[number]);
                }
            }

            void Add(int from, int to)
            {
                for (int number = from; number < to; number++) AddIfSeen(_ordered[number]);
            }

            void AddIfSeen(EntityId candidate)
            {
                if (candidate != looking.Sensor && targets.IsSeenBy(looking.Faction, candidate, sight, looking.IsVisual, out Vector3 position))
                    Sightings.Add(new(candidate, position));
            }

            bool IsInRange(EntityId candidate) =>
                (entities.GetComponent<WorldTransform>(candidate).Position - sight.From).LengthSquared() <= sight.FarthestMeters * sight.FarthestMeters;
        }

        /// <summary>Notes the enemies in range in order, and returns how many of them come before a place among all in range.</summary>
        private int Order(Surroundings surroundings, ReadOnlySpan<ulong> near, FactionId faction, int place)
        {
            ReadOnlySpan<ulong> enemies = surroundings.EnemiesOf(faction);
            _ordered.Clear();
            int before = 0, rank = 0;
            for (int word = 0; word < near.Length; word++)
            {
                ulong found = near[word] & enemies[word];
                int count = BitOperations.PopCount(near[word]);
                if (rank + count <= place) before += BitOperations.PopCount(found);
                else if (rank < place)
                {
                    ulong rest = near[word];
                    for (int skip = place - rank; skip > 0; skip--) rest &= rest - 1;
                    before += BitOperations.PopCount(found & ((rest & (~rest + 1)) - 1));
                }

                rank += count;
                for (; found != 0; found &= found - 1) _ordered.Add(surroundings[word * 64 + BitOperations.TrailingZeroCount(found)]);
            }

            return before;
        }
    }
}
