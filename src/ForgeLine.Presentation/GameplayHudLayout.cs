using System.Numerics;

namespace ForgeLine.Presentation;

public readonly record struct HudRect(
    float X,
    float Y,
    float Width,
    float Height)
{
    public float Right => X + Width;

    public float Bottom => Y + Height;

    public bool IsEmpty =>
        Width <= 0.0f ||
        Height <= 0.0f;

    public bool Contains(Vector2 point) =>
        !IsEmpty &&
        point.X >= X &&
        point.X <= Right &&
        point.Y >= Y &&
        point.Y <= Bottom;

    public bool Intersects(in HudRect other) =>
        !IsEmpty &&
        !other.IsEmpty &&
        X < other.Right &&
        Right > other.X &&
        Y < other.Bottom &&
        Bottom > other.Y;
}

/// <summary>Published geometry for the remaining persistent HUD owners.</summary>
public readonly record struct GameplayHudLayout(
    int ViewportWidth, int ViewportHeight, float Scale, HudRect SafeArea,
    HudRect TopStatusBar, HudRect AlertStack, HudRect Minimap, HudRect SecondaryView)
{
    public const int ContractVersion = 4;
    public float Gap => MathF.Min(GameplayHudVisualStyle.ResolveSafeMargin(Scale), 16);
    public HudRect NotificationBounds(bool expanded = false) => AlertStack;
    public float NotificationScale => MathF.Min(Scale, AlertStack.Width / 608);
    public float GroupOverviewScale => MathF.Min(Scale, 1.25f);
    public HudRect GroupOverviewBounds(CombatGroupOverviewView? groups)
    {
        if(groups is null || SecondaryView.IsEmpty) return default;
        int assigned=0;
        for(int i=0;i<groups.Groups.Count;i++) if(groups.Groups[i].IsAssigned) assigned++;
        float scale=GroupOverviewScale;
        float available=MathF.Max(0,SecondaryView.Height);
        int rows=Math.Min(assigned,Math.Max(0,(int)MathF.Floor((available-28*scale)/(43*scale))));
        return rows==0 ? default : SecondaryView with {Height=(28+43*rows)*scale};
    }

    /// <summary>The control group slot whose card contains the position, or -1.</summary>
    public int GroupSlotAt(System.Numerics.Vector2 position, CombatGroupOverviewView? groups)
    {
        HudRect panel = GroupOverviewBounds(groups);
        if (groups is null || !panel.Contains(position)) return -1;
        // Header of 18 and padding of 5 units above rows of 43 units, as drawn by the overview.
        int row = (int)MathF.Floor((position.Y - panel.Y - 23 * GroupOverviewScale) / (43 * GroupOverviewScale));
        if (row < 0) return -1;
        foreach (CombatGroupSummaryReadModel group in groups.Groups)
            if (group.IsAssigned && row-- == 0) return group.Slot;
        return -1;
    }

    private const float GameSpeedDesignWidth = 300;

    public float GameSpeedScale => GameSpeedBounds.Width / GameSpeedDesignWidth;

    /// <summary>One row directly under the resource bar: four speed buttons and the measured speed.</summary>
    public HudRect GameSpeedBounds
    {
        get
        {
            if (SafeArea.IsEmpty) return default;
            float left = TopStatusBar.X, right = AlertStack.X - Gap;
            float scale = MathF.Min(MathF.Min(Scale, 1.5f), (right - left) / GameSpeedDesignWidth);
            return scale <= 0 ? default : new(left + (right - left - GameSpeedDesignWidth * scale) * .5f,
                TopStatusBar.Bottom + Gap, GameSpeedDesignWidth * scale, 26 * scale);
        }
    }

    public HudRect GameSpeedStepBounds(int step)
    {
        HudRect row = GameSpeedBounds;
        return row.IsEmpty ? default : new(row.X + step * 42 * GameSpeedScale, row.Y, 40 * GameSpeedScale, row.Height);
    }

    public int GameSpeedStepAt(System.Numerics.Vector2 position)
    {
        for (int step = 0; step < GameSpeed.Steps.Length; step++)
            if (GameSpeedStepBounds(step).Contains(position)) return step;
        return -1;
    }

    /// <summary>The free strip under the speed control, between the guide on the left and the alerts on the right.</summary>
    public HudRect PausedBannerBounds
    {
        get
        {
            if (SafeArea.IsEmpty) return default;
            float left = TopStatusBar.X, right = AlertStack.X - Gap;
            float width = MathF.Min(360 * Scale, right - left);
            float height = 48 * MathF.Min(Scale, 1.5f);
            float top = GameSpeedBounds.Bottom + 6 * MathF.Min(Scale, 1.5f);
            return width <= 0 || top + height > SafeArea.Bottom ? default
                : new(left + (right - left - width) * .5f, top, width, height);
        }
    }

    public HudRect OnboardingBounds => SafeArea.IsEmpty ? default : new(SafeArea.X, SafeArea.Y,
        MathF.Max(0, TopStatusBar.X - Gap - SafeArea.X),
        MathF.Min(156 * MathF.Min(Scale, 1.5f), MathF.Max(0, SecondaryView.Y - Gap - SafeArea.Y)));

    public static GameplayHudLayout Create(int viewportWidth, int viewportHeight, uint dpi, float uiScale = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(viewportWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(viewportHeight);
        float scale = RtsUiLayout.ScaleForDpi(dpi) * (float.IsFinite(uiScale) ? Math.Clamp(uiScale, .75f, 2) : 1);
        float margin = GameplayHudVisualStyle.ResolveSafeMargin(scale);
        var safe = new HudRect(margin, margin, MathF.Max(0, viewportWidth - margin * 2), MathF.Max(0, viewportHeight - margin * 2));
        if (safe.IsEmpty || viewportWidth < 320 || viewportHeight < 240)
            return new(viewportWidth, viewportHeight, scale, default, default, default, default, default);
        float gap = MathF.Min(margin, 16);
        float topWidth = MathF.Min(1216 * scale, safe.Width * .70f);
        bool twoRows = topWidth < ResourceStripLayout.WideDesignWidth * scale;
        float stripScale = MathF.Min(scale, topWidth / (twoRows ? ResourceStripLayout.CompactDesignWidth : ResourceStripLayout.WideDesignWidth));
        var top = new HudRect(safe.Right - topWidth, safe.Y, topWidth, MathF.Min((twoRows ? 80 : 48) * stripScale, safe.Height));
        float mapSize = MathF.Min(GameplayHudVisualStyle.MinimapSize * scale, MathF.Min(safe.Width * .28f, safe.Height * .34f));
        var map = new HudRect(safe.Right - mapSize, safe.Bottom - mapSize, mapSize, mapSize);
        float notificationWidth = MathF.Min(608 * scale, safe.Width * .46f);
        float notificationTop = top.Bottom + gap;
        var alerts = new HudRect(safe.Right - notificationWidth, notificationTop, notificationWidth,
            MathF.Min(224 * MathF.Max(1, MathF.Min(scale, notificationWidth / 608)), MathF.Max(0, map.Y - gap - notificationTop)));
        float leftWidth = MathF.Max(0, top.X - gap - safe.X);
        float secondaryHeight = MathF.Min(180 * MathF.Min(scale, 1.25f), safe.Height * .30f);
        var secondary = new HudRect(safe.X, safe.Bottom - secondaryHeight, leftWidth, secondaryHeight);
        return new(viewportWidth, viewportHeight, scale, safe, top, alerts, map, secondary);
    }
}
