using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// The scenery that a match has changed. Plants, rocks and crops below buildings and roads are gone, and so is what grew in a
/// crater. What vehicles and shells have broken lies on the ground or has become something else.
/// It only follows what the player has been shown, stays for the whole match and never affects the simulation.
/// </summary>
internal sealed class SceneryRemovals
{
    private const string ArchAsset = SettlementCatalog.AssetPrefix + PlaceRailways.ArchModel;
    private const float ArchMeters = 4, MarginMeters = .4f, CraterShare = .6f, ChunkMeters = 256;

    private readonly Dictionary<EntityId, RenderTransform> _known = [];
    private readonly HashSet<EntityId> _fallen = [];
    private readonly Dictionary<(int, int), GroundMarkChunk> _marks = [];
    private readonly Dictionary<(int X, int Z), int> _chunks = [];
    private readonly List<(int Chunk, int Item)> _gone = [];
    // One bit for every item, for the chunks that have lost something.
    private ulong[]?[] _removed = [];
    private SceneryBuckets?[] _buckets = [];
    private ChunkDecorationSnapshot? _scenery;
    private PresentationSnapshot? _snapshot;
    private SimulationSessionId _session;
    // What is broken, and what of it is falling right now.
    private readonly Dictionary<(int Chunk, int Item), SceneryRest> _rests = [];
    private readonly List<(int Chunk, int Item)> _broken = [];
    private readonly List<Fall> _falls = [];
    private readonly Dictionary<ChunkCoordinate, SceneryBreakChunk> _breaks = [];
    private readonly Dictionary<(ChunkCoordinate, int), ulong> _witnessed = [];
    private readonly List<int> _cells = [];
    private SceneryBreakSnapshot? _breakSnapshot;
    private FactionId _faction;
    private ulong _firstTick, _shadowTick;
    private bool _shadowsOld;

    /// <summary>More things than this never fall at the same time. The others lie there at once.</summary>
    internal const int MaximumFalls = 512;
    // The longest thing that is laid along the ground, and how often the kept shadows follow what has fallen.
    private const float ReachMeters = 5;
    private const ulong ShadowTicks = 10;

    private readonly record struct Fall(int Chunk, int Item, ulong Start, float Seconds, float Angle, bool Down);

    /// <summary>Another object whenever something has gone, and for every new match.</summary>
    internal object State { get; private set; } = new();
    /// <summary>Another object whenever kept shadows are out of date. Things that fall one after the other share one change.</summary>
    internal object ShadowState { get; private set; } = new();
    /// <summary>Every item that has broken or changed again, the latest at the end.</summary>
    internal IReadOnlyList<(int Chunk, int Item)> Broken => _broken;
    internal int FallCount => _falls.Count;
    internal (int Chunk, int Item) Falling(int number) => (_falls[number].Chunk, _falls[number].Item);
    /// <summary>Another object for every new match and every other map.</summary>
    internal object Match { get; private set; } = new();
    /// <summary>Everything that has gone in this match, the latest at the end.</summary>
    internal IReadOnlyList<(int Chunk, int Item)> Gone => _gone;

    internal bool Contains(int chunk, int item) => _removed[chunk] is { } bits && (bits[item >> 6] >> item & 1) != 0;

    internal SceneryRest RestOf(int chunk, int item) => _rests.GetValueOrDefault((chunk, item));

