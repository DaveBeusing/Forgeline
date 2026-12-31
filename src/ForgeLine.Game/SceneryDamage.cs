using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What has happened to the plants and small objects of a place.</summary>
[Flags]
public enum SceneryBreak : byte
{
    None = 0,
    /// <summary>A tracked vehicle has driven over them.</summary>
    Crushed = 1,
    /// <summary>A shell has exploded among them.</summary>
    Blasted = 2
}

/// <param name="Direction">Where things have fallen: sixteenths of a turn, from +X towards +Z.</param>
public readonly record struct SceneryBreakPlace(SceneryBreak Breaks, byte Direction)
{
    public Vector2 Toward => SceneryBreakChunk.TurnOf(Direction);
}

/// <summary>A break that a side has seen while it happened.</summary>
public readonly record struct WitnessedSceneryBreak(ChunkCoordinate Chunk, ushort Cell, SceneryBreak Break, ulong Tick);

/// <summary>
/// The broken places of one terrain chunk. One bit for every kind of break and every place of 3.2 m, and one direction for
/// four places together. A full chunk takes 3,200 bytes.
/// </summary>
public sealed class SceneryBreakChunk
{
    public const int CellsPerSide = 80, Cells = CellsPerSide * CellsPerSide, Directions = 16;
    public const float SizeMeters = 256, CellMeters = SizeMeters / CellsPerSide;
    internal const int Words = Cells / 64;
    private const int TurnsPerSide = CellsPerSide / 2;
    private readonly ulong[] _crushed, _blasted;
    // The lower four bits belong to vehicles, the upper ones to explosions.
    private readonly byte[] _turns;

    internal SceneryBreakChunk(ChunkCoordinate coordinate) : this(coordinate, new ulong[Words], new ulong[Words], new byte[TurnsPerSide * TurnsPerSide]) { }

    private SceneryBreakChunk(ChunkCoordinate coordinate, ulong[] crushed, ulong[] blasted, byte[] turns) =>
        (Coordinate, _crushed, _blasted, _turns) = (coordinate, crushed, blasted, turns);

    public ChunkCoordinate Coordinate { get; }
    public static int Bytes => Words * 2 * sizeof(ulong) + TurnsPerSide * TurnsPerSide;

    public SceneryBreakPlace this[int cell]
    {
        get
        {
            SceneryBreak breaks = (Has(_crushed, cell) ? SceneryBreak.Crushed : 0) | (Has(_blasted, cell) ? SceneryBreak.Blasted : 0);
            if (breaks == 0) return default;
            byte turn = _turns[TurnOfCell(cell)];
            // An explosion decides about what it has hit, whatever a vehicle has done there.
            return new(breaks, (byte)((breaks & SceneryBreak.Blasted) != 0 ? turn >> 4 : turn & 15));
        }
    }

    internal static Vector2 TurnOf(int direction)
    {
        (float sine, float cosine) = MathF.SinCos(direction * (MathF.Tau / Directions));
        return new(cosine, sine);
    }

    internal static byte DirectionOf(Vector2 toward)
    {
        if (toward == Vector2.Zero) return 0;
        // Compares lengths instead of asking for an angle, so that every computer finds the same one.
        int best = 0;
        for (int i = 1; i < Directions; i++) if (Vector2.Dot(toward, s_turns[i]) > Vector2.Dot(toward, s_turns[best])) best = i;
        return (byte)best;
    }

    private static readonly Vector2[] s_turns = [.. Enumerable.Range(0, Directions).Select(TurnOf)];

    internal ReadOnlySpan<ulong> Crushed => _crushed;
    internal ReadOnlySpan<ulong> Blasted => _blasted;
    internal byte[] CaptureTurns() => _turns;

    /// <returns>False if the place was broken in this way before.</returns>
    internal bool Break(int cell, SceneryBreak kind, byte direction)
    {
        ulong[] bits = kind == SceneryBreak.Crushed ? _crushed : _blasted;
        if (Has(bits, cell)) return false;
        // What lies already does not turn any more, so the first direction of the four places stays.
        int turn = TurnOfCell(cell), shift = kind == SceneryBreak.Crushed ? 0 : 4;
        if (!AnyAround(bits, cell)) _turns[turn] = (byte)(_turns[turn] & ~(15 << shift) | direction << shift);
        bits[cell >> 6] |= 1UL << cell;
        return true;
    }

