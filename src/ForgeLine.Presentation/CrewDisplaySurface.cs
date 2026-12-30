using System.Globalization;
using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Where the parts of the crew display are. The drawing is on the left, the words and readouts are on the right.</summary>
internal readonly record struct CrewDisplayLayout(HudRect Bounds, float Scale, int Columns)
{
    internal const float DesignWidth = 780, DrawingWidth = 150, FieldWidth = 158, FieldHeight = 44, Top = 60, Padding = 10;
    internal const int Fields = CrewDisplay.MaximumFields;

    internal static CrewDisplayLayout Create(in GameplayHudLayout layout)
    {
        if (!layout.ShowsCrew || layout.SafeArea.IsEmpty || layout.View != HudViewMode.Full || layout.Minimap.IsEmpty) return default;
        float left = (layout.PageOpen ? layout.PageArea.Right : layout.SecondaryView.X + MathF.Min(layout.SecondaryView.Width, 440 * layout.GroupOverviewScale)) + layout.Gap, right = layout.Minimap.X - layout.Gap;
        float room = right - left, scale = MathF.Min(layout.Scale, 2);
        if (room <= 0) return default;
        // Two columns are the least that is still readable, so a very narrow place makes the display smaller instead.
        scale = MathF.Min(scale, room / (DrawingWidth + 3 * Padding + 2 * FieldWidth * .8f));
        // Larger letters are worth more than a single row, but the display stays below the middle of the screen.
        float height;
        int columns;
        while (true)
        {
            columns = Math.Clamp((int)((room / scale - DrawingWidth - 3 * Padding) / (FieldWidth * .8f)), 2, 4);
            height = (Top + (Fields + columns - 1) / columns * FieldHeight + Padding * .8f) * scale;
            if (height <= layout.SafeArea.Height * .245f || scale < .5f) break;
            scale *= .95f;
        }
        // Beside an open page the display is only of use if it stays readable.
        if (layout.PageOpen && scale < MathF.Min(layout.Scale, 1) * .85f) return default;
        float width = MathF.Min(room, MathF.Min(DesignWidth, DrawingWidth + 3 * Padding + columns * FieldWidth * 1.1f) * scale);
        float x = Math.Clamp((layout.ViewportWidth - width) * .5f, left, MathF.Max(left, right - width));
        return new(new(x, layout.SafeArea.Bottom - height, width, height), scale, columns);
    }

    internal HudRect Drawing => new(Bounds.X + Padding * Scale, Bounds.Y + Padding * Scale, DrawingWidth * Scale, Bounds.Height - 2 * Padding * Scale);
    internal HudRect Words => new(Bounds.X + (DrawingWidth + 2 * Padding) * Scale, Bounds.Y + 6 * Scale, Bounds.Width - (DrawingWidth + 3 * Padding) * Scale, (Top - 6) * Scale);

    internal HudRect Field(int index)
    {
        HudRect words = Words;
        float width = words.Width / Columns;
        return new(words.X + index % Columns * width, Bounds.Y + (Top + index / Columns * FieldHeight) * Scale, width - 12 * Scale, (FieldHeight - 1) * Scale);
    }

    /// <summary>One line of the table for several units. Line 0 has the captions.</summary>
    internal HudRect Row(int line)
    {
        float top = 29 * Scale, height = (Bounds.Height - top - 5 * Scale) / (CrewDisplay.MaximumRows + 1);
        return new(Bounds.X + Padding * Scale, Bounds.Y + top + line * height, Bounds.Width - 2 * Padding * Scale, height);
    }
}

/// <summary>Shows the selected unit as its crew sees it. It never takes input.</summary>
internal sealed class CrewDisplaySurface : IGameplayHudSurface
{
    private const float Caption = 14, Value = 17;
    private readonly UiTextBatch _text;
    private readonly GameplayHudSkin _skin;
    private PresentationSnapshot? _snapshot;
    private IReadOnlyCollection<EntityId>? _selected;
    private CultureInfo? _culture;
    private CrewDisplay? _display;
    private bool _disposed;

