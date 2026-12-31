using System.Numerics;

namespace ForgeLine.Game;

public enum GroundMarkKind : byte
{
    Crater,
    Scorch,
    /// <summary>Grass and earth around something that has burnt out. No grass stands here any more.</summary>
    Burnt,
    /// <summary>What a fight leaves behind: cartridge cases, helmets, crates, bandages.</summary>
    Litter
}

/// <summary>A lasting visual trace on the ground. It never changes terrain height, movement or cover.</summary>
public readonly record struct GroundMark(GroundMarkKind Kind, Vector3 Position, Vector3 Normal, float RadiusMeters, float Strength)
{
    public const float MaximumRadiusMeters = 16;
    /// <summary>How many shapes of craters there are, and how many kinds of things a fight leaves behind.</summary>
    public const int CraterVariants = 8, LitterVariants = 4;

    /// <summary>Which of the shapes it has.</summary>
    public byte Variant { get; init; }

    /// <summary>Two craters that have grown together: from the middle between them to the one of them. Zero for a single one.</summary>
    public Vector2 Twin { get; init; }

    public bool IsDouble => Twin != Vector2.Zero;

    /// <summary>The bowls of a crater, one or two.</summary>
    public Vector2 Bowl(int number) => new Vector2(Position.X, Position.Z) + (number == 0 ? Twin : -Twin);

    public void Validate()
    {
        if (!Enum.IsDefined(Kind) || !Finite(Position) || !Finite(Normal) || MathF.Abs(Normal.LengthSquared() - 1) > .01f || Normal.Y <= 0 ||
            !float.IsFinite(RadiusMeters) || RadiusMeters is <= 0 or > MaximumRadiusMeters ||
            !float.IsFinite(Strength) || Strength is <= 0 or > 1 || Variant >= CraterVariants ||
            !float.IsFinite(Twin.X) || !float.IsFinite(Twin.Y) || Twin.LengthSquared() > RadiusMeters * RadiusMeters)
            throw new ArgumentOutOfRangeException(nameof(RadiusMeters), "Ground marks require a finite, bounded footprint.");
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

/// <summary>Immutable marks of one terrain chunk. A changed chunk is a new object, so consumers can cache by reference.</summary>
public sealed class GroundMarkChunk
{
    /// <summary>Place of a chunk whose marks lie on buildings, such as the holes in a runway, and not on the ground.</summary>
    public const int OnBuildings = int.MinValue;

    private readonly GroundMark[] _marks;

    public GroundMarkChunk(int x, int z, GroundMark[] marks) => (X, Z, _marks) = (x, z, marks);

    public int X { get; }
    public int Z { get; }
    public ReadOnlySpan<GroundMark> Marks => _marks;
}

public sealed record GroundMarkSnapshot(IReadOnlyList<GroundMarkChunk> Chunks, int Count)
{
    /// <summary>Where vehicles drove.</summary>
    public IReadOnlyList<GroundTrackChunk> Tracks { get; init; } = [];

    public static GroundMarkSnapshot Empty { get; } = new([], 0);
}

/// <summary>
/// Battle damage that stays for the whole match. Each terrain chunk holds a fixed number of marks: a new one merges
/// into a mark that it mostly covers, or grows together with a crater that it touches. When a chunk is nearly full, every new
/// mark fades the least visible ones a little, until they are gone.
/// </summary>
public sealed class GroundMarkField
{
    public const float ChunkSizeMeters = 256;
    public const int MaximumMarksPerChunk = 256;
    /// <summary>With more marks than this in a chunk the least visible ones begin to fade.</summary>
    public const int FadingMarksPerChunk = 224;
    // Together as much as one new mark brings, so that the number stays the same.
    private const int MarksFadedAtOnce = 8;
    private const float FadeStep = 1f / MarksFadedAtOnce;
    public const int MaximumChunks = 1_024;
    /// <summary>What lies around never takes the place of more than this many craters.</summary>
    public const int MaximumLitterPerChunk = 12;
    // Shares of the larger radius: nearer than the first it is the same crater, nearer than the second they grow together.
    private const float SameShare = .5f, TouchShare = 1.15f, AlikeShare = .6f, NeighborMeters = 24;
    private readonly Dictionary<(int X, int Z), GroundMarkChunk> _chunks = [];
    private GroundMarkSnapshot? _snapshot = GroundMarkSnapshot.Empty;

    public void Reset()
    {
        _chunks.Clear();
        _snapshot = GroundMarkSnapshot.Empty;
    }

    public void Add(in GroundMark mark)
    {
        mark.Validate();
        (int X, int Z) key = ((int)MathF.Floor(mark.Position.X / ChunkSizeMeters), (int)MathF.Floor(mark.Position.Z / ChunkSizeMeters));
        if (!_chunks.TryGetValue(key, out GroundMarkChunk? chunk))
        {
            if (_chunks.Count == MaximumChunks) return;
            _chunks.Add(key, new(key.X, key.Z, [mark]));
            _snapshot = null;
            return;
        }

        ReadOnlySpan<GroundMark> marks = chunk.Marks;
        int weakest = 0, oldestLitter = -1, litter = 0;
        for (int i = 0; i < marks.Length; i++)
        {
            GroundMark old = marks[i];
            if (Weight(old) < Weight(marks[weakest])) weakest = i;
            if (old.Kind == GroundMarkKind.Litter) { litter++; if (oldestLitter < 0) oldestLitter = i; }
            if (old.Kind != mark.Kind || Apart(old, mark) > MathF.Max(old.RadiusMeters, mark.RadiusMeters) * SameShare) continue;
            // Repeated hits on one spot dig a somewhat larger and deeper crater instead of stacking copies.
            GroundMark larger = old.RadiusMeters >= mark.RadiusMeters ? old : mark;
            float limit = MathF.Min(GroundMark.MaximumRadiusMeters, MathF.Max(larger.RadiusMeters, mark.RadiusMeters * 1.6f));
            Replace(key, marks, i, larger with
            {
                RadiusMeters = MathF.Min(limit, larger.RadiusMeters * 1.06f),
                Strength = MathF.Min(1, MathF.Max(old.Strength, mark.Strength) + .05f)
            });
            return;
        }

        if (mark.Kind == GroundMarkKind.Crater)
        {
            for (int i = 0; i < marks.Length; i++)
                if (TryJoin(marks[i], mark, key, out GroundMark joined)) { Replace(key, marks, i, joined); return; }
            Replace(key, marks, marks.Length < MaximumMarksPerChunk ? marks.Length : weakest, mark with { Variant = Unlike(marks, mark) });
        }
        else if (mark.Kind == GroundMarkKind.Litter && litter == MaximumLitterPerChunk) Replace(key, marks, oldestLitter, mark);
        else Replace(key, marks, marks.Length < MaximumMarksPerChunk ? marks.Length : weakest, mark);
    }

    private static float Apart(in GroundMark old, in GroundMark mark)
    {
        Vector2 place = new(mark.Position.X, mark.Position.Z);
        return MathF.Min(Vector2.Distance(old.Bowl(0), place), Vector2.Distance(old.Bowl(1), place));
    }

    // Two craters side by side that touch become one with two bowls.
    private static bool TryJoin(in GroundMark old, in GroundMark mark, (int X, int Z) key, out GroundMark joined)
    {
        joined = default;
        if (old.Kind != GroundMarkKind.Crater || old.IsDouble || mark.IsDouble) return false;
        float large = MathF.Max(old.RadiusMeters, mark.RadiusMeters), small = MathF.Min(old.RadiusMeters, mark.RadiusMeters);
        if (small < large * AlikeShare || Apart(old, mark) > large * TouchShare) return false;
        Vector3 middle = (old.Position + mark.Position) / 2;
        // A mark never leaves its chunk, because a chunk is what the picture looks up.
        if ((int)MathF.Floor(middle.X / ChunkSizeMeters) != key.X || (int)MathF.Floor(middle.Z / ChunkSizeMeters) != key.Z) return false;
        joined = old with
        {
            Position = middle, Normal = Vector3.Normalize(old.Normal + mark.Normal), RadiusMeters = (large + small) / 2,
            Strength = MathF.Max(old.Strength, mark.Strength), Twin = new Vector2(mark.Position.X - old.Position.X, mark.Position.Z - old.Position.Z) / 2
        };
        return true;
    }

    // The next shape that no crater close by has.
    private static byte Unlike(ReadOnlySpan<GroundMark> marks, in GroundMark mark)
    {
        uint taken = 0;
        foreach (ref readonly GroundMark other in marks)
            if (other.Kind == GroundMarkKind.Crater && Vector3.DistanceSquared(other.Position, mark.Position) < NeighborMeters * NeighborMeters) taken |= 1u << other.Variant;
        for (int i = 0; i < GroundMark.CraterVariants; i++)
            if ((taken >> (mark.Variant + i) % GroundMark.CraterVariants & 1) == 0) return (byte)((mark.Variant + i) % GroundMark.CraterVariants);
        return mark.Variant;
    }

    /// <summary>Collects craters that touch a circle on the ground plan (x, z). A double one counts as two.</summary>
    public int FindCraters(Vector2 middle, float radius, Span<GroundMark> found)
    {
        int count = 0;
        if (_chunks.Count == 0) return 0;
        Vector2 reach = new(radius + GroundMark.MaximumRadiusMeters), low = (middle - reach) / ChunkSizeMeters, high = (middle + reach) / ChunkSizeMeters;
        for (int z = (int)MathF.Floor(low.Y); z <= (int)MathF.Floor(high.Y); z++)
            for (int x = (int)MathF.Floor(low.X); x <= (int)MathF.Floor(high.X); x++)
            {
                if (!_chunks.TryGetValue((x, z), out GroundMarkChunk? chunk)) continue;
                foreach (ref readonly GroundMark mark in chunk.Marks)
                {
                    if (mark.Kind != GroundMarkKind.Crater) continue;
                    float near = radius + mark.RadiusMeters;
                    for (int bowl = mark.IsDouble ? 1 : 0; bowl >= 0; bowl--)
                    {
                        Vector2 place = mark.Bowl(bowl);
                        if (Vector2.DistanceSquared(middle, place) >= near * near) continue;
                        if (count == found.Length) return count;
                        found[count++] = mark with { Position = new(place.X, mark.Position.Y, place.Y), Twin = Vector2.Zero };
                    }
                }
            }
        return count;
    }

    public GroundMarkSnapshot Capture() => _snapshot ??= new(
        _chunks.OrderBy(static x => x.Key.Z).ThenBy(static x => x.Key.X).Select(static x => x.Value).ToArray(),
        _chunks.Values.Sum(static x => x.Marks.Length));

    // Takes some strength from the least visible marks, but never from the one that has just come.
    private static GroundMark[] Fade(GroundMark[] marks)
    {
        Span<int> weakest = stackalloc int[MarksFadedAtOnce];
        int count = 0;
        for (int i = 0; i < marks.Length - 1; i++)
        {
            float weight = Weight(marks[i]);
            int place = count;
            while (place > 0 && Weight(marks[weakest[place - 1]]) > weight) place--;
            if (place == weakest.Length) continue;
            if (count < weakest.Length) count++;
            weakest[place..(count - 1)].CopyTo(weakest[(place + 1)..]);
            weakest[place] = i;
        }
        foreach (int i in weakest[..count]) marks[i] = marks[i] with { Strength = MathF.Max(0, marks[i].Strength - FadeStep) };
        return Array.FindAll(marks, static mark => mark.Strength > .01f);
    }

    // Marks are stored from old to new, so the first of equal weight is the oldest.
    private static float Weight(in GroundMark mark) => mark.RadiusMeters * mark.Strength * (mark.IsDouble ? 2 : 1);

    private void Replace((int X, int Z) key, ReadOnlySpan<GroundMark> marks, int index, in GroundMark mark)
    {
        // The replaced mark moves to the end, which keeps the order of age.
        var next = new GroundMark[Math.Max(marks.Length, index + 1)];
        marks[..index].CopyTo(next);
        if (index < marks.Length) marks[(index + 1)..].CopyTo(next.AsSpan(index));
        next[^1] = mark;
        if (next.Length > marks.Length && next.Length > FadingMarksPerChunk) next = Fade(next);
        _chunks[key] = new(key.X, key.Z, next);
        _snapshot = null;
    }
}