    /// <summary>The same chunk with only those places that a side knows.</summary>
    internal SceneryBreakChunk Known(ReadOnlySpan<ulong> crushed, ReadOnlySpan<ulong> blasted) =>
        new(Coordinate, crushed.ToArray(), blasted.ToArray(), [.. _turns]);

    /// <summary>Adds the places that this chunk has more than an earlier state of it.</summary>
    public void AddNew(SceneryBreakChunk? earlier, List<int> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        for (int word = 0; word < Words; word++)
            for (ulong bits = _crushed[word] & ~(earlier?._crushed[word] ?? 0) | _blasted[word] & ~(earlier?._blasted[word] ?? 0); bits != 0; bits &= bits - 1)
                cells.Add(word * 64 + BitOperations.TrailingZeroCount(bits));
    }

    internal static bool Has(ReadOnlySpan<ulong> bits, int cell) => (bits[cell >> 6] >> cell & 1) != 0;
    private static int TurnOfCell(int cell) => cell / CellsPerSide / 2 * TurnsPerSide + cell % CellsPerSide / 2;

    private static bool AnyAround(ulong[] bits, int cell)
    {
        int x = cell % CellsPerSide & ~1, z = cell / CellsPerSide & ~1, first = z * CellsPerSide + x;
        return Has(bits, first) || Has(bits, first + 1) || Has(bits, first + CellsPerSide) || Has(bits, first + CellsPerSide + 1);
    }

    public static (ChunkCoordinate Chunk, int Cell) At(Vector2 place)
    {
        int x = (int)MathF.Floor(place.X / CellMeters), z = (int)MathF.Floor(place.Y / CellMeters);
        int chunkX = (int)Math.Floor(x / (double)CellsPerSide), chunkZ = (int)Math.Floor(z / (double)CellsPerSide);
        return (new(chunkX, chunkZ), (z - chunkZ * CellsPerSide) * CellsPerSide + x - chunkX * CellsPerSide);
    }

    public static Vector2 Middle(ChunkCoordinate chunk, int cell) => new Vector2(
        chunk.X * CellsPerSide + cell % CellsPerSide + .5f, chunk.Z * CellsPerSide + cell / CellsPerSide + .5f) * CellMeters;
}

/// <summary>What one side knows about broken plants and objects. A changed chunk is a new object, the others stay the same.</summary>
/// <param name="Witnessed">The breaks of the last seconds that this side has seen happen, the latest at the end.</param>
public sealed record SceneryBreakSnapshot(IReadOnlyList<SceneryBreakChunk> Chunks, IReadOnlyList<WitnessedSceneryBreak> Witnessed, ulong Revision)
{
    public static SceneryBreakSnapshot Empty { get; } = new([], [], 0);
    /// <summary>The side that knows this.</summary>
    public FactionId Faction { get; init; }

    public SceneryBreakPlace At(Vector2 place)
    {
        (ChunkCoordinate chunk, int cell) = SceneryBreakChunk.At(place);
        foreach (SceneryBreakChunk known in Chunks) if (known.Coordinate == chunk) return known[cell];
        return default;
    }
}

/// <summary>
/// Remembers where tracked vehicles and explosions have broken plants, fences and other small objects. It stores places and
/// not objects, because only the picture knows every wild plant. Nothing here stops or slows a unit.
/// </summary>
public sealed class SceneryDamage
{
    /// <summary>Half the width of the lane that a tracked vehicle leaves.</summary>
    public const float LaneMeters = 1.9f;
    private const float MinimumSpeed = .5f, DirectHitMeters = 3, BlastShare = .6f, MaximumHeightMeters = 8;
    private readonly SortedDictionary<ChunkCoordinate, SceneryBreakChunk> _chunks = new(Comparer<ChunkCoordinate>.Create(
        static (a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X)));
    private readonly List<(ChunkCoordinate Chunk, int Cell, SceneryBreak Break)> _latest = [];

