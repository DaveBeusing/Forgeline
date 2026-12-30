using System.Numerics;

namespace ForgeLine.Presentation;

/// <summary>The marks of the three levels. Red square, yellow triangle or white ring: every level has a shape of its own.</summary>
internal static class HudLevelMark
{
    internal const int MaximumParts = 48;

    internal static Vector4 Color(HudAlertSeverity severity) => severity switch
    {
        HudAlertSeverity.Critical => GameplayHudVisualStyle.Critical,
        HudAlertSeverity.Warning => GameplayHudVisualStyle.Warning,
        _ => ForgeLineUiPalette.TextPrimary
    };

    /// <summary>Fills in the coloured rectangles of the mark and returns their number.</summary>
    internal static int Create(HudAlertSeverity severity, float x, float y, float size, float alpha, Span<(HudRect Area, Vector4 Color)> parts)
    {
        int count = 0;
        var color = Color(severity) with { W = alpha };
        var dark = ForgeLineUiPalette.BackgroundDeep with { W = alpha };
        float line = MathF.Max(1, size * .14f);
        if (severity == HudAlertSeverity.Critical)
        {
            parts[count++] = (new(x, y, size, size), color);
            parts[count++] = (new(x + (size - line) * .5f, y + size * .18f, line, size * .4f), dark);
            parts[count++] = (new(x + (size - line) * .5f, y + size * .7f, line, line), dark);
        }
        else if (severity == HudAlertSeverity.Warning)
        {
            int rows = Math.Clamp((int)MathF.Round(size), 5, MaximumParts - 2);
            for (int i = 0; i < rows; i++)
            {
                float part = size * (i + 1) / rows;
                parts[count++] = (new(x + (size - part) * .5f, y + size * i / rows, part, size / rows + .3f), color);
            }
            parts[count++] = (new(x + (size - line) * .5f, y + size * .4f, line, size * .28f), dark);
            parts[count++] = (new(x + (size - line) * .5f, y + size * .78f, line, line), dark);
        }
        else
        {
            float corner = size * .28f;
            parts[count++] = (new(x + corner, y, size - 2 * corner, line), color);
            parts[count++] = (new(x + corner, y + size - line, size - 2 * corner, line), color);
            parts[count++] = (new(x, y + corner, line, size - 2 * corner), color);
            parts[count++] = (new(x + size - line, y + corner, line, size - 2 * corner), color);
            for (int side = 0; side < 4; side++)
                parts[count++] = (new(side % 2 == 0 ? x + corner * .4f : x + size - corner * .4f - line, side < 2 ? y + corner * .4f : y + size - corner * .4f - line,
                    line, line), color);
            parts[count++] = (new(x + (size - line) * .5f, y + size * .42f, line, size * .32f), color);
            parts[count++] = (new(x + (size - line) * .5f, y + size * .24f, line, line), color);
        }
        return count;
    }
}
