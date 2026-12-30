using System.Numerics;

namespace ForgeLine.Presentation;

internal enum HudStatePattern : byte
{
    None = 0,
    Underline = 1,
    LeftRail = 2,
    Outline = 3,
    DoubleRail = 4
}

internal readonly record struct HudStateVisual(
    Vector4 Fill,
    Vector4 Border,
    HudStatePattern Pattern);

internal static class GameplayHudVisualStyle
{
    public const float MinimumSafeMargin = 8.0f;
    public const float SafeMargin = 12.0f;
    public const float TopStatusBarHeight = 36.0f;
    public const float MinimapSize = 220.0f;
    public const float SelectionInspectorWidth = 360.0f;
    public const float SelectionInspectorHeight = 112.0f;
    public const float ActionDockWidth = 608.0f;
    public const float ActionDockHeight = 360.0f;
    public const float AlertStackHeight = 96.0f;
    public const float PanelPadding = 7.0f;
    public const float CompactPadding = 6.0f;
    public const float CompactGap = 6.0f;
    public const float SmallIconSize = 12.0f;
    public const float ActionIconSize = 13.0f;
    public const float PrimaryIconSize = 18.0f;
    public const float StateRailThickness = 3.0f;
    public const float BorderThickness = 1.0f;
    public const float ProgressBarThickness = 5.0f;

    // Content hierarchy is local to each named HUD region; command-dock metrics stay independent.
    public const float CaptionTextSize = 11.0f;
    public const float ValueTextSize = 14.0f;
    public const float BodyTextSize = 12.0f;
    public static readonly Vector4 PanelHeader = ForgeLineUiPalette.BackgroundRaised;
    public static readonly Vector4 QuietBorder = ForgeLineUiPalette.BorderSubtle;

    public static readonly Vector4 PanelBackground =
        ForgeLineUiPalette.Surface;

    public static readonly Vector4 PanelRaised =
        ForgeLineUiPalette.SurfaceRaised;

    public static readonly Vector4 PanelSelected =
        ForgeLineUiPalette.SurfaceActive;

    public static readonly Vector4 PanelHovered =
        ForgeLineUiPalette.SurfaceHover;

    public static readonly Vector4 PanelPressed =
        ForgeLineUiPalette.SurfacePressed;

    public static readonly Vector4 PanelDisabled =
        ForgeLineUiPalette.SurfaceDisabled;

    public static readonly Vector4 Border =
        ForgeLineUiPalette.Border;

    public static readonly Vector4 TextPrimary =
        ForgeLineUiPalette.TextPrimary;

    public static readonly Vector4 TextSecondary =
        ForgeLineUiPalette.TextSecondary;

    public static readonly Vector4 Focus =
        ForgeLineUiPalette.Accent;

    /// <summary>Text on a key that is filled with <see cref="Focus"/>.</summary>
    public static readonly Vector4 TextInverse =
        ForgeLineUiPalette.TextInverse;

    public static readonly Vector4 Warning =
        ForgeLineUiPalette.Warning;

    public static readonly Vector4 Critical =
        ForgeLineUiPalette.Critical;

    /// <summary>Muted identity colors for resource tiles. Icon and name still carry the meaning.</summary>
    public static Vector4 ResourceTile(RtsUiIcon icon) => icon switch
    {
        RtsUiIcon.ResourceFerrousOre => new(.565f, .310f, .220f, 1),
        RtsUiIcon.ResourceVolatiles => new(.165f, .455f, .420f, 1),
        RtsUiIcon.ResourceSilicates => new(.510f, .435f, .290f, 1),
        RtsUiIcon.ResourceRareElements => new(.420f, .310f, .580f, 1),
        RtsUiIcon.ResourceSteel => new(.310f, .400f, .490f, 1),
        RtsUiIcon.ResourceFuel => new(.620f, .395f, .125f, 1),
        RtsUiIcon.ResourceElectronics => new(.180f, .425f, .620f, 1),
        RtsUiIcon.ResourceAmmunition => new(.560f, .235f, .220f, 1),
        _ => new(.300f, .310f, .325f, 1)
    };

    /// <summary>Meter color for conditions measured from empty to full. Color appears only below a limit.</summary>
    public static Vector4 ConditionColor(double fraction) =>
        fraction < CriticalFraction ? Critical : fraction < .5 ? Warning : Positive;

    /// <summary>Limit that bars mark in the caution color.</summary>
    public const double CriticalFraction = .25;

    /// <summary>One mark of a bar scale. Small marks hang below the bar, tall ones also cross it.</summary>
    public static HudRect ScaleMark(in HudRect bar, double fraction, int size)
    {
        float unit = MathF.Max(1, MathF.Round(bar.Height / 3));
        float x = MathF.Round(bar.X + bar.Width * (float)Math.Clamp(fraction, 0, 1));
        return size > 1 ? new(x, bar.Y - unit, unit, bar.Height + 3 * unit) : new(x, bar.Bottom + unit, unit, unit);
    }

    public static readonly Vector4 Positive = ForgeLineUiPalette.TextPrimary;

    public static float ResolveSafeMargin(float scale) =>
        MathF.Max(
            MinimumSafeMargin,
            SafeMargin * scale);

    public static HudStateVisual ResolveItemState(
        bool selected,
        bool hovered,
        bool pressed,
        bool enabled)
    {
        if (!enabled)
        {
            return new HudStateVisual(
                PanelDisabled,
                Border,
                HudStatePattern.DoubleRail);
        }

        if (pressed)
        {
            return new HudStateVisual(
                PanelPressed,
                Focus,
                HudStatePattern.Underline);
        }

        if (selected)
        {
            return new HudStateVisual(
                PanelSelected,
                Focus,
                HudStatePattern.LeftRail);
        }

        if (hovered)
        {
            return new HudStateVisual(
                PanelHovered,
                Border,
                HudStatePattern.Outline);
        }

        return new HudStateVisual(
            PanelRaised,
            Border,
            HudStatePattern.None);
    }
}