    public int ChunkCount => _chunks.Count;
    /// <summary>What has broken in the current tick.</summary>
    internal IReadOnlyList<(ChunkCoordinate Chunk, int Cell, SceneryBreak Break)> Latest => _latest;
    internal IEnumerable<SceneryBreakChunk> Chunks => _chunks.Values;
    internal SceneryBreakChunk Get(ChunkCoordinate chunk) => _chunks[chunk];

    public SceneryBreakPlace At(Vector2 place)
    {
        (ChunkCoordinate chunk, int cell) = SceneryBreakChunk.At(place);
        return _chunks.TryGetValue(chunk, out SceneryBreakChunk? found) ? found[cell] : default;
    }

    internal void Begin() => _latest.Clear();

    internal void Cross(Vector2 place, Vector2 velocity)
    {
        if (velocity.LengthSquared() < MinimumSpeed * MinimumSpeed) return;
        Around(place, LaneMeters, SceneryBreak.Crushed, velocity);
    }

    internal void Explode(Vector2 place, float radius) => Around(place, radius, SceneryBreak.Blasted, null);

    internal void Explode(in CombatEvent impact, WeaponCatalog weapons, ArtilleryWeaponCatalog artillery, ITerrainQuery terrain)
    {
        // A burst high above the ground breaks nothing.
        if (!terrain.TrySampleHeight(impact.Position.X, impact.Position.Z, out float ground) || impact.Position.Y > ground + MaximumHeightMeters) return;
        if (artillery.TryGet(impact.Weapon, out ArtilleryWeaponDefinition? shell))
        {
            if (shell!.Damage.Amount > 0) Explode(new(impact.Position.X, impact.Position.Z), shell.AreaRadiusMeters * BlastShare);
        }
        else if (weapons.TryGet(impact.Weapon, out WeaponDefinition? weapon) && weapon!.DeliveryModel != WeaponDeliveryModel.Hitscan)
            Explode(new(impact.Position.X, impact.Position.Z), DirectHitMeters);
    }

    private void Around(Vector2 place, float radius, SceneryBreak kind, Vector2? toward)
    {
        if (!float.IsFinite(place.X) || !float.IsFinite(place.Y)) return;
        const float cell = SceneryBreakChunk.CellMeters;
        byte direction = toward is { } way ? SceneryBreakChunk.DirectionOf(way) : (byte)0;
        // The place below is always broken, the ones around it only if their middle is reached.
        for (int z = (int)MathF.Floor((place.Y - radius) / cell); z <= (int)MathF.Floor((place.Y + radius) / cell); z++)
            for (int x = (int)MathF.Floor((place.X - radius) / cell); x <= (int)MathF.Floor((place.X + radius) / cell); x++)
            {
                Vector2 away = new Vector2(x + .5f, z + .5f) * cell - place;
                if (away.LengthSquared() > radius * radius && (MathF.Abs(away.X) > cell / 2 || MathF.Abs(away.Y) > cell / 2)) continue;
                (ChunkCoordinate chunk, int number) = SceneryBreakChunk.At(place + away);
                if (!_chunks.TryGetValue(chunk, out SceneryBreakChunk? found)) _chunks.Add(chunk, found = new(chunk));
                if (found.Break(number, kind, toward is null ? SceneryBreakChunk.DirectionOf(away) : direction)) _latest.Add((chunk, number, kind));
            }
    }

    internal readonly record struct SavedChunk(int X, int Z, byte[] Crushed, byte[] Blasted, byte[] Turns);

    internal SavedChunk[] CaptureAuthoritative() => [.. _chunks.Values.Select(static chunk => new SavedChunk(chunk.Coordinate.X, chunk.Coordinate.Z,
        Bytes(chunk.Crushed), Bytes(chunk.Blasted), chunk.CaptureTurns()))];

    internal static byte[] Bytes(ReadOnlySpan<ulong> bits) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(bits).ToArray();
}

