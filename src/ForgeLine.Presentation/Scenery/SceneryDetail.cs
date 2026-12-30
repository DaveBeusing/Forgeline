namespace ForgeLine.Presentation;

/// <summary>
/// Chooses the detail level of plants, houses and other scenery from their size alone, so that nothing has to be remembered.
/// Around a limit both levels are drawn, and each one covers a part of the pixels. This band is narrow. Every item has limits
/// of its own, so a wood changes tree by tree and only few of them are drawn twice at any moment.
/// </summary>
internal static class SceneryDetail
{
    /// <summary>Half the width of the band, and how far the limits of the items lie apart, as shares of the limit.</summary>
    internal const float Band = .008f, Spread = .25f;
    /// <summary>The sizes between which a limit can lie for any item.</summary>
    internal const float Highest = (1 + Band) * (1 + Spread), Lowest = (1 - Band) * (1 - Spread);

    /// <summary>Factor for the limits of an item. It does not follow the order in which plants thin out.</summary>
    internal static float Shift(ulong stableId) => Shift((uint)(VegetationRenderSettings.Rank(stableId) * 65536));
    internal static float Shift(uint rank) => 1 + Spread * ((rank * 40503 & 0xFFFF) / 32768f - 1);

    /// <summary>The level, and how much of the next one is already visible. A limit of zero is never reached.</summary>
    internal static (int Level, float NextShare) Choose(ReadOnlySpan<float> limits, float diameter, float diameterScale, ulong stableId) =>
        Choose(limits, diameter, diameterScale, Shift(stableId));

    internal static (int Level, float NextShare) Choose(ReadOnlySpan<float> limits, float diameter, float diameterScale, float shift)
    {
        double size = (double)diameter * diameterScale;
        for (int level = 0; level < limits.Length; level++)
        {
            double limit = limits[level] * shift, upper = limit * (1 + Band), lower = limit * (1 - Band);
            if (size >= upper) return (level, 0);
            if (size > lower) return (level, (float)((upper - size) / (upper - lower)));
        }
        return (limits.Length, 0);
    }
}
