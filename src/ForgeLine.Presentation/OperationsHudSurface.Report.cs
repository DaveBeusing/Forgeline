using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

internal sealed partial class OperationsHudSurface
{
    private MatchReportText? _report;
    private (string[] Text, float Width, float Size)[] _reasonLines = [];
    private MapChartLayer? _chart;
    private HudRect _chartPlace;
    // Everything from here on lies above the printed map.
    private int _aboveChart;

    /// <summary>The printed part of the map for the report. It may still be painted in the background.</summary>
    internal Task<MapChart>? Chart { get; set; }

    /// <summary>The after-action report: the course on the map, the strength of both sides, the losses, the economy and what explains the result.</summary>
    private void RenderReport(in GameplayHudRenderContext context, in MatchDebriefView view, MatchDebriefSummary report)
    {
        if (!ReferenceEquals(_report?.Report, report) || !ReferenceEquals(_report.Culture, System.Globalization.CultureInfo.CurrentUICulture))
        {
            _report = new(report);
            _reasonLines = new (string[], float, float)[_report.Reasons.Length];
        }
        MatchReportText words = _report;
        MatchHistory history = report.History!;
        HudRect panel = MatchDebriefLayout.Panel(context.Layout, report: true);
        float s = _scale = MatchDebriefLayout.Scale(context.Layout, report: true);
        if (panel.IsEmpty || s <= 0) return;
        _bounds = panel; _panelOpacity = 1; _panelText = true; LastPanelTextSize = MathF.Max(14, 14 * s);
        float small = LastPanelTextSize;
        if (!_skin.Panel(panel, "panel.primary", 1)) Quad(panel, GameplayHudVisualStyle.PanelBackground with { W = 1 });

        float right = Head("AAR", At(16, 12, 0, 0), 24 * s);
        Vector4 result = report.Outcome switch { MatchDebriefOutcome.Victory => ForgeLineUiPalette.Ready, MatchDebriefOutcome.Defeat => ForgeLineUiPalette.Critical, _ => GameplayHudVisualStyle.TextPrimary };
        Write(words.Result, right + 12 * s, panel.Y + 8 * s, 24 * s, result, 420 * s, true);
        Write(words.Duration, panel.X + 460 * s, panel.Y + 15 * s, 16 * s, GameplayHudVisualStyle.TextSecondary, 360 * s);
        if (view.SavedReport is null) Write(words.Commander, panel.X + 848 * s, panel.Y + 15 * s, 16 * s, GameplayHudVisualStyle.TextSecondary, 376 * s, alignment: UiTextAlignment.Right);
        else Write(HudText.Get("Debrief.SavedReport"), panel.X + 848 * s, panel.Y + 15 * s, 16 * s, GameplayHudVisualStyle.Warning, 376 * s, alignment: UiTextAlignment.Right);

        // The strength of both sides over the time.
        HudRect box = Pane("STR", "Debrief.Strength", 452, 56, 380, 160);
        Legend(box);
        var plot = new HudRect(box.X + 14 * s, box.Y + 44 * s, box.Width - 28 * s, box.Height - 72 * s);
        for (int i = 0; i <= 4; i++) Quad(new(plot.X, plot.Y + plot.Height * i / 4, plot.Width, MathF.Max(1, s)), GameplayHudVisualStyle.QuietBorder);
        ulong first = report.StartedAtTick, span = Math.Max(1, (report.ResultAtTick ?? report.ObservedThroughTick) - first);
        for (int side = 0; side < 2; side++)
            for (int i = 1; i < history.Samples.Count; i++)
                Stroke(Sample(history.Samples[i - 1], side == 0), Sample(history.Samples[i], side == 0), 2 * s, side == 0 ? ForgeLineUiPalette.Own : ForgeLineUiPalette.Enemy);
        // A battle on the map stands with its number at its time.
        for (int i = 0; i < history.Battles.Count; i++)
        {
            float x = plot.X + plot.Width * Math.Clamp((history.Battles[i].FirstTick - Math.Min(first, history.Battles[i].FirstTick)) / (float)span, 0, 1);
            Quad(new(x, plot.Y, MathF.Max(1, s), plot.Height), ForgeLineUiPalette.Edge with { W = .5f });
            Write(words.Battles[i].Number, x + 2 * s, plot.Y - 2 * s, small, GameplayHudVisualStyle.TextSecondary, 20 * s);
        }
        for (int i = 0; i < 3; i++)
            Write(words.Times[i], plot.X + plot.Width * i / 2 - (i == 0 ? 0 : i == 1 ? 40 * s : 80 * s), plot.Bottom + 4 * s, small, GameplayHudVisualStyle.TextSecondary, 80 * s,
                alignment: i == 0 ? UiTextAlignment.Left : i == 1 ? UiTextAlignment.Center : UiTextAlignment.Right);

        // Losses and economy: both sides beside each other.
        box = Pane("LOS", "Debrief.Losses", 452, 228, 380, 248);
        Legend(box);
        if (history.Groups is null) Pairs(box, words.Losses);
        else Groups(box, words.Groups);
        box = Pane("ECO", "Debrief.Economy", 848, 268, 376, 208);
        Pairs(box, words.Economy);

        box = Pane("WHY", "Debrief.Reasons", 848, 56, 376, 200);
        float y = box.Y + 38 * s, size = MathF.Max(14, 15 * s);
        for (int i = 0; i < words.Reasons.Length; i++)
        {
            float width = box.Width - 44 * s;
            if (_reasonLines[i].Text is null || _reasonLines[i].Width != width || _reasonLines[i].Size != size)
                _reasonLines[i] = (UiFontMetrics.Default.Wrap(words.Reasons[i], width, size), width, size);
            Quad(new(box.X + 14 * s, y + size * .45f, 6 * s, 6 * s), GameplayHudVisualStyle.Focus);
            foreach (string line in _reasonLines[i].Text)
            {
                if (y + size * 1.3f > box.Bottom) break;
                Write(line, box.X + 30 * s, y, size, i == 0 ? GameplayHudVisualStyle.TextPrimary : GameplayHudVisualStyle.TextSecondary, width);
                y += size * 1.28f;
            }
            y += 4 * s;
        }

        // The battles by their numbers.
        box = Pane("BAT", "Debrief.Battles", 452, 488, 772, 120);
        if (words.Battles.Length == 0) Write(HudText.Get("Debrief.NoBattles"), box.X + 14 * s, box.Y + 40 * s, small, GameplayHudVisualStyle.TextSecondary, box.Width - 28 * s);
        for (int i = 0; i < words.Battles.Length; i++)
        {
            var battle = words.Battles[i];
            float x = box.X + (14 + i / 3 * 379) * s, top = box.Y + (36 + i % 3 * 26) * s;
            Badge(battle, new(x, top, 20 * s, 20 * s));
            Write(battle.Time, x + 28 * s, top + 1 * s, small, GameplayHudVisualStyle.TextPrimary, 60 * s);
            Write(battle.Place, x + 90 * s, top + 1 * s, small, GameplayHudVisualStyle.TextPrimary, 44 * s);
            Write(battle.Losses, x + 136 * s, top + 1 * s, small, GameplayHudVisualStyle.TextSecondary, 232 * s);
        }

        if (view.Feedback.Length > 0) Write(HudText.Menu(view.Feedback), panel.X + 16 * s, panel.Y + 616 * s, small, GameplayHudVisualStyle.TextPrimary, panel.Width - 32 * s);
        DebriefControl(context.Layout, view, 0, "RETURN TO MENU / ESC", report: true);
        DebriefControl(context.Layout, view, 1, "RESTART / R", report: true);
        DebriefControl(context.Layout, view, 5, "SAVE CURRENT", (view with { SavedReport = null }).Resolve(context.Snapshot) is not null, report: true);
        DebriefControl(context.Layout, view, 6, "LOAD SAVED", report: true);
        DebriefControl(context.Layout, view, 7, "CURRENT", view.SavedReport is not null, report: true);
        DebriefControl(context.Layout, view, 8, "EVENT LOG", report: true);

        // The map comes last, because its marks lie above the printed sheet.
        box = Pane("MAP", "Debrief.Course", 16, 56, 420, 552);
        float room = MathF.Min(box.Width - 20 * s, box.Height - 78 * s), unit = MathF.Min(room / history.WidthMeters, room / history.DepthMeters);
        float across = MathF.Floor(history.WidthMeters * unit), down = MathF.Floor(history.DepthMeters * unit);
        var map = new HudRect(MathF.Round(box.X + (box.Width - across) / 2), MathF.Round(box.Y + 40 * s), across, down);
        Quad(new(map.X - 1, map.Y - 1, map.Width + 2, map.Height + 2), GameplayHudVisualStyle.Border);
        Quad(map, ForgeLineUiPalette.BackgroundDeep);
        // The sheet belongs to the present map. A saved report can come from another one.
        bool known = view.SavedReport is null || context.Snapshot.MatchDebrief?.Scenario == report.Scenario;
        if (known && Chart is { IsCompletedSuccessfully: true })
        {
            (_chart ??= new(_graphics)).Chart = Chart;
            _chartPlace = map;
            _aboveChart = _count;
        }
        else Write(HudText.Get("Debrief.NoMap"), map.X + 8 * s, map.Bottom - 24 * s, small, GameplayHudVisualStyle.TextSecondary, map.Width - 16 * s);
        var world = new ForgeLine.World.AxisAlignedBounds(Vector3.Zero, new(history.WidthMeters, 1, history.DepthMeters));
        var (columns, rows) = MapGrid.Count(world);
        float cellX = MapGrid.SquareMeters(world) * unit, cellZ = cellX;
        int step = 1;
        while (cellX * step < 40 * s && step < Math.Max(columns, rows)) step *= 2;
        Span<char> name = stackalloc char[4];
        for (int column = 0; column < columns; column += step)
        {
            float x = map.X + column * cellX;
            if (column > 0) Quad(new(MathF.Round(x), map.Y, 1, map.Height), ForgeLineUiPalette.Edge with { W = .22f });
            name[0] = (char)('A' + column);
            if (x + 14 * s < map.Right) Write(name[..1], x + 3 * s, map.Y + 1, small, GameplayHudVisualStyle.TextSecondary, 20 * s);
        }
        for (int row = step; row < rows; row += step)
        {
            float line = map.Y + row * cellZ;
            Quad(new(map.X, MathF.Round(line), map.Width, 1), ForgeLineUiPalette.Edge with { W = .22f });
            (row + 1).TryFormat(name, out int length, provider: System.Globalization.CultureInfo.InvariantCulture);
            if (line + small * 1.3f < map.Bottom) Write(name[..length], map.X + 3 * s, line + 1, small, GameplayHudVisualStyle.TextSecondary, 24 * s);
        }
        for (int i = 0; i < history.Battles.Count; i++)
        {
            float side = 24 * s;
            Badge(words.Battles[i], new(Math.Clamp(map.X + history.Battles[i].X * unit - side / 2, map.X, map.Right - side), Math.Clamp(map.Y + history.Battles[i].Z * unit - side / 2, map.Y, map.Bottom - side), side, side));
        }
        Write(HudText.Get("Debrief.CourseNote"), box.X + 12 * s, map.Bottom + 8 * s, small, GameplayHudVisualStyle.TextSecondary, box.Width - 24 * s);
        Write(HudText.Get("Debrief.CourseWon"), box.X + 12 * s, map.Bottom + 30 * s, small, ForgeLineUiPalette.Own, box.Width - 24 * s);
        Write(HudText.Get("Debrief.CourseLost"), box.X + 12 * s, map.Bottom + 52 * s, small, ForgeLineUiPalette.Enemy, box.Width - 24 * s);
        _bounds = panel;

        HudRect At(float x, float top, float width, float height) => new(panel.X + x * s, panel.Y + top * s, width * s, height * s);
        Vector2 Sample(MatchHistorySample sample, bool own) => new(plot.X + plot.Width * Math.Clamp((sample.Tick - Math.Min(first, sample.Tick)) / (float)span, 0, 1),
            plot.Bottom - plot.Height * (float)((own ? sample.Own : sample.Enemy) / words.Strongest));
        HudRect Pane(string code, string title, float x, float top, float width, float height)
        {
            HudRect area = At(x, top, width, height);
            if (!_skin.Panel(area, "panel.inset", 1)) Quad(area, GameplayHudVisualStyle.PanelRaised);
            float end = Head(code, new(area.X + 10 * s, area.Y + 8 * s, 0, 0), 20 * s);
            Write(HudText.Get(title), end + 8 * s, area.Y + 8 * s, 15 * s, GameplayHudVisualStyle.TextPrimary, area.Right - end - 16 * s, true);
            return area;
        }
        float Head(string code, HudRect place, float height)
        {
            float letters = height * .62f, width = UiFontMetrics.Default.Measure(code, letters, true) + height * .6f;
            Quad(new(place.X, place.Y, width, height), GameplayHudVisualStyle.Focus);
            Write(code, place.X, place.Y + height * .1f, letters, GameplayHudVisualStyle.TextInverse, width, true, UiTextAlignment.Center);
            return place.X + width;
        }
        void Legend(HudRect area)
        {
            for (int i = 0; i < 2; i++)
            {
                float x = area.Right - (i == 0 ? 172 : 88) * s;
                Quad(new(x, area.Y + 13 * s, 10 * s, 10 * s), i == 0 ? ForgeLineUiPalette.Own : ForgeLineUiPalette.Enemy);
                Write(HudText.Get(i == 0 ? "Debrief.You" : "Debrief.Enemy"), x + 15 * s, area.Y + 9 * s, small, GameplayHudVisualStyle.TextSecondary, 64 * s);
            }
        }
        void Pairs(HudRect area, MatchReportText.Pair[] pairs)
        {
            for (int i = 0; i < pairs.Length; i++)
            {
                float top = area.Y + (38 + i * 27) * s, bar = area.X + 148 * s, wide = 100 * s;
                Write(pairs[i].Name, area.X + 14 * s, top, small, GameplayHudVisualStyle.TextSecondary, 132 * s);
                Quad(new(bar, top + 1 * s, MathF.Max(1, wide * Math.Clamp(pairs[i].OwnShare, 0, 1)), 8 * s), ForgeLineUiPalette.Own);
                Quad(new(bar, top + 11 * s, MathF.Max(1, wide * Math.Clamp(pairs[i].EnemyShare, 0, 1)), 8 * s), ForgeLineUiPalette.Enemy);
                Write(pairs[i].Own, area.Right - 128 * s, top, small, ForgeLineUiPalette.Own, 56 * s, alignment: UiTextAlignment.Right);
                Write(pairs[i].Enemy, area.Right - 68 * s, top, small, ForgeLineUiPalette.Enemy, 56 * s, alignment: UiTextAlignment.Right);
            }
        }
        void Groups(HudRect area, MatchReportText.GroupRow[] groups)
        {
            Write(HudText.Get("Debrief.GroupLost"), area.Right - 228 * s, area.Y + 36 * s, small, GameplayHudVisualStyle.TextSecondary, 84 * s, alignment: UiTextAlignment.Right);
            Write(HudText.Get("Debrief.GroupDamage"), area.Right - 138 * s, area.Y + 36 * s, small, GameplayHudVisualStyle.TextSecondary, 126 * s, alignment: UiTextAlignment.Right);
            for (int i = 0; i < groups.Length; i++)
            {
                float top = area.Y + (56 + i * 21) * s;
                if (i % 2 == 0) Quad(new(area.X + 8 * s, top - 1 * s, area.Width - 16 * s, 21 * s), GameplayHudVisualStyle.PanelRaised with { W = .5f });
                Write(groups[i].Name, area.X + 14 * s, top, small, GameplayHudVisualStyle.TextPrimary, 136 * s);
                Write(groups[i].OwnLosses, area.Right - 228 * s, top, small, ForgeLineUiPalette.Own, 40 * s, alignment: UiTextAlignment.Right);
                Write(groups[i].EnemyLosses, area.Right - 184 * s, top, small, ForgeLineUiPalette.Enemy, 40 * s, alignment: UiTextAlignment.Right);
                Write(groups[i].OwnDamage, area.Right - 138 * s, top, small, ForgeLineUiPalette.Own, 62 * s, alignment: UiTextAlignment.Right);
                Write(groups[i].EnemyDamage, area.Right - 74 * s, top, small, ForgeLineUiPalette.Enemy, 62 * s, alignment: UiTextAlignment.Right);
            }
        }
        void Badge(in MatchReportText.Battle battle, HudRect place)
        {
            Quad(new(place.X - 1, place.Y - 1, place.Width + 2, place.Height + 2), ForgeLineUiPalette.BackgroundDeep);
            Quad(place, battle.Won ? ForgeLineUiPalette.Own : ForgeLineUiPalette.Enemy);
            float letters = place.Height * .74f;
            Write(battle.Number, place.X, place.Y + (place.Height - letters * 1.25f) / 2, letters, GameplayHudVisualStyle.TextInverse, place.Width, true, UiTextAlignment.Center);
        }
    }

    private void Write(ReadOnlySpan<char> text, float x, float y, float size, Vector4 color, float width, bool bold = false, UiTextAlignment alignment = UiTextAlignment.Left) =>
        _text.Add(text, x, y, size, color, _width, _height, MathF.Max(1, width), bold, alignment);

    private void Stroke(Vector2 from, Vector2 to, float width, Vector4 color)
    {
        if (_count > MaxVertices - 6) return;
        Vector2 along = to - from;
        if (along.LengthSquared() < .0001f) return;
        Vector2 half = Vector2.Normalize(new(-along.Y, along.X)) * MathF.Max(1.2f, width) / 2;
        Vector2 a = Clip(from + half), b = Clip(to + half), c = Clip(to - half), d = Clip(from - half);
        _vertices[_count++] = new(a, color); _vertices[_count++] = new(b, color); _vertices[_count++] = new(c, color);
        _vertices[_count++] = new(a, color); _vertices[_count++] = new(c, color); _vertices[_count++] = new(d, color);
        Vector2 Clip(Vector2 pixel) => new(pixel.X / _width * 2 - 1, 1 - pixel.Y / _height * 2);
    }
}