    internal void Observe(PresentationSnapshot snapshot, ChunkDecorationSnapshot scenery)
    {
        if (ReferenceEquals(snapshot, _snapshot) && ReferenceEquals(scenery, _scenery)) return;
        SceneryBreakSnapshot breaks = snapshot.SceneryBreaks ?? SceneryBreakSnapshot.Empty;
        if (!ReferenceEquals(scenery, _scenery) || snapshot.SessionId != _session || breaks.Faction != _faction || breaks.Revision < (_breakSnapshot?.Revision ?? 0))
        {
            Restart(scenery, snapshot.SessionId);
            _faction = breaks.Faction; _firstTick = snapshot.Tick.Value;
        }
        _snapshot = snapshot;
        int before = _gone.Count, broken = _broken.Count;
        foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
        {
            // An arch stands across two sections of a bridge and falls with the first of them. A repaired deck has none.
            if (instance.InfrastructureFeature is { Kind: InfrastructurePresentationKind.RoadBridge, State: InfrastructurePresentationState.Disabled } && _fallen.Add(instance.Entity))
                Remove(GroundCoverTraces.Footprint(instance.Transform, ArchMeters), static species => species.AssetId == ArchAsset);
            if (!GroundCoverTraces.IsBare(instance) || _known.TryGetValue(instance.Entity, out RenderTransform known) && known == instance.Transform) continue;
            _known[instance.Entity] = instance.Transform;
            Remove(GroundCoverTraces.Footprint(instance.Transform, MarginMeters), static species => Goes(species, crater: false));
        }
        foreach (GroundMarkChunk chunk in snapshot.GroundMarks.Chunks)
        {
            if (_marks.TryGetValue((chunk.X, chunk.Z), out GroundMarkChunk? seen) && ReferenceEquals(seen, chunk)) continue;
            _marks[(chunk.X, chunk.Z)] = chunk;
            foreach (ref readonly GroundMark mark in chunk.Marks)
                for (int bowl = mark.Kind != GroundMarkKind.Crater ? -1 : mark.IsDouble ? 1 : 0; bowl >= 0; bowl--)
                    Remove(new(mark.Bowl(bowl), mark.RadiusMeters * CraterShare, mark.RadiusMeters * CraterShare, 0), static species => Goes(species, crater: true), round: true);
        }
        if (!ReferenceEquals(breaks, _breakSnapshot)) Break(breaks, snapshot);
        if (_gone.Count != before) { State = new(); ShadowState = new(); }
        else if (_broken.Count != broken) State = new();
        _shadowsOld |= _broken.Count != broken;
        if (!_shadowsOld || snapshot.Tick.Value < _shadowTick + ShadowTicks && snapshot.Tick.Value >= _shadowTick) return;
        // One more change follows after the last fall.
        _shadowsOld = _falls.Count > 0; _shadowTick = snapshot.Tick.Value; ShadowState = new();
    }

    /// <summary>Moves everything that is falling to this moment between two ticks.</summary>
    /// <returns>True if something has moved.</returns>
    internal bool Advance(double tick, double secondsPerTick)
    {
        bool moved = false;
        for (int i = _falls.Count; i-- > 0;)
        {
            Fall fall = _falls[i];
            float share = Math.Clamp((float)((tick - fall.Start) * secondsPerTick / fall.Seconds), 0, 1);
            SceneryRest rest = _rests[(fall.Chunk, fall.Item)];
            // Starts slowly and gets faster, like a real fall.
            var next = rest with { EarlierTilt = rest.Tilt, Tilt = SceneryRest.Pack(fall.Angle * share * share) };
            moved |= next != rest;
            _rests[(fall.Chunk, fall.Item)] = next;
            // The last step tells the graphics card that it lies still.
            if (fall.Down) { _falls.RemoveAt(i); _broken.Add((fall.Chunk, fall.Item)); }
            else if (share >= 1) _falls[i] = fall with { Down = true };
        }
        if (moved) State = new();
        return moved;
    }

    private void Break(SceneryBreakSnapshot breaks, PresentationSnapshot snapshot)
    {
        _breakSnapshot = breaks;
        Func<Vector2, SceneryBreakPlace> at = breaks.At;
        _witnessed.Clear();
        foreach (WitnessedSceneryBreak seen in breaks.Witnessed)
            if (seen.Tick > _firstTick) _witnessed[(seen.Chunk, seen.Cell)] = seen.Tick;
        foreach (SceneryBreakChunk chunk in breaks.Chunks)
        {
            SceneryBreakChunk? known = _breaks.GetValueOrDefault(chunk.Coordinate);
            if (ReferenceEquals(known, chunk)) continue;
            _breaks[chunk.Coordinate] = chunk;
            _cells.Clear();
            chunk.AddNew(known, _cells);
            foreach (int cell in _cells)
            {
                Vector2 middle = SceneryBreakChunk.Middle(chunk.Coordinate, cell);
                BreakAround(middle, at, _witnessed.TryGetValue((chunk.Coordinate, cell), out ulong tick) ? tick : null);
            }
        }
    }

