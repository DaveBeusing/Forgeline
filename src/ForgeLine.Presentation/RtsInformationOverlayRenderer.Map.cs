using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class RtsInformationOverlayRenderer
{
    private static readonly Vector4 GridColor = ForgeLineUiPalette.TextPrimary with { W = .16f }, GridText = ForgeLineUiPalette.TextPrimary with { W = .8f };
    private readonly MapChartLayer _chart;
    private HudRect _chartMap;

    /// <summary>The printed part of the map. It may still be painted in the background.</summary>
    public Task<MapChart>? Chart { get => _chart.Chart; set => _chart.Chart = value; }

    /// <summary>Lines and names of the squares. On a small map only every second or fourth line, so that the names have room.</summary>
    private void EmitMapGrid(in HudRect map, in AxisAlignedBounds world, float scale, int width, int height)
    {
        // The minimap is wider than high, so the squares of a square map are too.
        float across = MapGrid.SquareMeters(world) * map.Width / MathF.Max(1, world.Maximum.X - world.Minimum.X),
            down = MapGrid.SquareMeters(world) * map.Height / MathF.Max(1, world.Maximum.Z - world.Minimum.Z), size = 14 * scale;
        var (columns, rows) = MapGrid.Count(world);
        int step = 1;
        while (MathF.Min(across, down) * step < 24 * scale && step < Math.Max(columns, rows)) step *= 2;
        Span<char> name = stackalloc char[4];
        for (int column = 0; column < columns; column += step)
        {
            float x = map.X + column * across;
            if (column > 0) EmitQuad(x, map.Y, 1, map.Height, GridColor, width, height);
            name[0] = (char)('A' + column);
            _text.Add(name[..1], x + 2 * scale, map.Y, size, GridText, width, height, map.Right);
        }
        for (int row = 0; row < rows; row += step)
        {
            float y = map.Y + row * down;
            if (row == 0) continue;
            EmitQuad(map.X, y, map.Width, 1, GridColor, width, height);
            if (y + size * 1.3f > map.Bottom) continue;
            (row + 1).TryFormat(name, out int length, provider: System.Globalization.CultureInfo.InvariantCulture);
            _text.Add(name[..length], map.X + 2 * scale, y, size, GridText, width, height, map.Right);
        }
    }
}
