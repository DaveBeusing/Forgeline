using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using ForgeLine.Assets;

namespace ForgeLine.Presentation;

/// <summary>
/// Stores equal vertices of related meshes only once. The states of a building or a conveyor differ in a few lamps and
/// signs, so their meshes can read the same vertex buffer, each with indices of its own.
/// </summary>
internal sealed class MeshVertexPools
{
    internal readonly record struct Mesh(int Pool, uint[] Indices);

    private readonly record struct Place(int Pool, uint Index);

    private readonly List<List<RuntimeMeshVertex>> _pools = [];
    // One place for each vertex. A second pool with the same vertex keeps its copy to itself.
    private Dictionary<RuntimeMeshVertex, Place> _places = new(ByContent.Instance);
    private readonly Dictionary<AssetId, Mesh> _meshes = [];
    private bool _frozen;
    internal bool Frozen => _frozen;
    internal void Freeze()
    {
        if (_frozen) return;
        _frozen = true;
        // No further Add/Related lookup is possible. Keep only the published vertices and remapped indices.
        // Drop the construction table in constant time rather than clearing hundreds of MB in one preparation step.
        _places = new(ByContent.Instance);
        _pools.TrimExcess();
    }

    internal int Count => _pools.Count;
    internal bool TryGet(AssetId id, out Mesh mesh) => _meshes.TryGetValue(id, out mesh);
    internal ReadOnlySpan<RuntimeMeshVertex> Vertices(int pool) => CollectionsMarshal.AsSpan(_pools[pool]);

    /// <summary>Puts a mesh into the pool that already has at least half of its vertices, or into a new one.</summary>
    internal void Add(AssetId id, RuntimeMeshData mesh)
    {
        if (_frozen) throw new InvalidOperationException("Completed vertex pools cannot be extended after publication.");
        int pool = Related(mesh.Vertices);
        if (pool < 0) { pool = _pools.Count; _pools.Add([]); }
        List<RuntimeMeshVertex> vertices = _pools[pool];
        var moved = new uint[mesh.Vertices.Count];
        var own = new Dictionary<RuntimeMeshVertex, uint>(ByContent.Instance);
        for (int i = 0; i < moved.Length; i++)
        {
            RuntimeMeshVertex vertex = mesh.Vertices[i];
            if (_places.TryGetValue(vertex, out Place place) && place.Pool == pool) { moved[i] = place.Index; continue; }
            if (own.TryGetValue(vertex, out uint index)) { moved[i] = index; continue; }
            moved[i] = (uint)vertices.Count;
            vertices.Add(vertex);
            if (!_places.TryAdd(vertex, new(pool, moved[i]))) own.Add(vertex, moved[i]);
        }
        var indices = new uint[mesh.Indices.Count];
        for (int i = 0; i < indices.Length; i++) indices[i] = moved[mesh.Indices[i]];
        _meshes.Add(id, new(pool, indices));
    }

    /// <summary>
    /// With streaming, a shared buffer stays as long as the match, no matter how few of its meshes are in view. Pools that save
    /// less than half are taken apart again if a coarser model can replace one of their meshes. Those can then leave completely.
    /// </summary>
    internal void Separate(Func<AssetId, bool> replaceable, Func<AssetId, int> verticesOf)
    {
        if (_frozen) throw new InvalidOperationException("Completed vertex pools cannot change after publication.");
        foreach (var pool in _meshes.Keys.GroupBy(id => _meshes[id].Pool).ToArray())
        {
            if (!pool.Any(replaceable) || pool.Sum(id => (long)verticesOf(id)) >= 2L * _pools[pool.Key].Count) continue;
            foreach (AssetId id in pool) _meshes.Remove(id);
            _pools[pool.Key] = [];
        }
    }

    internal void Clear()
    {
        _frozen = false;
        _pools.Clear();
        _pools.TrimExcess();
        _places = new(ByContent.Instance);
        _meshes.Clear();
        _meshes.TrimExcess();
    }

    // Every fourth vertex is enough to tell.
    private int Related(IReadOnlyList<RuntimeMeshVertex> vertices)
    {
        const int step = 4;
        var votes = new Dictionary<int, int>();
        for (int i = 0; i < vertices.Count; i += step)
            if (_places.TryGetValue(vertices[i], out Place place)) votes[place.Pool] = votes.GetValueOrDefault(place.Pool) + 1;
        int best = -1, most = 0;
        foreach ((int pool, int count) in votes)
            if (count > most || count == most && pool < best) (best, most) = (pool, count);
        return most * step * 2 >= vertices.Count ? best : -1;
    }

    /// <summary>Compares the bytes, so that no value changes, not even the sign of a zero.</summary>
    private sealed class ByContent : IEqualityComparer<RuntimeMeshVertex>
    {
        internal static readonly ByContent Instance = new();

        public bool Equals(RuntimeMeshVertex x, RuntimeMeshVertex y) => Bytes(x).SequenceEqual(Bytes(y));

        public int GetHashCode([DisallowNull] RuntimeMeshVertex vertex)
        {
            var hash = new HashCode();
            foreach (ulong part in MemoryMarshal.Cast<byte, ulong>(Bytes(vertex))) hash.Add(part);
            return hash.ToHashCode();
        }

        private static ReadOnlySpan<byte> Bytes(in RuntimeMeshVertex vertex) =>
            MemoryMarshal.AsBytes(new ReadOnlySpan<RuntimeMeshVertex>(in vertex));
    }
}