/// <summary>Lets tracked vehicles and explosions break what stands in their way.</summary>
public sealed class SceneryDamageSystem(SceneryDamage scenery, CombatRuntime combat, WeaponCatalog weapons, ArtilleryWeaponCatalog artillery, ITerrainQuery terrain) : ISimulationSystem
{
    private SimulationTick? _lastTick;
    public SimulationPhase Phase => SimulationPhase.DamageResolution;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_lastTick == context.Tick) return;
        _lastTick = context.Tick;
        scenery.Begin();
        foreach (EntityId vehicle in context.Entities.Query<NavigationAgent, GroundMovementState>(QueryIterationOrder.StableByEntityIndex))
        {
            if (context.Entities.GetComponent<NavigationAgent>(vehicle).MovementClass != NavigationMovementClass.Tracked) continue;
            Vector3 velocity = context.Entities.GetComponent<GroundMovementState>(vehicle).Velocity;
            if (velocity == Vector3.Zero) continue;
            Vector3 place = context.Entities.GetComponent<WorldTransform>(vehicle).Position;
            scenery.Cross(new(place.X, place.Z), new(velocity.X, velocity.Z));
        }
        foreach (CombatEvent item in combat.Events)
            if (item.Tick == context.Tick && item.Type == CombatEventType.Impact) scenery.Explode(item, weapons, artillery, terrain);
    }
}

/// <summary>What every side has seen of the broken places. What breaks out of sight shows only when somebody looks there.</summary>
public sealed class SceneryKnowledge : ISimulationSystem
{
    /// <summary>How long a break counts as fresh, which is enough for everything to fall down.</summary>
    public const ulong FreshTicks = 60;
    public const int MaximumFresh = 256;
    // Looks at old places again every so many ticks, and hands out a new list as often.
    private const ulong LookEvery = 8, PublishEvery = 2;
    private readonly SceneryDamage _scenery;
    private readonly FactionIntelligenceStore _intelligence;
    private readonly (FactionId Faction, State State)[] _factions;

    public SceneryKnowledge(SceneryDamage scenery, FactionIntelligenceStore intelligence, IEnumerable<FactionId> factions)
    {
        _scenery = scenery ?? throw new ArgumentNullException(nameof(scenery));
        _intelligence = intelligence ?? throw new ArgumentNullException(nameof(intelligence));
        ArgumentNullException.ThrowIfNull(factions);
        _factions = [.. factions.Distinct().OrderBy(static faction => faction.Value).Select(static faction => (faction, new State(faction)))];
    }

