using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>
/// The scenery that a match has taken away: plants, rocks and crops below buildings and roads, and what grew in a crater.
/// It only follows what the player has been shown, stays for the whole match and never affects the simulation.
/// </summary>
internal sealed class SceneryRemovals
{
    private const float MarginMeters = .4f, CraterShare = .6f, ChunkMeters = 256;

    private readonly Dictionary<EntityId, RenderTransform> _known = [];
    private readonly Dictionary<(int, int), GroundMarkChunk> _marks = [];
    private readonly Dictionary<(int X, int Z), int> _chunks = [];
    private readonly List<(int Chunk, int Item)> _gone = [];
    // One bit for every item, for the chunks that have lost something.
    private ulong[]?[] _removed = [];
    private SceneryBuckets?[] _buckets = [];
    private ChunkDecorationSnapshot? _scenery;
    private PresentationSnapshot? _snapshot;
    private SimulationSessionId _session;

    /// <summary>Another object whenever something has gone, and for every new match.</summary>
    internal object State { get; private set; } = new();
    /// <summary>Another object for every new match and every other map.</summary>
    internal object Match { get; private set; } = new();
    /// <summary>Everything that has gone in this match, the latest at the end.</summary>
    internal IReadOnlyList<(int Chunk, int Item)> Gone => _gone;

    internal bool Contains(int chunk, int item) => _removed[chunk] is { } bits && (bits[item >> 6] >> item & 1) != 0;

    internal void Observe(PresentationSnapshot snapshot, ChunkDecorationSnapshot scenery)
    {
        if (ReferenceEquals(snapshot, _snapshot) && ReferenceEquals(scenery, _scenery)) return;
        if (!ReferenceEquals(scenery, _scenery) || snapshot.SessionId != _session) Restart(scenery, snapshot.SessionId);
        _snapshot = snapshot;
        int before = _gone.Count;
        foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
        {
            if (!GroundCoverTraces.IsBare(instance) || _known.TryGetValue(instance.Entity, out RenderTransform known) && known == instance.Transform) continue;
            _known[instance.Entity] = instance.Transform;
            Remove(GroundCoverTraces.Footprint(instance.Transform, MarginMeters), crater: false);
        }
        foreach (GroundMarkChunk chunk in snapshot.GroundMarks.Chunks)
        {
            if (_marks.TryGetValue((chunk.X, chunk.Z), out GroundMarkChunk? seen) && ReferenceEquals(seen, chunk)) continue;
            _marks[(chunk.X, chunk.Z)] = chunk;
            foreach (ref readonly GroundMark mark in chunk.Marks)
                if (mark.Kind == GroundMarkKind.Crater)
                    Remove(new(new(mark.Position.X, mark.Position.Z), mark.RadiusMeters * CraterShare, mark.RadiusMeters * CraterShare, 0), crater: true);
        }
        if (_gone.Count != before) State = new();
    }

    private void Restart(ChunkDecorationSnapshot scenery, SimulationSessionId session)
    {
        _known.Clear(); _marks.Clear(); _chunks.Clear(); _gone.Clear();
        _scenery = scenery; _session = session; State = new(); Match = new();
        _removed = new ulong[scenery.Chunks.Length][]; _buckets = new SceneryBuckets[scenery.Chunks.Length];
        for (int i = 0; i < scenery.Chunks.Length; i++) _chunks.Add((scenery.Chunks[i].Coordinate.X, scenery.Chunks[i].Coordinate.Z), i);
    }

    /// <summary>A crater leaves trees and rocks standing.</summary>
    private void Remove(in GroundFootprint footprint, bool crater)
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
                    if (crater ? Vector2.DistanceSquared(place, footprint.Center) > footprint.HalfWidth * footprint.HalfWidth : !footprint.Contains(place)) continue;
                    if (!Goes(chunk.Species[instance.SpeciesIndex], crater)) continue;
                    ulong[] bits = _removed[number] ??= new ulong[(chunk.Instances.Length + 63) / 64];
                    if ((bits[item >> 6] >> item & 1) != 0) continue;
                    bits[item >> 6] |= 1UL << item;
                    _gone.Add((number, item));
                }
            }

        static int Chunk(float meters) => (int)MathF.Floor(meters / ChunkMeters);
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