    private void BreakAround(Vector2 middle, Func<Vector2, SceneryBreakPlace> at, ulong? seen)
    {
        const float reach = SceneryBreakChunk.CellMeters / 2 + ReachMeters;
        Vector2 lowest = middle - new Vector2(reach), highest = middle + new Vector2(reach);
        for (int z = Chunk(lowest.Y); z <= Chunk(highest.Y); z++)
            for (int x = Chunk(lowest.X); x <= Chunk(highest.X); x++)
            {
                if (!_chunks.TryGetValue((x, z), out int number)) continue;
                ChunkDecorationChunk chunk = _scenery!.Chunks[number];
                Vector2 origin = new(x * ChunkMeters, z * ChunkMeters);
                foreach (int item in (_buckets[number] ??= new(chunk.Instances)).Near(lowest - origin, highest - origin))
                {
                    ref readonly var instance = ref chunk.Instances[item];
                    Vector2 place = origin + new Vector2(instance.LocalXMillimeters, instance.LocalZMillimeters) / 1000;
                    if (MathF.Abs(place.X - middle.X) > reach || MathF.Abs(place.Y - middle.Y) > reach) continue;
                    Break(number, item, place, at, seen);
                }
            }
    }

    private void Break(int number, int item, Vector2 place, Func<Vector2, SceneryBreakPlace> at, ulong? seen)
    {
        ChunkDecorationChunk chunk = _scenery!.Chunks[number];
        ref readonly var instance = ref chunk.Instances[item];
        World.ScatterSpecies species = chunk.Species[instance.SpeciesIndex];
        SceneryFate fate;
        byte direction;
        if (SettlementDecoration.ModelOf(species.AssetId) is { } model)
        {
            var thing = new SettlementObject(model, (int)(chunk.Coordinate.X * 256_000L + instance.LocalXMillimeters), instance.HeightMillimeters,
                (int)(chunk.Coordinate.Z * 256_000L + instance.LocalZMillimeters), instance.YawCentidegrees, instance.ScalePermille, instance.TintUnorm8);
            if (!SceneryFates.CanBreak(thing)) return;
            (fate, direction) = SceneryFates.Of(thing, at);
        }
        else
        {
            if (species.Classification is not (World.ScatterClassification.Tree or World.ScatterClassification.Shrub)) return;
            SceneryBreakPlace hit = at(place);
            if (hit.Breaks == 0) return;
            direction = hit.Direction;
            fate = species.Classification == World.ScatterClassification.Shrub ? SceneryFates.OfShrub(hit.Breaks)
                : SceneryFates.OfTree(hit.Breaks, Describe().Transform.Scale.Y, (instance.StableId & 1) == 0);
        }
        SceneryRest old = RestOf(number, item);
        if (fate == SceneryFate.Stands || fate == old.Fate) return;
        if (fate == SceneryFate.Gone)
        {
            if (Contains(number, item)) return;
            ulong[] bits = _removed[number] ??= new ulong[(chunk.Instances.Length + 63) / 64];
            bits[item >> 6] |= 1UL << item;
            _gone.Add((number, item));
            return;
        }
        for (int i = _falls.Count; i-- > 0;) if (_falls[i].Chunk == number && _falls[i].Item == item) _falls.RemoveAt(i);
        float angle = 0;
        if (fate is SceneryFate.Fallen or SceneryFate.Trunk)
        {
            RenderInstance standing = Describe();
            float height = SceneryRuins.Replace(standing, fate, instance.ScalePermille / 1000f).Transform.Scale.Y;
            angle = RestAngle(standing.Transform.Position, new SceneryBreakPlace(default, direction).Toward, height);
            // Something that lay before does not stand up to fall again.
            if (old.Fate == SceneryFate.Stands && seen is { } tick && _falls.Count < MaximumFalls)
                _falls.Add(new(number, item, tick, .3f + .25f * MathF.Sqrt(height), angle, Down: false));
        }
        bool falls = _falls.Count > 0 && _falls[^1].Chunk == number && _falls[^1].Item == item;
        ushort tilt = falls ? (ushort)0 : SceneryRest.Pack(angle);
        _rests[(number, item)] = new(fate, direction, tilt, tilt);
        _broken.Add((number, item));

        RenderInstance Describe() => ChunkDecorationResidency.Describe(_scenery!.Chunks[number], _scenery.Chunks[number].Instances[item], 0, _scenery.Season);
    }

    // Lies along the ground where it falls, not along a level plane.
    private float RestAngle(Vector3 foot, Vector2 toward, float height)
    {
        float length = MathF.Max(height * .7f, .5f), slope = 0;
        if (_scenery!.Ground is { } ground && ground.TrySampleHeight(foot.X, foot.Z, out float here) &&
            ground.TrySampleHeight(foot.X + toward.X * length, foot.Z + toward.Y * length, out float there)) slope = MathF.Atan2(there - here, length);
        return Math.Clamp(1.52f - slope, 1, SceneryRest.MostTilt);
    }

    private static int Chunk(float meters) => (int)MathF.Floor(meters / ChunkMeters);