    public SimulationPhase Phase => SimulationPhase.SnapshotEvents;
    public bool HasKnownBreaks => _factions.Any(static faction => faction.State.Chunks.Count > 0);
    /// <summary>Bytes for all places and everything that the sides know about them.</summary>
    public long StoredBytes => _scenery.ChunkCount * (long)SceneryBreakChunk.Bytes + _factions.Sum(static faction => faction.State.Chunks.Count * (long)SceneryBreakChunk.Words * 2 * sizeof(ulong));

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ulong tick = context.Tick.Value;
        foreach ((FactionId faction, State state) in _factions)
        {
            foreach ((ChunkCoordinate chunk, int cell, SceneryBreak kind) in _scenery.Latest)
            {
                if (!Sees(faction, chunk, cell)) { state.Hidden.Add(chunk); continue; }
                state.Learn(chunk, cell, kind);
                if (state.Fresh.Count == MaximumFresh) state.Fresh.RemoveAt(0);
                state.Fresh.Add(new(chunk, (ushort)cell, kind, tick));
            }
            if (state.Hidden.Count > 0 && tick % LookEvery == 0) Look(faction, state);
            if (state.Changed.Count > 0 && tick % PublishEvery == 0) state.Publish(_scenery, tick);
        }
    }

    /// <summary>Stays the same object until something new is known.</summary>
    public SceneryBreakSnapshot Capture(FactionId faction)
    {
        foreach ((FactionId known, State state) in _factions) if (known == faction) return state.Snapshot;
        throw new ArgumentOutOfRangeException(nameof(faction));
    }

    internal readonly record struct SavedKnowledge(ulong Faction, int X, int Z, byte[] Crushed, byte[] Blasted);

    internal SavedKnowledge[] CaptureAuthoritative() => [.. _factions.SelectMany(static faction => faction.State.Chunks
        .OrderBy(static chunk => chunk.Key.Z).ThenBy(static chunk => chunk.Key.X)
        .Select(chunk => new SavedKnowledge(faction.Faction.Value, chunk.Key.X, chunk.Key.Z, SceneryDamage.Bytes(chunk.Value.Crushed), SceneryDamage.Bytes(chunk.Value.Blasted))))];

    private void Look(FactionId faction, State state)
    {
        state.Gone.Clear();
        foreach (ChunkCoordinate chunk in state.Hidden)
        {
            SceneryBreakChunk broken = _scenery.Get(chunk);
            state.Chunks.TryGetValue(chunk, out Known? known);
            bool left = false;
            foreach (SceneryBreak kind in (ReadOnlySpan<SceneryBreak>)[SceneryBreak.Crushed, SceneryBreak.Blasted])
            {
                ReadOnlySpan<ulong> all = kind == SceneryBreak.Crushed ? broken.Crushed : broken.Blasted;
                for (int word = 0; word < all.Length; word++)
                {
                    ulong unseen = all[word] & ~(known is null ? 0 : (kind == SceneryBreak.Crushed ? known.Crushed : known.Blasted)[word]);
                    for (; unseen != 0; unseen &= unseen - 1)
                    {
                        int cell = word * 64 + BitOperations.TrailingZeroCount(unseen);
                        if (Sees(faction, chunk, cell)) known = state.Learn(chunk, cell, kind); else left = true;
                    }
                }
            }
            if (!left) state.Gone.Add(chunk);
        }
        foreach (ChunkCoordinate chunk in state.Gone) state.Hidden.Remove(chunk);
    }

    private bool Sees(FactionId faction, ChunkCoordinate chunk, int cell)
    {
        Vector2 middle = SceneryBreakChunk.Middle(chunk, cell);
        return _intelligence.GetTerrainState(faction, _intelligence.WorldToCell(new(middle.X, 0, middle.Y))) == IntelligenceState.Visible;
    }

    private sealed class Known { internal readonly ulong[] Crushed = new ulong[SceneryBreakChunk.Words], Blasted = new ulong[SceneryBreakChunk.Words]; }

    private sealed class State(FactionId faction)
    {
        internal readonly Dictionary<ChunkCoordinate, Known> Chunks = [];
        /// <summary>Chunks with breaks that this side has not seen.</summary>
        internal readonly HashSet<ChunkCoordinate> Hidden = [];
        internal readonly HashSet<ChunkCoordinate> Changed = [];
        internal readonly List<ChunkCoordinate> Gone = [];
        internal readonly List<WitnessedSceneryBreak> Fresh = [];
        private readonly Dictionary<ChunkCoordinate, SceneryBreakChunk> _shown = [];
        internal SceneryBreakSnapshot Snapshot { get; private set; } = SceneryBreakSnapshot.Empty with { Faction = faction };

        internal Known Learn(ChunkCoordinate chunk, int cell, SceneryBreak kind)
        {
            if (!Chunks.TryGetValue(chunk, out Known? known)) Chunks.Add(chunk, known = new());
            (kind == SceneryBreak.Crushed ? known.Crushed : known.Blasted)[cell >> 6] |= 1UL << cell;
            Changed.Add(chunk);
            return known;
        }

        internal void Publish(SceneryDamage scenery, ulong tick)
        {
            Fresh.RemoveAll(item => item.Tick + FreshTicks < tick);
            foreach (ChunkCoordinate chunk in Changed) _shown[chunk] = scenery.Get(chunk).Known(Chunks[chunk].Crushed, Chunks[chunk].Blasted);
            Changed.Clear();
            Snapshot = Snapshot with { Chunks = [.. _shown.Values.OrderBy(static chunk => chunk.Coordinate.Z).ThenBy(static chunk => chunk.Coordinate.X)], Witnessed = [.. Fresh], Revision = Snapshot.Revision + 1 };
        }
    }
}
