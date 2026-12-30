using System.Numerics;

namespace ForgeLine.Presentation;

public enum GroundMarkKind : byte { Crater, Scorch }

/// <summary>A lasting visual trace on the ground. It never changes terrain height, movement or cover.</summary>
public readonly record struct GroundMark(GroundMarkKind Kind, Vector3 Position, Vector3 Normal, float RadiusMeters, float Strength)
{
    public const float MaximumRadiusMeters = 16;

    public void Validate()
    {
        if (!Enum.IsDefined(Kind) || !Finite(Position) || !Finite(Normal) || MathF.Abs(Normal.LengthSquared() - 1) > .01f || Normal.Y <= 0 ||
            !float.IsFinite(RadiusMeters) || RadiusMeters is <= 0 or > MaximumRadiusMeters ||
            !float.IsFinite(Strength) || Strength is <= 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(RadiusMeters), "Ground marks require a finite, bounded footprint.");
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

/// <summary>Immutable marks of one terrain chunk. A changed chunk is a new object, so consumers can cache by reference.</summary>
public sealed class GroundMarkChunk
{
    private readonly GroundMark[] _marks;

    internal GroundMarkChunk(int x, int z, GroundMark[] marks) => (X, Z, _marks) = (x, z, marks);

    public int X { get; }
    public int Z { get; }
    public ReadOnlySpan<GroundMark> Marks => _marks;
}

public sealed record GroundMarkSnapshot(IReadOnlyList<GroundMarkChunk> Chunks, int Count)
{
    public static GroundMarkSnapshot Empty { get; } = new([], 0);
}

/// <summary>
/// Battle damage that stays for the whole match. Each terrain chunk holds a fixed number of marks: a new one merges
/// into a mark that it mostly covers, and otherwise replaces the least visible one when the chunk is full.
/// </summary>
public sealed class GroundMarkField
{
    public const float ChunkSizeMeters = 256;
    public const int MaximumMarksPerChunk = 64;
    public const int MaximumChunks = 1_024;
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
        int weakest = 0;
        for (int i = 0; i < marks.Length; i++)
        {
            GroundMark old = marks[i];
            if (Weight(old) < Weight(marks[weakest])) weakest = i;
            float apart = Vector2.Distance(new(old.Position.X, old.Position.Z), new(mark.Position.X, mark.Position.Z));
            if (old.Kind != mark.Kind || apart > MathF.Max(old.RadiusMeters, mark.RadiusMeters) * .5f) continue;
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

        if (marks.Length < MaximumMarksPerChunk) Replace(key, marks, marks.Length, mark);
        else Replace(key, marks, weakest, mark);
    }

    /// <summary>Collects craters that touch a circle on the ground plan (x, z).</summary>
    internal int FindCraters(Vector2 middle, float radius, Span<GroundMark> found)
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
                    float near = radius + mark.RadiusMeters;
                    if (mark.Kind != GroundMarkKind.Crater || Vector2.DistanceSquared(middle, new(mark.Position.X, mark.Position.Z)) >= near * near) continue;
                    if (count == found.Length) return count;
                    found[count++] = mark;
                }
            }
        return count;
    }

    public GroundMarkSnapshot Capture() => _snapshot ??= new(
        _chunks.OrderBy(static x => x.Key.Z).ThenBy(static x => x.Key.X).Select(static x => x.Value).ToArray(),
        _chunks.Values.Sum(static x => x.Marks.Length));

    // Marks are stored from old to new, so the first of equal weight is the oldest.
    private static float Weight(in GroundMark mark) => mark.RadiusMeters * mark.Strength;

    private void Replace((int X, int Z) key, ReadOnlySpan<GroundMark> marks, int index, in GroundMark mark)
    {
        // The replaced mark moves to the end, which keeps the order of age.
        var next = new GroundMark[Math.Max(marks.Length, index + 1)];
        marks[..index].CopyTo(next);
        if (index < marks.Length) marks[(index + 1)..].CopyTo(next.AsSpan(index));
        next[^1] = mark;
        _chunks[key] = new(key.X, key.Z, next);
        _snapshot = null;
    }
}
