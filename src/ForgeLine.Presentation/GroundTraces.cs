using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Wheels, tracks and boots that press the snow down to the dark ground, and the trodden ground around buildings. They come
/// only from what the player has been shown, fade within minutes and never affect the simulation.
/// </summary>
internal sealed class GroundTraces : IDisposable
{
    /// <summary>One texture for each chunk that somebody crossed. When all are in use, the longest untouched one makes room.</summary>
    internal const int MaximumTiles = 48;
    internal const int Texels = 512, Mips = 5;
    internal const float ChunkMeters = GroundMarkField.ChunkSizeMeters;
    /// <summary>Full traces are gone after this time.</summary>
    internal const float FadeSeconds = 420;
    private const float StepMeters = .7f, LongestStepMeters = 14, TrackShare = .37f, TrackHalfWidth = .34f, YardMeters = 1.6f;
    private const byte TrackDepth = 235, BootDepth = 150, YardDepth = 190;
    // A new texture takes about a millisecond, so only every sixth picture gets one.
    private const int PicturesPerUpload = 6;

    internal sealed class Tile
    {
        internal readonly byte[] Depth = new byte[Texels * Texels];
        internal IGraphicsTexture? Texture;
        internal bool Changed;
        internal double Touched, Faded;
    }

    private readonly TerrainWorld _terrain;
    private readonly TerrainPresentationProfile _profile;
    private readonly IGraphicsDevice _graphics;
    private readonly Dictionary<(int X, int Z), Tile> _tiles = [];
    private readonly Dictionary<EntityId, RenderTransform> _known = [];
    private PresentationSnapshot? _snapshot;
    private double _seconds;
    private int _pictures;

    internal GroundTraces(IGraphicsDevice graphics, TerrainWorld terrain, TerrainPresentationProfile profile) =>
        (_graphics, _terrain, _profile) = (graphics, terrain, profile);

    internal int TileCount => _tiles.Count;
    internal long Uploads { get; private set; }

    /// <summary>The texture of a chunk, or null for ground that nobody crossed.</summary>
    internal IGraphicsTexture? Find(int x, int z) => _tiles.GetValueOrDefault((x, z))?.Texture;

    /// <summary>How deep the snow is pressed down at a place, from 0 to 1.</summary>
    internal float DepthAt(Vector2 place)
    {
        (int X, int Z, int Left, int Top) at = Texel(place);
        return _tiles.TryGetValue((at.X, at.Z), out Tile? tile) ? tile.Depth[at.Top * Texels + at.Left] / 255f : 0;
    }

    internal void Observe(PresentationSnapshot snapshot)
    {
        if (ReferenceEquals(snapshot, _snapshot)) return;
        if (_snapshot is not null && _snapshot.SessionId != snapshot.SessionId) Clear();
        _snapshot = snapshot;
        // The time of the match, so that traces do not fade while it is paused.
        _seconds = snapshot.Tick.Value * snapshot.TickDuration.TotalSeconds;
        foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
        {
            bool unit = instance.UnitFeature is { IsSpecified: true, IsWreck: false, IsAirborne: false }, yard = !unit && GroundCoverTraces.IsBare(instance);
            if (!unit && !yard) continue;
            RenderTransform now = instance.Transform;
            bool seen = _known.TryGetValue(instance.Entity, out RenderTransform before);
            if (yard)
            {
                if (seen && before == now) continue;
                _known[instance.Entity] = now;
                Stamp(GroundCoverTraces.Footprint(now, YardMeters), YardDepth, uneven: true);
                continue;
            }
            Vector2 way = new(now.Position.X - before.Position.X, now.Position.Z - before.Position.Z);
            float length = way.Length();
            if (seen && length < StepMeters) continue;
            _known[instance.Entity] = now;
            // A unit that comes into sight again did not walk through the fog in a straight line.
            if (seen && length <= LongestStepMeters) Follow(instance, before, now, length);
        }
    }

    /// <summary>Lets old traces fade and gives the graphics card one changed texture at a time.</summary>
    /// <param name="all">For pictures that have to be complete.</param>
    internal void Prepare(bool all = false)
    {
        if (!all && _pictures++ % PicturesPerUpload != 0) return;
        Tile? next = null;
        bool faded = false;
        foreach (Tile tile in _tiles.Values)
        {
            int steps = (int)((_seconds - tile.Faded) * (255 / FadeSeconds));
            // One texture at a time, so that a long match never stops for all of them at once.
            if (steps >= 6 && (all || !faded))
            {
                faded = true;
                foreach (ref byte depth in tile.Depth.AsSpan()) depth = (byte)Math.Max(0, depth - steps);
                tile.Faded += steps * (FadeSeconds / 255);
                tile.Changed = true;
            }
            if (!tile.Changed) continue;
            if (all) Upload(tile);
            else if (next is null || tile.Touched > next.Touched) next = tile;
        }
        if (next is not null) Upload(next);
    }

    private void Follow(in InstanceCore instance, in RenderTransform before, in RenderTransform now, float length)
    {
        Vector3 ahead = Vector3.Transform(Vector3.UnitZ, now.Rotation), right = Vector3.Transform(Vector3.UnitX, now.Rotation);
        Vector2 middle = new((now.Position.X + before.Position.X) / 2, (now.Position.Z + before.Position.Z) / 2);
        Vector2 way = new(now.Position.X - before.Position.X, now.Position.Z - before.Position.Z);
        float turn = MathF.Atan2(way.X, way.Y);
        if (!GroundCoverTraces.IsVehicle(instance))
        {
            Stamp(new(middle, 1.7f, length / 2 + .3f, turn), BootDepth, uneven: true);
            return;
        }
        float side = MathF.Abs(now.Scale.X) * TrackShare;
        // Tracks end under the vehicle and not in front of it.
        Vector2 back = new Vector2(ahead.X, ahead.Z) * (MathF.Abs(now.Scale.Z) * .3f), across = new(right.X * side, right.Z * side);
        Stamp(new(middle - back + across, TrackHalfWidth, length / 2 + .3f, turn), TrackDepth);
        Stamp(new(middle - back - across, TrackHalfWidth, length / 2 + .3f, turn), TrackDepth);
    }

