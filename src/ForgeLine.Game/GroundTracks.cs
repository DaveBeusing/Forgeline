using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Game;

/// <summary>A straight piece of the two tracks of a vehicle. Twelve bytes, because a match has tens of thousands of them.</summary>
/// <param name="FromX">Where it starts, in 1/256 m from the corner of the chunk.</param>
/// <param name="AlongX">The way to its end in 1/256 m. It may end in the next chunk.</param>
/// <param name="Apart">Half the distance between the two tracks in 1/32 m.</param>
/// <param name="Wear">How often somebody drove here.</param>
/// <param name="Unit">Which vehicle came first.</param>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly record struct GroundTrack(ushort FromX, ushort FromZ, short AlongX, short AlongZ, byte Apart, byte Wear, ushort Unit)
{
    internal const float Steps = 256, SmallSteps = 32;
    public const float LongestMeters = 100;

    public Vector2 From => new(FromX / Steps, FromZ / Steps);
    public Vector2 Along => new(AlongX / Steps, AlongZ / Steps);
    public float ApartMeters => Apart / SmallSteps;
    public UnitId UnitId => new(Unit);

    /// <summary>The first pass leaves a clear track, and every further one a little more.</summary>
    public float Strength => .55f + .45f * MathF.Min(1, (Wear - 1) / 12f);

    internal static GroundTrack Create(Vector2 from, Vector2 along, float apart, UnitId unit) => new(
        (ushort)Math.Clamp((int)MathF.Round(from.X * Steps), 0, ushort.MaxValue), (ushort)Math.Clamp((int)MathF.Round(from.Y * Steps), 0, ushort.MaxValue),
        (short)MathF.Round(along.X * Steps), (short)MathF.Round(along.Y * Steps), 
        (byte)Math.Clamp((int)MathF.Round(apart * SmallSteps), 1, 255), 1, checked((ushort)unit.Value));

    /// <summary>Whether a new piece lies on this one, so that it only wears it down further.</summary>
    internal bool Covers(in GroundTrack other)
    {
        Vector2 way = Along, theirs = other.Along;
        float length = way.Length(), long2 = theirs.Length();
        if (length < .5f || MathF.Abs(Apart - other.Apart) > 10 || long2 > length * 1.5f) return false;
        way /= length;
        // Forward or backward is the same track.
        if (MathF.Abs(Vector2.Dot(way, theirs)) < long2 * .97f) return false;
        Vector2 between = other.From + theirs / 2 - From - Along / 2;
        return MathF.Abs(Vector2.Dot(between, way)) <= length / 4 && MathF.Abs(way.X * between.Y - way.Y * between.X) <= .6f;
    }
}

/// <summary>Immutable tracks of one terrain chunk, from old to new. A changed chunk is a new object.</summary>
public sealed class GroundTrackChunk
{
    private readonly GroundTrack[] _tracks;

    public GroundTrackChunk(int x, int z, GroundTrack[] tracks) => (X, Z, _tracks) = (x, z, tracks);

    public int X { get; }
    public int Z { get; }
    public ReadOnlySpan<GroundTrack> Tracks => _tracks;

    /// <summary>In a chunk that is nearly full the oldest pieces fade, so that none disappears at once.</summary>
    public float Fade(int index)
    {
        int spare = GroundTrackField.MaximumPerChunk - _tracks.Length;
        return Math.Clamp((index + 1 + spare) / (float)GroundTrackField.FadingPerChunk, 0, 1);
    }
}

/// <summary>
/// Where vehicles drove, for the whole match. Each terrain chunk holds a fixed number of pieces. Driving on existing
/// tracks wears them down further instead of adding new ones, and the oldest piece goes first when a chunk is full.
/// </summary>
public sealed class GroundTrackField
{
    public const float ChunkSizeMeters = GroundMarkField.ChunkSizeMeters;
    public const int MaximumPerChunk = 512, FadingPerChunk = 128, MaximumChunks = GroundMarkField.MaximumChunks;
    private sealed class Pieces
    {
        internal readonly List<GroundTrack> Tracks = [];
        internal GroundTrackChunk? Published;
    }

    private readonly SortedDictionary<(int Z, int X), Pieces> _chunks = [];
    private GroundTrackChunk[]? _snapshot = [];

    public int Count { get; private set; }

    /// <param name="from">The start on the ground plan (x, z).</param>
    /// <param name="apart">Half the distance between the two tracks.</param>
    public void Add(Vector2 from, Vector2 to, float apart, UnitId unit)
    {
        Vector2 along = to - from;
        if (!float.IsFinite(from.LengthSquared()) || !float.IsFinite(along.LengthSquared()) || along.LengthSquared() > GroundTrack.LongestMeters * GroundTrack.LongestMeters ||
            !float.IsFinite(apart)) throw new ArgumentOutOfRangeException(nameof(to), "Tracks require a finite, bounded way.");
        if (along.LengthSquared() < .01f) return;
        Vector2 corner = new(MathF.Floor(from.X / ChunkSizeMeters), MathF.Floor(from.Y / ChunkSizeMeters));
        (int, int) key = ((int)corner.Y, (int)corner.X);
        if (!_chunks.TryGetValue(key, out Pieces? pieces))
        {
            if (_chunks.Count == MaximumChunks) return;
            _chunks.Add(key, pieces = new());
        }
        GroundTrack track = GroundTrack.Create(from - corner * ChunkSizeMeters, along, apart, unit);
        ReadOnlySpan<GroundTrack> known = CollectionsMarshal.AsSpan(pieces.Tracks);
        for (int i = known.Length; i-- > 0;)
        {
            GroundTrack old = known[i];
            if (!old.Covers(track)) continue;
            // Nothing changes on a road that everybody uses, and it stays among the young ones.
            if (old.Wear > 12 && i >= known.Length - MaximumPerChunk / 4) return;
            pieces.Tracks.RemoveAt(i);
            pieces.Tracks.Add(old with { Wear = (byte)Math.Min(old.Wear + 1, 13) });
            pieces.Published = null; _snapshot = null;
            return;
        }
        if (pieces.Tracks.Count == MaximumPerChunk) pieces.Tracks.RemoveAt(0);
        else Count++;
        pieces.Tracks.Add(track);
        pieces.Published = null; _snapshot = null;
    }

    public void Reset() { _chunks.Clear(); _snapshot = []; Count = 0; }

    /// <summary>Unchanged chunks are the same objects as before.</summary>
    public IReadOnlyList<GroundTrackChunk> Capture() => _snapshot ??=
        [.. _chunks.Select(static chunk => chunk.Value.Published ??= new(chunk.Key.X, chunk.Key.Z, [.. chunk.Value.Tracks]))];
}
