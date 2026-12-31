using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Shows beside the pointer what a shot would do, or what a fire mission needs and whom it endangers.</summary>
internal sealed class AimReadoutSurface : IGameplayHudSurface
{
    internal const float Width = 300, Header = 30, Row = 21, Note = 22, Padding = 9;
    private readonly UiTextBatch _text;
    private readonly GameplayHudSkin _skin;
    private bool _disposed;

    public AimReadoutSurface(IGraphicsDevice graphics, RuntimeAssetCatalog? assets)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        _text = new UiTextBatch(graphics);
        try { _skin = new GameplayHudSkin(graphics, assets, icons: true, mapSymbols: true); }
        catch { _text.Dispose(); throw; }
    }

    public GameplayHudRegion Regions => GameplayHudRegion.GlobalOverlay;
    public UiTextDiagnostics TextDiagnostics => _text.Diagnostics;
    public GameplayHudSkinDiagnostics SkinDiagnostics => _skin.Diagnostics;
    public int LastRenderedVertexCount { get; private set; }
    internal HudRect LastBounds { get; private set; }

    public void ConfigureDisplay(TacticalDisplaySettings settings)
    {
        _text.HighContrast = settings.HighContrast;
        _skin.SymbolMode = settings.MapSymbols;
    }

    /// <summary>The readout for this frame. A fire mission is shown in every view, because it may hurt own units.</summary>
    internal static AimReadout? Resolve(in GameplayHudRenderContext context)
    {
        if (context.Snapshot.PlayerExperience is not { IsMatchComplete: false } || context.InformationLayer.IsDragSelecting) return null;
        TacticalTargetingView targeting = context.TacticalTargeting;
        if (targeting.Mode == TacticalTargetingMode.FireMission)
        {
            Vector3 place;
            if (targeting.HasPointerTarget || targeting.ContactPosition.HasValue) place = targeting.MissionTarget;
            else if (context.InformationLayer.MinimapPointerWorldValid) place = MinimapTarget(context, targeting.Smoke);
            else return null;
            return FireMissionPlan.Create(context.Snapshot, place, targeting.RequestedRounds, targeting.Smoke) is { } plan ? AimReadout.OfMission(plan, context.WorldBounds) : null;
        }
        if (context.Layout.View == HudViewMode.Hidden) return null;
        return AimReadout.OfTarget(context.Snapshot, AimReadout.Target(context.Snapshot, context.HoverTooltip, targeting));
    }

    // A click on the small map follows a contact in the same way.
    private static Vector3 MinimapTarget(in GameplayHudRenderContext context, bool smoke)
    {
        Vector3 place = context.InformationLayer.MinimapPointerWorldTarget;
        if (!smoke && RtsMinimapInteractionController.TryPickContact(context.Snapshot.Intelligence, place, context.WorldBounds, context.Layout, out var key))
            foreach (var contact in context.Snapshot.Intelligence!.Contacts.Each()) if (contact.ContactKey == key) return contact.LastKnownPosition;
        return place;
    }

    public void Render(in GameplayHudRenderContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LastRenderedVertexCount = 0;
        LastBounds = default;
        _text.Begin();
        _skin.Begin(context.Graphics, context.Layout.Scale);
        if (!context.InformationLayer.HasPointer || context.Graphics.Width <= 0 || context.Graphics.Height <= 0 || Resolve(context) is not { } readout) return;
        float text = context.HoverTooltip.TextScale > 0 ? context.HoverTooltip.TextScale : 1, s = context.Layout.Scale * text;
        var safe = context.Layout.SafeArea;
        var font = UiFontMetrics.Default;
        int notes = readout.Note.Length == 0 ? 0 : (int)MathF.Ceiling(font.Measure(readout.Note, 14) / ((Width - 2 * Padding - 22) * .96f));
        notes = Math.Min(notes, 3);
        float height = Header + readout.Lines.Count * Row + notes * (Note - 4) + (notes > 0 ? 8 : 0) + Padding;
        s = MathF.Min(s, MathF.Min(safe.Width / Width, safe.Height * .45f / height));
        if (!(s > 0)) return;
        HudRect bounds = HoverTooltipPlacement.Resolve(context.InformationLayer.PointerPosition, context.Layout, Width * s, height * s);
        if (bounds.IsEmpty) return;
        s = MathF.Min(s, bounds.Height / height);
        LastBounds = bounds;
        var paint = new HudPainter(_text, _skin, context.Graphics.Width, context.Graphics.Height);
        _skin.Panel(bounds, "panel.tooltip");
        float x = bounds.X + Padding * s, y = bounds.Y + 5 * s, width = bounds.Width - 2 * Padding * s;
        if (readout.Effect.HasValue && MapSymbolCatalog.IsSymbol(readout.Symbol) && _skin.SymbolMode != MapSymbolMode.Pictures)
            _skin.Symbol(x, y, 20 * s, MapSide.Enemy, readout.Symbol, ForgeLineUiPalette.Enemy);
        else _skin.Icon(readout.Symbol, x, y, 20 * s);
        paint.Line(readout.Title, x + 26 * s, y + 1 * s, 16 * s, width - 26 * s, ForgeLineUiPalette.TextPrimary, true);
        y = bounds.Y + Header * s;
        for (int i = 0; i < readout.Lines.Count; i++, y += Row * s)
        {
            AimLine line = readout.Lines[i];
            float right = width * .55f, value = x + right;
            paint.Line(line.Caption, x, y + 1 * s, 14 * s, right - 6 * s, ForgeLineUiPalette.TextSecondary);
            if (i == readout.Lines.Count - 1 && readout.Effect is { } marks)
            {
                for (int mark = 0; mark < 3; mark++)
                    paint.Quad(new(value + mark * 9 * s, y + 4 * s, 6 * s, 11 * s), mark < marks ? HudPainter.Color(line.Level) : ForgeLineUiPalette.Border);
                value += 32 * s;
            }
            paint.Line(line.Value, value, y, 15 * s, bounds.Right - Padding * s - value, HudPainter.Color(line.Level), true);
        }
        if (notes > 0)
        {
            y += 4 * s;
            paint.Mark(readout.NoteLevel, x, y + 2 * s, 14 * s);
            Wrap(paint, readout.Note, x + 22 * s, y, 14 * s, width - 22 * s, (Note - 4) * s, notes, HudPainter.Color(readout.NoteLevel));
        }
        _skin.FlushPanels(context.Graphics);
        _skin.FlushArtwork(context.Graphics);
        _text.Render(context.Graphics);
        LastRenderedVertexCount = _text.VertexCount + _skin.Vertices;
    }

    private static void Wrap(in HudPainter paint, ReadOnlySpan<char> words, float x, float y, float size, float room, float leading, int lines, Vector4 color)
    {
        for (int line = 0; line < lines && !words.IsEmpty; line++, y += leading)
        {
            int end = words.Length;
            while (line < lines - 1 && UiFontMetrics.Default.Measure(words[..end], size) > room && words[..end].LastIndexOf(' ') is > 0 and int space) end = space;
            paint.Line(words[..end], x, y, size, room, color);
            words = words[end..].TrimStart();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _skin.Dispose();
        _text.Dispose();
        _disposed = true;
    }
}
