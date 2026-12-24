using System.Numerics;

namespace ForgeLine.Game;

/// <summary>
/// Slot positions relative to the group anchor: X runs along the front, Y points forward.
/// The simulation and the order preview share this geometry.
/// </summary>
public static class FormationLayout
{
    /// <summary>A drawn line stretches the gaps between units up to this multiple of the normal spacing.</summary>
    public const float MaximumLineStretch = 4;

    public static float Spacing(float maximumRadius, float marginMeters = FormationMovementSystemOptions.DefaultSpacingMarginMeters) =>
        maximumRadius * 2.0f + marginMeters;

    public static Vector3 ToWorld(Vector2 slot, Vector3 anchor, Vector3 forward) =>
        anchor + new Vector3(forward.Z, 0.0f, -forward.X) * slot.X + forward * slot.Y;

    /// <summary>Units in the front rank of a line with the given width.</summary>
    public static int LineFiles(int count, float spacing, float widthMeters) =>
        Math.Clamp((int)MathF.Floor(widthMeters / spacing + 0.001f) + 1, 1, Math.Max(count, 1));

    /// <summary>Largest half extent of a unit seen from above. Ranks keep the whole length of a vehicle free.</summary>
    public static float BodyRadius(Vector3 scale) => MathF.Max(MathF.Abs(scale.X), MathF.Abs(scale.Z)) * 0.5f;

    /// <summary>Fills ranks from the front. The front rank stands on the anchor and spans the width.</summary>
    public static void GenerateDrawnLine(Span<Vector2> slots, float spacing, float rankSpacing, float widthMeters)
    {
        int files = LineFiles(slots.Length, spacing, widthMeters);
        float gap = files > 1 ? Math.Clamp(widthMeters / (files - 1), spacing, spacing * MaximumLineStretch) : spacing;
        for (int index = 0; index < slots.Length; index++)
        {
            int rank = index / files;
            int inRank = Math.Min(files, slots.Length - rank * files);
            slots[index] = new((index % files - (inRank - 1) * 0.5f) * gap, -rank * rankSpacing);
        }
    }

    /// <summary>
    /// Gives the foremost units the front rank and keeps the order along the front, so that paths do not cross.
    /// Returns the slot of each position.
    /// </summary>
    public static int[] AssignDrawnLine(ReadOnlySpan<Vector3> positions, Vector3 forward, int files)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(files, 1);
        var depth = new float[positions.Length];
        var side = new float[positions.Length];
        var order = new int[positions.Length];
        for (int index = 0; index < positions.Length; index++)
        {
            order[index] = index;
            depth[index] = positions[index].X * forward.X + positions[index].Z * forward.Z;
            side[index] = positions[index].X * forward.Z - positions[index].Z * forward.X;
        }
        Array.Sort(order, (left, right) => depth[left] != depth[right] ? depth[right].CompareTo(depth[left]) : left.CompareTo(right));
        for (int start = 0; start < order.Length; start += files)
            Array.Sort(order, start, Math.Min(files, order.Length - start), Comparer<int>.Create((left, right) =>
                side[left] != side[right] ? side[left].CompareTo(side[right]) : left.CompareTo(right)));
        var slots = new int[positions.Length];
        for (int slot = 0; slot < order.Length; slot++) slots[order[slot]] = slot;
        return slots;
    }

    public static void Generate(Span<Vector2> slots, FormationTemplate formation, float spacing,
        int splitCohortCount = 1, int splitCohortSize = FormationMovementSystemOptions.DefaultSplitCohortSize,
        float splitCohortGapMultiplier = FormationMovementSystemOptions.DefaultSplitCohortGapMultiplier)
    {
        switch (splitCohortCount > 1 ? FormationTemplate.Column : formation)
        {
            case FormationTemplate.Line:
                GenerateLine(slots, spacing);
                break;
            case FormationTemplate.Column:
                GenerateColumn(slots, spacing, splitCohortSize, splitCohortCount > 1 ? spacing * splitCohortGapMultiplier : 0.0f);
                break;
            case FormationTemplate.Wedge:
                GenerateWedge(slots, spacing);
                break;
            case FormationTemplate.Compact:
                GenerateCompact(slots, spacing);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(formation), formation, null);
        }

        Recenter(slots);
    }

    private static void GenerateLine(Span<Vector2> slots, float spacing)
    {
        float center = (slots.Length - 1) * 0.5f;
        for (int index = 0; index < slots.Length; index++)
            slots[index] = new Vector2((index - center) * spacing, 0.0f);
    }

    private static void GenerateColumn(Span<Vector2> slots, float spacing, int cohortSize, float gap)
    {
        for (int index = 0; index < slots.Length; index++)
            slots[index] = new Vector2(0.0f, -(index * spacing + index / cohortSize * gap));
    }

    private static void GenerateWedge(Span<Vector2> slots, float spacing)
    {
        if (slots.IsEmpty) return;
        slots[0] = new Vector2(0.0f, spacing);
        for (int index = 1; index < slots.Length; index++)
        {
            int pairIndex = index - 1;
            int row = pairIndex / 2 + 1;
            float side = (pairIndex & 1) == 0 ? -1.0f : 1.0f;
            slots[index] = new Vector2(side * row * spacing, -row * spacing);
        }
    }

    private static void GenerateCompact(Span<Vector2> slots, float spacing)
    {
        int columns = checked((int)MathF.Ceiling(MathF.Sqrt(slots.Length)));
        for (int index = 0; index < slots.Length; index++)
            slots[index] = new Vector2(index % columns * spacing, -(index / columns) * spacing);
    }

    private static void Recenter(Span<Vector2> slots)
    {
        if (slots.IsEmpty) return;
        Vector2 minimum = new(float.PositiveInfinity), maximum = new(float.NegativeInfinity);
        foreach (Vector2 slot in slots)
        {
            minimum = Vector2.Min(minimum, slot);
            maximum = Vector2.Max(maximum, slot);
        }

        Vector2 center = (minimum + maximum) * 0.5f;
        for (int index = 0; index < slots.Length; index++) slots[index] -= center;
    }
}
