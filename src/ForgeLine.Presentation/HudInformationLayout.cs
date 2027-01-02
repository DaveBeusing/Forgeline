namespace ForgeLine.Presentation;

/// <summary>The status strip as divided fields: one row if it is wide enough, otherwise the resources below the rest.</summary>
/// <param name="Shown">How many resources have a field. Rare Elements are the last one, and they stay out until the player has some.</param>
internal readonly record struct ResourceStripLayout(HudRect Bounds, float Scale, bool TwoRows, int Shown = ResourceStripLayout.Basic)
{
    public const int Basic = 7, Resources = 8, RareElements = 7;
    public const float WideDesignWidth = 1440;
    public const float CompactDesignWidth = 760;
    private const float WideHeight = 52, RowHeight = 44;
    private const float PowerShare = 1.8f, SupplyShare = 1.1f, GoalShare = 1.85f, RareShare = 1.15f;
    // With one more field in the row everything gets narrower, and the clock has the least room to spare.
    private float TimeShare => Shown > RareElements && !TwoRows ? 1.25f : 1.05f;
    private float OtherShares => TimeShare + PowerShare + SupplyShare + GoalShare;

    public static float Height(float width, float height, float scale)
    {
        var (strip, twoRows) = Resolve(width, height, scale);
        return (twoRows ? 2 * RowHeight : WideHeight) * strip;
    }

    public static ResourceStripLayout Create(in GameplayHudLayout layout, bool rareElements = false)
    {
        // The reduced view has no strip, but it borrows the fields that need attention.
        HudRect bounds = layout.TopStatusBar;
        if (layout.View != HudViewMode.Full) bounds = new(layout.SafeArea.X, layout.SafeArea.Y, layout.SafeArea.Width,
            Height(layout.SafeArea.Width, layout.SafeArea.Height, layout.Scale));
        var (scale, twoRows) = Resolve(bounds.Width, layout.SafeArea.Height, layout.Scale);
        return new(bounds, scale, twoRows, rareElements ? Resources : Basic);
    }

    // The strip never takes more than about a seventh of the height.
    private static (float Scale, bool TwoRows) Resolve(float width, float height, float scale)
    {
        if (width <= 0 || height <= 0) return (0, false);
        float one = MathF.Min(MathF.Min(scale, height * .15f / WideHeight), width / WideDesignWidth);
        float two = MathF.Min(MathF.Min(scale, height * .15f / (2 * RowHeight)), width / CompactDesignWidth);
        return one >= two * .85f ? (one, false) : (two, true);
    }

    public HudRect Resource(int index)
    {
        if (index < 0 || index >= Shown || Scale <= 0) return default;
        float share = index == RareElements ? RareShare : 1;
        if (!TwoRows) return Cell(TimeShare + index, share);
        float width = Bounds.Width / ResourceShares;
        return new(Bounds.X + index * width, Bounds.Y + Bounds.Height * .5f, share * width, Bounds.Height * .5f);
    }

    public HudRect Time => Cell(0, TimeShare);
    public HudRect Power => Cell(TimeShare + Skipped, PowerShare);
    public HudRect Supply => Cell(TimeShare + Skipped + PowerShare, SupplyShare);
    public HudRect Goal => Cell(TimeShare + Skipped + PowerShare + SupplyShare, GoalShare);

    private float Skipped => TwoRows ? 0 : ResourceShares;
    private float ResourceShares => Shown > RareElements ? RareElements + RareShare : Shown;
    private HudRect Cell(float start, float share)
    {
        float unit = Bounds.Width / (TwoRows ? OtherShares : OtherShares + ResourceShares);
        float height = TwoRows ? Bounds.Height * .5f : Bounds.Height;
        return new(Bounds.X + start * unit, Bounds.Y, share * unit, height);
    }
}

internal static class HudInformationLayout
{
    public static float MinimapScale(in GameplayHudLayout layout) =>
        MathF.Min(layout.Scale, layout.Minimap.Width / GameplayHudVisualStyle.MinimapSize);

    public static HudRect Alerts(in GameplayHudLayout layout) => layout.AlertStack with
    { Width = MathF.Min(layout.AlertStack.Width, 380 * AlertScale(layout)) };

    public static float AlertScale(in GameplayHudLayout layout) =>
        MathF.Min(layout.Scale, MathF.Max(0, layout.AlertStack.Width / 380));
}
