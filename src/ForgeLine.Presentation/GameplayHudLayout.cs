using System.Numerics;
using ForgeLine.Core;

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

/// <summary>How much of the interface is on the screen.</summary>
public enum HudViewMode : byte
{
    Full,
    /// <summary>Only warnings, the readouts that need attention and the pause mark.</summary>
    Reduced,
    /// <summary>No panel at all. Selection marks, orders and the action ring stay, so the game can go on.</summary>
    Hidden
}

/// <summary>Published geometry for the remaining persistent HUD owners.</summary>
public readonly record struct GameplayHudLayout(
    int ViewportWidth, int ViewportHeight, float Scale, HudRect SafeArea,
    HudRect TopStatusBar, HudRect AlertStack, HudRect Minimap, HudRect SecondaryView)
{
    public const int ContractVersion = 5;
    public HudViewMode View { get; init; }
    /// <summary>Whether something is selected that the crew display shows.</summary>
    public bool ShowsCrew { get; init; }
    public bool PageOpen { get; init; }
    /// <summary>The same layout with the place for the crew display while the selection has one.</summary>
    public GameplayHudLayout WithCrew(PresentationSnapshot? snapshot, IReadOnlyCollection<EntityId>? selected, in OperationsView operations) => this with
    {
        ShowsCrew = CrewDisplay.IsShown(snapshot, selected),
        PageOpen = operations is { Open: true, Suppressed: false }
    };
    /// <summary>The place of the crew display, or nothing while it is not on the screen.</summary>
    public HudRect CrewBounds => CrewDisplayLayout.Create(this).Bounds;
    public const int PageKeys = 4;
    private const float PageKeyWidth = 176, PageKeyHeight = 36, PageKeyGap = 4;

    /// <summary>The same layout without the parts that this view leaves out. An empty part keeps its corner, so its neighbours stay in place.</summary>
    public GameplayHudLayout For(HudViewMode view) => view == HudViewMode.Full || SafeArea.IsEmpty ? this : this with
    {
        View = view,
        TopStatusBar = new(SafeArea.X, SafeArea.Y, 0, 0),
        Minimap = new(SafeArea.Right, SafeArea.Bottom, 0, 0),
        SecondaryView = new(SafeArea.X, SafeArea.Bottom, 0, 0),
        AlertStack = view == HudViewMode.Hidden ? new(SafeArea.Right, SafeArea.Y, 0, 0)
            : AlertStack with { Y = SafeArea.Y }
    };

    /// <summary>Width of the column for groups, guide and pages. It ends before the middle of the screen.</summary>
    private float LeftWidth => MathF.Max(0, SafeArea.Width - MathF.Min(1216 * Scale, SafeArea.Width * .70f) - Gap);

    /// <summary>The soft keys at the left edge that open the pages.</summary>
    public HudRect PageKeyColumn
    {
        get
        {
            if (SafeArea.IsEmpty || View != HudViewMode.Full) return default;
            float top = TopStatusBar.Bottom + Gap, scale = MathF.Min(Scale, 1.5f);
            float height = MathF.Min((PageKeys * (PageKeyHeight + PageKeyGap) - PageKeyGap) * scale, SecondaryView.Y - Gap - top);
            return height <= 0 ? default : new(SafeArea.X, top, MathF.Min(PageKeyWidth * scale, LeftWidth * .42f), height);
        }
    }

    public HudRect PageKey(int index)
    {
        HudRect column = PageKeyColumn;
        if (column.IsEmpty || index is < 0 or >= PageKeys) return default;
        float unit = column.Height / (PageKeys * (PageKeyHeight + PageKeyGap) - PageKeyGap);
        return new(column.X, column.Y + index * (PageKeyHeight + PageKeyGap) * unit, column.Width, PageKeyHeight * unit);
    }

    /// <summary>The place beside the page keys for the open page and the guide.</summary>
    public HudRect PageArea
    {
        get
        {
            if (SafeArea.IsEmpty) return default;
            HudRect keys = PageKeyColumn;
            float x = keys.IsEmpty ? SafeArea.X : keys.Right + Gap, y = TopStatusBar.Bottom + (TopStatusBar.IsEmpty ? 0 : Gap);
            return new(x, y, MathF.Min(520 * Scale, LeftWidth * 1.08f), MathF.Max(0, SafeArea.Bottom - y));
        }
    }
    public float Gap => MathF.Min(GameplayHudVisualStyle.ResolveSafeMargin(Scale), 16);
    public HudRect NotificationBounds(bool expanded = false) => AlertStack;
    public float NotificationScale => MathF.Min(Scale, AlertStack.Width / 380);
    public float GroupOverviewScale => MathF.Min(Scale, 1.25f);
    internal const float GroupHeader = 23, GroupRow = 52, GroupPadding = 5;
    public HudRect GroupOverviewBounds(CombatGroupOverviewView? groups)
    {
        if(groups is null || SecondaryView.IsEmpty) return default;
        int assigned=0;
        for(int i=0;i<groups.Groups.Count;i++) if(groups.Groups[i].IsAssigned) assigned++;
        float scale=GroupOverviewScale;
        float available=MathF.Max(0,SecondaryView.Height);
        int rows=Math.Min(assigned,Math.Max(0,(int)MathF.Floor((available-(GroupHeader+2*GroupPadding)*scale)/(GroupRow*scale))));
        return rows==0 ? default : SecondaryView with {Width=MathF.Min(SecondaryView.Width, 440*scale), Height=(GroupHeader+2*GroupPadding+GroupRow*rows)*scale};
    }

    /// <summary>The control group slot whose card contains the position, or -1.</summary>
    public int GroupSlotAt(System.Numerics.Vector2 position, CombatGroupOverviewView? groups)
    {
        HudRect panel = GroupOverviewBounds(groups);
        if (groups is null || !panel.Contains(position)) return -1;
        int row = (int)MathF.Floor((position.Y - panel.Y - (GroupHeader + GroupPadding) * GroupOverviewScale) / (GroupRow * GroupOverviewScale));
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
            if (SafeArea.IsEmpty || View != HudViewMode.Full) return default;
            float left = PageArea.Right + Gap, right = AlertStack.X - Gap;
            float scale = MathF.Min(MathF.Min(Scale, 1.5f), (right - left) / GameSpeedDesignWidth);
            return scale <= 0 ? default : new(Centered(left, right, GameSpeedDesignWidth * scale),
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
            if (SafeArea.IsEmpty || View == HudViewMode.Hidden) return default;
            float left = PageArea.Right + Gap, right = AlertStack.X - Gap;
            float width = MathF.Min(360 * Scale, right - left);
            float height = 48 * MathF.Min(Scale, 1.5f);
            float top = MathF.Max(SafeArea.Y, GameSpeedBounds.Bottom) + 6 * MathF.Min(Scale, 1.5f);
            return width <= 0 || top + height > SafeArea.Bottom ? default
                : new(Centered(left, right, width), top, width, height);
        }
    }

    /// <summary>In the middle of the screen, or as close to it as the neighbours allow.</summary>
    private float Centered(float left, float right, float width) => Math.Clamp((ViewportWidth - width) * .5f, left, MathF.Max(left, right - width));

    public HudRect OnboardingBounds => SafeArea.IsEmpty || View != HudViewMode.Full ? default : PageArea with
    { Height = MathF.Min(156 * MathF.Min(Scale, 1.5f), MathF.Max(0, SecondaryView.Y - Gap - PageArea.Y)) };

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
        var top = new HudRect(safe.X, safe.Y, safe.Width, ResourceStripLayout.Height(safe.Width, safe.Height, scale));
        float mapSize = MathF.Min(GameplayHudVisualStyle.MinimapSize * scale, MathF.Min(safe.Width * .28f, safe.Height * .34f));
        var map = new HudRect(safe.Right - mapSize, safe.Bottom - mapSize, mapSize, mapSize);
        float notificationWidth = MathF.Min(380 * scale, safe.Width * .32f);
        float notificationTop = top.Bottom + gap;
        var alerts = new HudRect(safe.Right - notificationWidth, notificationTop, notificationWidth,
            MathF.Min(224 * MathF.Max(1, MathF.Min(scale, notificationWidth / 380)), MathF.Max(0, map.Y - gap - notificationTop)));
        float leftWidth = MathF.Max(0, safe.Width - MathF.Min(1216 * scale, safe.Width * .70f) - gap);
        float secondaryHeight = MathF.Min(190 * MathF.Min(scale, 1.25f), safe.Height * .30f);
        var secondary = new HudRect(safe.X, safe.Bottom - secondaryHeight, leftWidth, secondaryHeight);
        return new(viewportWidth, viewportHeight, scale, safe, top, alerts, map, secondary);
    }
}