    /// <param name="uneven">Boots leave single steps instead of an even band.</param>
    private void Stamp(in GroundFootprint footprint, byte depth, bool uneven = false)
    {
        float soft = Softness(footprint.Center);
        if (soft < .1f) return;
        const float size = ChunkMeters / Texels;
        Vector2 extent = footprint.Extent + new Vector2(size);
        (Vector2 from, Vector2 to) = (footprint.Center - extent, footprint.Center + extent);
        for (float z = (MathF.Floor(from.Y / size) + .5f) * size; z <= to.Y; z += size)
        for (float x = (MathF.Floor(from.X / size) + .5f) * size; x <= to.X; x += size)
        {
            float cover = Cover(footprint, new(x, z), size);
            if (cover <= 0) continue;
            if (uneven) cover *= .35f + .65f * Noise((int)MathF.Floor(x / size), (int)MathF.Floor(z / size));
            var (chunkX, chunkZ, left, top) = Texel(new(x, z));
            if (TileAt(chunkX, chunkZ) is not { } tile) continue;
            ref byte old = ref tile.Depth[top * Texels + left];
            byte value = (byte)(depth * soft * cover);
            if (value <= old) continue;
            old = value; tile.Changed = true; tile.Touched = _seconds;
        }
    }

    // Four samples keep narrow tracks even in every direction.
    private static float Cover(in GroundFootprint footprint, Vector2 center, float size)
    {
        int inside = 0;
        for (int i = 0; i < 4; i++)
            if (footprint.Contains(center + new Vector2((i & 1) - .5f, (i >> 1) - .5f) * (size * .5f))) inside++;
        return inside / 4f;
    }

    // Stone, gravel and paved ground keep their shape. The river takes no traces at all.
    private float Softness(Vector2 place)
    {
        if (!_terrain.TrySampleHeight(place.X, place.Y, out float height)) return 0;
        Span<float> weights = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
        _profile.CalculateMaterialWeights(new(place.X, height, place.Y), Vector3.UnitY, weights);
        return weights[(int)TerrainMaterialSlot.GrassGround] + weights[(int)TerrainMaterialSlot.Dirt] + weights[(int)TerrainMaterialSlot.Mud] * .6f;
    }

    private static float Noise(int x, int z)
    {
        uint h = (uint)x * 0x8da6b343u ^ (uint)z * 0xd8163841u;
        h = (h ^ (h >> 15)) * 0x2c1b3c6du;
        return ((h ^ (h >> 12)) & 0xffff) / 65535f;
    }

    private static (int X, int Z, int Left, int Top) Texel(Vector2 place)
    {
        int x = (int)MathF.Floor(place.X / ChunkMeters), z = (int)MathF.Floor(place.Y / ChunkMeters);
        const float texels = Texels / ChunkMeters;
        return (x, z, Math.Clamp((int)((place.X - x * ChunkMeters) * texels), 0, Texels - 1),
            Math.Clamp((int)((place.Y - z * ChunkMeters) * texels), 0, Texels - 1));
    }

    private Tile? TileAt(int x, int z)
    {
        if (_tiles.TryGetValue((x, z), out Tile? tile)) return tile;
        if (!_terrain.TryGetChunk(new(x, z), out _)) return null;
        if (_tiles.Count == MaximumTiles)
        {
            (int, int) oldest = _tiles.MinBy(static entry => entry.Value.Touched).Key;
            _tiles.Remove(oldest, out Tile? gone);
            gone!.Texture?.Dispose();
        }
        _tiles.Add((x, z), tile = new() { Faded = _seconds, Touched = _seconds });
        return tile;
    }

    private void Upload(Tile tile)
    {
        var mips = new GraphicsTextureMipData[Mips];
        byte[] pixels = [.. tile.Depth];
        for (int level = 0, size = Texels; level < Mips; level++, size /= 2)
        {
            if (level > 0)
            {
                byte[] finer = pixels;
                pixels = new byte[size * size];
                for (int y = 0; y < size; y++)
                {
                    ReadOnlySpan<byte> upper = finer.AsSpan(y * 2 * size * 2, size * 2), lower = finer.AsSpan((y * 2 + 1) * size * 2, size * 2);
                    Span<byte> row = pixels.AsSpan(y * size, size);
                    for (int x = 0; x < row.Length; x++) row[x] = (byte)((upper[x * 2] + upper[x * 2 + 1] + lower[x * 2] + lower[x * 2 + 1] + 2) >> 2);
                }
            }
            mips[level] = new(size, size, size, pixels);
        }
        IGraphicsTexture texture = _graphics.CreateTexture(new(new(Texels, Texels, GraphicsTextureFormat.R8Unorm, GraphicsTextureColorSpace.Linear, Mips) { DeferUploadWait = true }, mips));
        tile.Texture?.Dispose();
        tile.Texture = texture;
        tile.Changed = false;
        Uploads++;
    }

    private void Clear()
    {
        foreach (Tile tile in _tiles.Values) tile.Texture?.Dispose();
        _tiles.Clear(); _known.Clear();
    }

    public void Dispose() => Clear();
}