    private void Restart(ChunkDecorationSnapshot scenery, SimulationSessionId session)
    {
        _known.Clear(); _fallen.Clear(); _marks.Clear(); _chunks.Clear(); _gone.Clear();
        _rests.Clear(); _broken.Clear(); _falls.Clear(); _breaks.Clear(); _breakSnapshot = null; _shadowsOld = false; _shadowTick = 0; ShadowState = new();
        _scenery = scenery; _session = session; State = new(); Match = new();
        _removed = new ulong[scenery.Chunks.Length][]; _buckets = new SceneryBuckets[scenery.Chunks.Length];
        for (int i = 0; i < scenery.Chunks.Length; i++) _chunks.Add((scenery.Chunks[i].Coordinate.X, scenery.Chunks[i].Coordinate.Z), i);
    }

    /// <summary>A crater leaves trees and rocks standing.</summary>
    private void Remove(in GroundFootprint footprint, Func<World.ScatterSpecies, bool> goes, bool round = false)
    {
        Vector2 lowest = footprint.Center - footprint.Extent, highest = footprint.Center + footprint.Extent;
        // Reaches beyond the numbers of any map only come from broken input.
        if (!(lowest.X > -1e6f && lowest.Y > -1e6f && highest.X < 1e6f && highest.Y < 1e6f)) return;
        for (int z = Chunk(lowest.Y); z <= Chunk(highest.Y); z++)
            for (int x = Chunk(lowest.X); x <= Chunk(highest.X); x++)
            {
                if (!_chunks.TryGetValue((x, z), out int number)) continue;
                ChunkDecorationChunk chunk = _scenery!.Chunks[number];
                Vector2 origin = new(x * ChunkMeters, z * ChunkMeters);
                SceneryBuckets buckets = _buckets[number] ??= new(chunk.Instances);
                foreach (int item in buckets.Near(lowest - origin, highest - origin))
                {
                    ref readonly var instance = ref chunk.Instances[item];
                    Vector2 place = origin + new Vector2(instance.LocalXMillimeters, instance.LocalZMillimeters) / 1000;
                    if (round ? Vector2.DistanceSquared(place, footprint.Center) > footprint.HalfWidth * footprint.HalfWidth : !footprint.Contains(place)) continue;
                    if (!goes(chunk.Species[instance.SpeciesIndex])) continue;
                    ulong[] bits = _removed[number] ??= new ulong[(chunk.Instances.Length + 63) / 64];
                    if ((bits[item >> 6] >> item & 1) != 0) continue;
                    bits[item >> 6] |= 1UL << item;
                    _gone.Add((number, item));
                }
            }
    }

    // Houses, cars and fences of a settlement belong to the map and stay.
    private static bool Goes(World.ScatterSpecies species, bool crater) => species.Classification switch
    {
        World.ScatterClassification.Grass or World.ScatterClassification.Shrub => true,
        World.ScatterClassification.Tree => !crater,
        _ => SettlementDecoration.IsCrop(species.AssetId) || !crater && !species.AssetId.StartsWith(SettlementCatalog.AssetPrefix, StringComparison.Ordinal)
    };

    /// <summary>Finds the items of a chunk near a place without asking all of them.</summary>
    private sealed class SceneryBuckets
    {
        private const int Side = 16, CellMillimeters = 256_000 / Side;
        private readonly int[] _starts = new int[Side * Side + 1], _items;

        internal SceneryBuckets(World.ScatterInstance[] instances)
        {
            _items = new int[instances.Length];
            foreach (ref readonly var item in instances.AsSpan()) _starts[Cell(item) + 1]++;
            for (int cell = 0; cell < Side * Side; cell++) _starts[cell + 1] += _starts[cell];
            int[] next = _starts[..^1];
            for (int i = 0; i < instances.Length; i++) _items[next[Cell(instances[i])]++] = i;
        }

        private static int Cell(in World.ScatterInstance item) => Step(item.LocalZMillimeters) * Side + Step(item.LocalXMillimeters);
        private static int Step(float millimeters) => Math.Clamp((int)MathF.Floor(millimeters / CellMillimeters), 0, Side - 1);

        internal IEnumerable<int> Near(Vector2 lowest, Vector2 highest)
        {
            for (int z = Step(lowest.Y * 1000); z <= Step(highest.Y * 1000); z++)
                for (int x = Step(lowest.X * 1000); x <= Step(highest.X * 1000); x++)
                    for (int i = _starts[z * Side + x]; i < _starts[z * Side + x + 1]; i++) yield return _items[i];
        }
    }
}
