using System.Numerics;

namespace ForgeLine.Presentation;

/// <summary>The few shapes that the readouts are made of.</summary>
internal readonly record struct HudPainter(UiTextBatch Text, GameplayHudSkin Skin, int Width, int Height)
{
    internal void Quad(HudRect area, Vector4 color) => Skin.SymbolPlate(area, color);

    /// <summary>A line that gets a little smaller before it loses letters.</summary>
    internal void Line(ReadOnlySpan<char> words, float x, float y, float size, float room, Vector4 color, bool bold = false)
    {
        if (words.IsEmpty || room <= 1) return;
        float needed = UiFontMetrics.Default.Measure(words, size, bold), fitted = needed <= room ? size : Math.Clamp(size * room / needed * .99f, size * .75f, size);
        Text.Add(words, x, y + (size - fitted) * .5f, fitted, color, Width, Height, room, bold: bold);
    }

    internal void Number(double value, float x, float y, float size)
    {
        Span<char> text = stackalloc char[16];
        Line(text[..ReadoutFormat.Amount(text, value, 0, HudText.Language)], x, y, size, size * 3, ForgeLineUiPalette.TextSecondary);
    }

    internal void Bar(HudRect area, double share, CrewLevel level)
    {
        Quad(area, ForgeLineUiPalette.Border with { W = .8f });
        float filled = area.Width * (float)Math.Clamp(double.IsFinite(share) ? share : 0, 0, 1);
        if (filled > 0) Quad(area with { Width = filled }, level == CrewLevel.Calm ? ForgeLineUiPalette.TextPrimary : Color(level));
    }

    internal void Mark(CrewLevel level, float x, float y, float size)
    {
        if (level is CrewLevel.Calm or CrewLevel.Ready)
        {
            // A filled bar for a unit that can act, an empty one for a unit that waits.
            Quad(new(x, y, size, size), level == CrewLevel.Ready ? ForgeLineUiPalette.Ready : ForgeLineUiPalette.Border);
            if (level == CrewLevel.Calm) Quad(new(x + size * .2f, y + size * .2f, size * .6f, size * .6f), ForgeLineUiPalette.BackgroundDeep);
            return;
        }
        Span<(HudRect Area, Vector4 Color)> parts = stackalloc (HudRect, Vector4)[HudLevelMark.MaximumParts];
        foreach (var (area, color) in parts[..HudLevelMark.Create(level == CrewLevel.Warning ? HudAlertSeverity.Critical : HudAlertSeverity.Warning, x, y, size, 1, parts)]) Quad(area, color);
    }

    internal static Vector4 Color(CrewLevel level) => level switch
    {
        CrewLevel.Warning => GameplayHudVisualStyle.Critical,
        CrewLevel.Caution => GameplayHudVisualStyle.Warning,
        CrewLevel.Ready => ForgeLineUiPalette.Ready,
        _ => ForgeLineUiPalette.TextPrimary
    };
}