    public CrewDisplaySurface(IGraphicsDevice graphics, RuntimeAssetCatalog? assets)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        _text = new UiTextBatch(graphics);
        try { _skin = new GameplayHudSkin(graphics, assets, icons: true, portraits: true, mapSymbols: true, plans: true); }
        catch { _text.Dispose(); throw; }
    }

    public GameplayHudRegion Regions => GameplayHudRegion.GlobalOverlay;
    public UiTextDiagnostics TextDiagnostics => _text.Diagnostics;
    public GameplayHudSkinDiagnostics SkinDiagnostics => _skin.Diagnostics;
    public int LastRenderedVertexCount { get; private set; }

    public void ConfigureDisplay(TacticalDisplaySettings settings)
    {
        _text.HighContrast = settings.HighContrast;
        _skin.SymbolMode = settings.MapSymbols;
    }

    public void Render(in GameplayHudRenderContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LastRenderedVertexCount = 0;
        _text.Begin();
        _skin.Begin(context.Graphics, context.Layout.Scale);
        var layout = CrewDisplayLayout.Create(context.Layout);
        if (layout.Scale <= 0) return;
        var selected = context.InformationLayer.SelectedEntities;
        var culture = CultureInfo.CurrentUICulture;
        if (!ReferenceEquals(_snapshot, context.Snapshot) || !ReferenceEquals(_selected, selected) || !ReferenceEquals(_culture, culture))
            (_snapshot, _selected, _culture, _display) = (context.Snapshot, selected, culture, CrewDisplay.Create(context.Snapshot, selected));
        if (_display is not { } display) return;

        var painter = new Painter(_text, _skin, context.Graphics.Width, context.Graphics.Height);
        _skin.Panel(layout.Bounds, "panel.primary");
        if (display.Rows.Count > 0 || display.Others > 0) DrawTable(painter, display, layout);
        else DrawOne(painter, display, layout);
        _skin.FlushPanels(context.Graphics);
        _skin.FlushArtwork(context.Graphics);
        _text.Render(context.Graphics);
        LastRenderedVertexCount = _text.VertexCount + _skin.Vertices;
    }

    private static void DrawOne(in Painter paint, CrewDisplay display, in CrewDisplayLayout layout)
    {
        float s = layout.Scale;
        HudRect drawing = layout.Drawing, words = layout.Words;
        paint.Quad(new(drawing.Right + 5 * s, layout.Bounds.Y + 8 * s, MathF.Max(1, s), layout.Bounds.Height - 16 * s), GameplayHudVisualStyle.QuietBorder);
        if (display.Detail?.Soldiers is { } squad) DrawSquad(paint, display, drawing, s, squad.Standing, squad.All);
        else if (display.Unit.IsSpecified && UnitPlans.TryGet(display.Unit, out var plan)) DrawVehicle(paint, display, plan, drawing, s);
        else if (UnitPlans.TryGet(display.Building, out string building))
        {
            float side = MathF.Min(drawing.Width, drawing.Height);
            paint.Skin.Plan(building, new(drawing.X + drawing.Width * .5f, drawing.Y + drawing.Height * .5f), side, default, 0, ForgeLineUiPalette.TextPrimary);
        }
        else paint.Skin.Icon(display.Symbol, drawing.X + drawing.Width * .5f - 32 * s, drawing.Y + drawing.Height * .5f - 32 * s, 64 * s);

        paint.Skin.Icon(display.Symbol, words.X, words.Y, 22 * s);
        float subtitle = display.Subtitle.Length == 0 ? 0 : MathF.Min(words.Width * .45f, UiFontMetrics.Default.Measure(display.Subtitle, 15 * s) + 4 * s);
        paint.Line(display.Title, words.X + 30 * s, words.Y, 18 * s, words.Width - 36 * s - subtitle, ForgeLineUiPalette.TextPrimary, true);
        if (subtitle > 0) paint.Line(display.Subtitle, words.Right - subtitle, words.Y + 2 * s, 15 * s, subtitle, ForgeLineUiPalette.TextSecondary);
        float inside = DrawPassengers(paint, display.Detail, words, s);
        float mark = 14 * s, y = words.Y + 27 * s;
        paint.Mark(display.StatusLevel, words.X + 4 * s, y + 3 * s, mark);
        paint.Line(display.Status, words.X + 30 * s, y, 16 * s, words.Width - 36 * s - inside, Color(display.StatusLevel), true);

        for (int i = 0; i < display.Fields.Count; i++)
        {
            CrewField field = display.Fields[i];
            HudRect cell = layout.Field(i);
            paint.Line(field.Caption, cell.X, cell.Y, Caption * s, cell.Width, ForgeLineUiPalette.TextSecondary);
            paint.Line(field.Value, cell.X, cell.Y + 16 * s, Value * s, cell.Width, field.Level is CrewLevel.Caution or CrewLevel.Warning ? Color(field.Level) : ForgeLineUiPalette.TextPrimary, true);
            if (field.Share is { } share) paint.Bar(new(cell.X, cell.Y + 37 * s, cell.Width, MathF.Max(2, 3 * s)), share, field.Level);
        }
    }

    /// <summary>The front is at the top, with a bar and a number for the armour of every side. The turret turns as in the world.</summary>
    private static void DrawVehicle(in Painter paint, CrewDisplay display, in UnitPlans.Plan plan, HudRect area, float s)
    {
        ArmorProfileDefinition? armor = display.Detail?.Armor;
        // Turrets reach farther than the hull, so the field is larger than the place between the bars.
        float side = area.Height * 1.32f;
        var middle = new Vector2(area.X + area.Width * .5f, area.Y + area.Height * .5f);
        paint.Skin.Plan(plan.Hull, middle, side, default, 0, ForgeLineUiPalette.TextPrimary with { W = .85f });
        if (plan.Turret is { } turret) paint.Skin.Plan(turret, middle, side, plan.Pivot, display.Detail?.TurretYaw ?? 0, ForgeLineUiPalette.Own);
        if (armor is null) return;
        double most = Math.Max(armor.Front, Math.Max(armor.Side, armor.Rear));
        if (most <= 0) return;
        float number = 14 * s, line = number * 1.2f, length = area.Width * .30f;
        // A thicker bar is stronger armour.
        float Thick(double value) => MathF.Max(1, (float)(value / most) * 5 * s);
        var color = ForgeLineUiPalette.TextPrimary;
        float left = area.X + 28 * s, right = area.Right - 28 * s;
        paint.Quad(new(left + 6 * s, area.Y, right - left - 12 * s, Thick(armor.Front)), color);
        paint.Number(armor.Front, right - 4 * s, area.Y - 1 * s, number);
        paint.Quad(new(left + 6 * s, area.Bottom - Thick(armor.Rear), right - left - 12 * s, Thick(armor.Rear)), color);
        paint.Number(armor.Rear, right - 4 * s, area.Bottom - line, number);
        paint.Quad(new(left, middle.Y - length, Thick(armor.Side), length * 2), color);
        paint.Quad(new(right - Thick(armor.Side), middle.Y - length, Thick(armor.Side), length * 2), color);
        paint.Number(armor.Side, area.X, middle.Y - line * .5f, number);
        paint.Number(armor.Side, right + 5 * s, middle.Y - line * .5f, number);
    }

    /// <summary>Everyone of the squad stands in a row. Who is wounded is filled in part, and who has fallen stays dark.</summary>
    private static void DrawSquad(in Painter paint, CrewDisplay display, HudRect area, float s, int standing, int all)
    {
        float step = area.Width / Math.Max(all, 4), size = MathF.Min(step * 1.5f, area.Height * .62f);
        float x = area.X + (area.Width - step * all) * .5f, y = area.Y + (area.Height - size - 24 * s) * .5f;
        double share = display.Detail is { MaximumHealth: > 0 } detail ? detail.Health / detail.MaximumHealth * all : standing;
        for (int i = 0; i < all; i++)
        {
            var body = new HudRect(x + i * step + (step - size) * .5f, y, size, size);
            float fit = i < standing ? (float)Math.Clamp(share - i, .12, 1) : 0;
            paint.Skin.Soldier(body, fit, fit < .98f ? ForgeLineUiPalette.Warning : ForgeLineUiPalette.TextPrimary, ForgeLineUiPalette.TextDisabled with { W = .45f });
            // The first soldier leads the squad and serves its weapon.
            float sign = 18 * s;
            var place = new HudRect(x + i * step + (step - sign) * .5f, y + size + 4 * s, sign, sign);
            paint.Skin.Sign(i == 0 ? display.Symbol : RtsUiIcon.SymbolInfantry, place, i < standing ? ForgeLineUiPalette.Own : ForgeLineUiPalette.TextDisabled);
        }
    }

    /// <summary>The places of a carrier at the right of the status, each with its squad and how many of it still stand.</summary>
    private static float DrawPassengers(in Painter paint, CrewDetail? detail, HudRect words, float s)
    {
        if (detail is not { PassengerPlaces: > 0 }) return 0;
        const float Place = 62;
        int places = Math.Min(detail.PassengerPlaces, 4);
        string caption = HudText.Get("Crew.Inside");
        float label = UiFontMetrics.Default.Measure(caption, 14 * s) + 8 * s, width = label + places * Place * s, x = words.Right - width, y = words.Y + 26 * s;
        paint.Line(caption, x, y + 2 * s, 14 * s, label, ForgeLineUiPalette.TextSecondary);
        Span<char> text = stackalloc char[8];
        for (int i = 0; i < places; i++)
        {
            float left = x + label + i * Place * s;
            if (i >= detail.Passengers.Count) { paint.Line("–", left + 8 * s, y, 16 * s, 40 * s, ForgeLineUiPalette.TextDisabled); continue; }
            CrewPassenger squad = detail.Passengers[i];
            paint.Skin.Icon(MapSymbolCatalog.Unit(squad.Unit), left, y - 1 * s, 22 * s);
            text.TryWrite(CultureInfo.InvariantCulture, $"{squad.Standing}/{squad.Soldiers}", out int length);
            paint.Line(text[..length], left + 26 * s, y + 1 * s, 15 * s, 34 * s, squad.Standing < squad.Soldiers ? ForgeLineUiPalette.Warning : ForgeLineUiPalette.TextPrimary, true);
        }
        return width + 8 * s;
    }

    private static void DrawTable(in Painter paint, CrewDisplay display, in CrewDisplayLayout layout)
    {
        float s = layout.Scale;
        paint.Line(display.Title, layout.Bounds.X + 12 * s, layout.Bounds.Y + 5 * s, 18 * s, layout.Bounds.Width - 24 * s, ForgeLineUiPalette.TextPrimary, true);
        // Shares of the width at which the columns begin.
        ReadOnlySpan<float> starts = [0, .34f, .43f, .66f, .83f, 1];
        ReadOnlySpan<string> captions = ["Crew.Type", "Crew.Number", "Crew.Health", "Crew.Shots", "Crew.Fuel"];
        HudRect head = layout.Row(0);
        float size = MathF.Min(16 * s, head.Height * .80f), small = MathF.Min(14 * s, head.Height * .74f);
        for (int i = 0; i < captions.Length; i++)
            paint.Line(HudText.Get(captions[i]), head.X + starts[i] * head.Width, head.Y, small, (starts[i + 1] - starts[i]) * head.Width - 8 * s, ForgeLineUiPalette.TextSecondary);
        paint.Quad(new(head.X, head.Bottom - 1, head.Width, MathF.Max(1, s)), GameplayHudVisualStyle.QuietBorder);
        Span<char> text = stackalloc char[24];
        for (int i = 0; i < display.Rows.Count; i++)
        {
            CrewRow row = display.Rows[i];
            HudRect line = layout.Row(i + 1);
            float symbol = line.Height * .96f;
            paint.Skin.Icon(row.Symbol, line.X, line.Y + (line.Height - symbol) * .5f, symbol);
            paint.Line(row.Name, line.X + symbol + 8 * s, line.Y, size, starts[1] * line.Width - symbol - 16 * s, ForgeLineUiPalette.TextPrimary);
            paint.Line(text[..ReadoutFormat.Amount(text, row.Count, 0, HudText.Language)], line.X + starts[1] * line.Width, line.Y, size, 60 * s, ForgeLineUiPalette.TextPrimary, true);
            Share(paint, row.Health, 2, line, starts, .5, .25, row.HasWeakest ? row.Weakest : null);
            Share(paint, row.Ammunition, 3, line, starts, .35, .1, null);
            Share(paint, row.Fuel, 4, line, starts, .35, .1, null);
        }
        if (display.Others > 0)
        {
            HudRect line = layout.Row(display.Rows.Count + 1);
            int length = ReadoutFormat.Amount(text, display.Others, 0, HudText.Language);
            text[length++] = ' ';
            string words = HudText.Get("Crew.Others");
            words.CopyTo(text[length..]);
            paint.Line(text[..(length + words.Length)], line.X + 4 * s, line.Y, size, line.Width, ForgeLineUiPalette.TextSecondary);
        }

        void Share(in Painter paint, double? share, int column, HudRect line, ReadOnlySpan<float> starts, double caution, double warning, double? weakest)
        {
            float x = line.X + starts[column] * line.Width, width = (starts[column + 1] - starts[column]) * line.Width - 14 * s;
            if (share is not { } value) { paint.Line("–", x, line.Y, size, width, ForgeLineUiPalette.TextDisabled); return; }
            CrewLevel level = value <= warning ? CrewLevel.Warning : value <= caution ? CrewLevel.Caution : CrewLevel.Calm;
            Span<char> number = stackalloc char[16];
            paint.Line(number[..ReadoutFormat.Percent(number, value, HudText.Language)], x, line.Y, size, 48 * s, level == CrewLevel.Calm ? ForgeLineUiPalette.TextPrimary : Color(level));
            float mark = line.Height * .62f, before = column == 2 ? 52 * s + mark : 50 * s;
            var bar = new HudRect(x + before, line.Y + line.Height * .5f - 2 * s, MathF.Max(8, width - before), MathF.Max(3, 4 * s));
            paint.Bar(bar, value, level);
            if (weakest is not { } lowest) return;
            // A mark on the bar and the level sign show the worst unit of the whole selection.
            float place = bar.X + bar.Width * (float)Math.Clamp(lowest, 0, 1);
            paint.Quad(new(place - s, bar.Y - 4 * s, MathF.Max(2, 2 * s), bar.Height + 8 * s), ForgeLineUiPalette.Warning);
            paint.Mark(lowest <= warning ? CrewLevel.Warning : CrewLevel.Caution, bar.X - mark - 3 * s, line.Y + (line.Height - mark) * .5f, mark);
        }
    }

    private static Vector4 Color(CrewLevel level) => level switch
    {
        CrewLevel.Warning => GameplayHudVisualStyle.Critical,
        CrewLevel.Caution => GameplayHudVisualStyle.Warning,
        CrewLevel.Ready => ForgeLineUiPalette.Ready,
        _ => ForgeLineUiPalette.TextPrimary
    };

    public void Dispose()
    {
        if (_disposed) return;
        _skin.Dispose();
        _text.Dispose();
        _disposed = true;
    }

    /// <summary>The few shapes that the display is made of.</summary>
    private readonly record struct Painter(UiTextBatch Text, GameplayHudSkin Skin, int Width, int Height)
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
    }
}
