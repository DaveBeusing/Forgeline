using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

public sealed partial class FrontendOverlayRenderer
{
    private static readonly Dictionary<string,string> SkinIds = new[] {
        "panel.primary", "panel.dialog", "panel.inset", "panel.banner", "panel.compact",
        "control.button", "control.tab", "control.row_compact", "control.row", "control.input", "control.dropdown",
        "control.toggle_track", "control.toggle_thumb", "control.slider_track", "control.slider_thumb", "control.button_compact",
        "control.scrollbar_track", "control.scrollbar_thumb", "control.separator", "progress.progress_track", "progress.progress_fill",
        "overlay.hover", "overlay.pressed", "overlay.focus", "overlay.selected", "overlay.disabled", "overlay.warning", "overlay.error"
    }.ToDictionary(role => role, role => "ui.skin.directorate." + role, StringComparer.Ordinal);
    private string? _skinFailure;
    public bool SkinReady => _skin is not null && _text.Ready;
    public string? SkinFailure => _skinFailure ?? _text.FailureReason;
    public int LastSkinnedControlCount { get; private set; }
    public string SkinState => SkinReady ? "Ready" : SkinFailure is not null ? "Failed" : "Bootstrap";

    public void PrepareSkin(RuntimeAssetCatalog catalog)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_graphics.SupportsUiText || _skin is not null || _skinFailure is not null) return;
        UiSkinResources? resources = null;
        try
        {
            resources = new(_graphics, catalog);
            // Required frontend roles fail at preparation, before any partial frame can be recorded.
            foreach (var id in SkinIds.Values) _ = resources.Sprite(id);
            _skin = new(_graphics, resources);
            _skinResources = resources;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or KeyNotFoundException or ArgumentException)
        {
            resources?.Dispose();
            _skinFailure = "Required UI skin unavailable. Reinstall the complete player. " + error.Message;
            Console.Error.WriteLine("[ui:skin:failed] " + _skinFailure);
        }
        catch { resources?.Dispose(); throw; }
    }

    private void RenderSkinned(IGraphicsCommandContext context, in FrontendSurfaceView view, FrontendGeometry layout)
    {
        var skin = _skin!;
        int width = context.Width, height = context.Height;
        float scale = layout.Scale;
        _vertexCount = 0; LastSkinnedControlCount = 0;
        _vertexLimit = MaxVertices;
        skin.Begin(width, height, context.FrameIndex, GameplayHudSkin.FrameScale(scale));
        bool paused = view.Kind == FrontendSurfaceKind.PauseMenu || view.PauseContext;
        bool navigation = view.Kind is FrontendSurfaceKind.MainMenu or FrontendSurfaceKind.PauseMenu;
        bool fullImage = !paused && _background?.Ready == true;
        if (fullImage) _background!.Render(context, layout.Background);

        // One sheet carries the whole column. Over the battlefield it is opaque and blocks HUD text;
        // over the menu artwork it fades out to the right.
        var sheet = layout.Sheet(navigation);
        Vector4 deep = ForgeLineUiPalette.BackgroundDeep, surface = ForgeLineUiPalette.Background;
        if (paused)
        {
            Fill(sheet, surface, surface);
            Fill(new(sheet.Right, 0, scale, height), ForgeLineUiPalette.BorderSubtle, ForgeLineUiPalette.BorderSubtle);
            Fill(new(sheet.Right + scale, 0, 28 * scale, height), WithOpacity(deep, .45f), WithOpacity(deep, 0));
        }
        else if (!fullImage) Fill(layout.Background, surface, deep);
        else if (navigation)
        {
            Fill(sheet, WithOpacity(deep, .93f), WithOpacity(deep, .72f));
            Fill(new(sheet.Right, 0, 420 * scale, height), WithOpacity(deep, .72f), WithOpacity(deep, 0));
        }
        else
        {
            Fill(sheet, WithOpacity(deep, .95f), WithOpacity(deep, .93f));
            Fill(new(sheet.Right, 0, MathF.Max(0, width - sheet.Right), height), WithOpacity(deep, .93f), WithOpacity(deep, .55f));
        }
        float textRight = paused ? sheet.Right - 24 * scale : width;
        var footerRegion = layout.Footer with { Width = MathF.Max(1, MathF.Min(layout.Footer.Right, textRight) - layout.Footer.X) };
        var feedbackRegion = layout.Feedback with { Width = MathF.Max(1, MathF.Min(layout.Feedback.Right, textRight) - layout.Feedback.X) };
        if (fullImage && view.ScreenEffect) ScreenGrid(sheet.Right + 24 * scale);
        int backingVertices = _vertexCount;
        EmitBrandMark(layout.Header, scale, width, height);

        if (view.Kind != FrontendSurfaceKind.Credits)
            Caption("BUILD. SUPPLY. CONQUER.", layout.Header with { Y = layout.Header.Y + 66 * scale }, ForgeLineUiPalette.TextSecondary);
        if (!string.IsNullOrEmpty(view.Title))
            _text.Add(view.Title, layout.Title.X, layout.Title.Y - 4 * scale, 26 * scale, ForgeLineUiPalette.TextPrimary, width, height,
                layout.Title.Width * .6f, bold: true, tracking: .6f * scale);
        if (navigation)
        {
            for (int i = 0; i < Math.Min(7, view.MenuEntries.Count); i++)
            {
                var entry = view.MenuEntries[i]; var row = layout.MenuRow(i);
                bool focused = entry.IsEnabled && entry.IsFocused;
                Control(row, "control.button", entry.IsEnabled, entry.IsHovered && !focused, entry.IsPressed && !focused, false);
                float reveal = focused ? .6f + .4f * Math.Clamp((view.Motion ?? UiMotionView.Settled).Focus, 0, 1) : 0;
                if (focused)
                {
                    Inverse(row, entry.IsPressed);
                    Triangle(row.X + 8 * scale, row.Y + row.Height * .5f, 10 * scale * reveal);
                }
                Row(entry.Label, row with { X = row.X + 24 * scale, Width = row.Width - 150 * scale },
                    !entry.IsEnabled ? ForgeLineUiPalette.TextDisabled : focused ? ForgeLineUiPalette.TextInverse : ForgeLineUiPalette.TextSecondary, 22, focused);
                if (focused || !entry.IsEnabled)
                    Row(entry.IsEnabled ? "ENTER" : "N/A", row with { X = row.Right - 120 * scale, Width = 100 * scale },
                        entry.IsEnabled ? ForgeLineUiPalette.TextInverse : ForgeLineUiPalette.TextDisabled, 12, true, UiTextAlignment.Right);
            }
        }
        else if (view.Kind == FrontendSurfaceKind.Loading)
        {
            Caption(view.LoadingHeading, layout.Title, view.LoadingIsError ? ForgeLineUiPalette.Warning : ForgeLineUiPalette.TextSecondary);
            var status = layout.Details;
            Panel(status, "panel.inset");
            if (view.LoadingIsError) Overlay(UiSkinState.Error, status);
            var lines = Wrap(view.Status, MathF.Max(1, (status.Width - 40 * scale) / scale), 22);
            for (int i = 0; i < Math.Min(4, lines.Length); i++)
                Text(lines[i], status with { X = status.X + 20 * scale, Y = status.Y + (20 + i * 28) * scale, Width = status.Width - 40 * scale },
                    view.LoadingIsError ? ForgeLineUiPalette.Warning : ForgeLineUiPalette.TextPrimary);
            if (view.LoadingShowsProgress)
            {
                var track = new FrontendRegion(status.X, layout.PrimaryAction.Y, status.Width, 14 * scale);
                Panel(track, "progress.progress_track");
                skin.Draw("ui.skin.directorate.progress.progress_fill", Rect(track), ForgeLineUiPalette.Accent, true, view.Progress);
                Ticks(track);
                Text($"{Math.Clamp((int)(view.Progress * 100), 0, 100)}%", layout.Feedback, ForgeLineUiPalette.TextPrimary);
            }
        }
        else
        {
            if (view.SettingsTabs is { } tabs)
                for (int i = 0; i < Math.Min(4, tabs.Count); i++)
                {
                    var tab = tabs[i]; var region = layout.SettingsTab(i);
                    Control(region, "control.tab", tab.IsEnabled, tab.IsHovered, tab.IsPressed, false);
                    if (tab.IsFocused) Inverse(region, tab.IsPressed);
                    Row(tab.Label, region with { X = region.X + 12 * scale, Width = region.Width - 24 * scale },
                        tab.IsFocused ? ForgeLineUiPalette.TextInverse : ForgeLineUiPalette.TextSecondary, 16, tab.IsFocused, UiTextAlignment.Center);
                }
            if (layout.Controls)
            {
                var header = layout.DetailRow(0) with { Y = layout.Details.Y - 34 * scale, Height = 28 * scale };
                Caption("ACTION", header with { X = header.X + 20 * scale, Width = header.Width * .34f - 40 * scale }, ForgeLineUiPalette.TextMuted);
                Caption("INPUT", header with { X = header.X + header.Width * .36f, Width = header.Width * .62f }, ForgeLineUiPalette.TextMuted);
            }
            int start = Math.Clamp(view.DetailScroll, 0, Math.Max(0, view.DetailLines.Count - layout.VisibleDetailRows));
            int count = Math.Min(layout.VisibleDetailRows, view.DetailLines.Count - start);
            skin.SetClip(Rect(layout.Details));
            for (int i = 0; i < count; i++)
            {
                var line = view.DetailLines[start + i]; var row = layout.DetailRow(i);
                Control(row, layout.Controls ? "control.row_compact" : "control.row", true, line.IsHovered, line.IsPressed, line.IsFocused);
                if (line.IsWarning || (view.IsError && line.IsFocused)) Overlay(UiSkinState.Error, row);
                Row(line.Label, layout.DetailLabel(i) with { Y = row.Y, Height = row.Height }, line.IsFocused ? ForgeLineUiPalette.TextPrimary : ForgeLineUiPalette.TextSecondary, 18);
                var value = layout.DetailValue(i, line.CanDecrease || line.CanIncrease || line.ValueKind != FrontendValueKind.Text);
                var valueText = value;
                if (line.ValueKind is FrontendValueKind.Choice or FrontendValueKind.Binding)
                {
                    Panel(value with { Y = row.Y + (row.Height - 36 * scale) * .5f, Height = 36 * scale }, line.ValueKind == FrontendValueKind.Binding ? "control.input" : "control.dropdown");
                    valueText = value with { X = value.X + 14 * scale, Width = value.Width - 28 * scale };
                }
                else if (line.ValueKind == FrontendValueKind.Toggle)
                {
                    var toggle = new FrontendRegion(value.Right - 50 * scale, row.Y + (row.Height - 24 * scale) * .5f, 48 * scale, 24 * scale);
                    Panel(toggle, "control.toggle_track");
                    if (line.IsOn) Overlay(UiSkinState.Focus, toggle);
                    Tinted(toggle with { X = toggle.X + (line.IsOn ? 26 : 2) * scale, Y = toggle.Y + 2 * scale, Width = 20 * scale, Height = 20 * scale }, "control.toggle_thumb", line.IsOn ? ForgeLineUiPalette.Accent : ForgeLineUiPalette.TextMuted);
                    valueText = value with { Width = MathF.Max(1, value.Width - 68 * scale) };
                }
                else if (line.ValueKind == FrontendValueKind.Slider && value.Width >= 140 * scale)
                {
                    var track = new FrontendRegion(value.X + 64 * scale, row.Y + row.Height * .5f - 3 * scale, MathF.Max(1, value.Width - 78 * scale), 6 * scale);
                    valueText = value with { Width = 60 * scale };
                    Panel(track, "control.slider_track");
                    skin.Draw("ui.skin.directorate.progress.progress_fill", Rect(track), ForgeLineUiPalette.Accent, true, line.NormalizedValue);
                    Ticks(track);
                    Panel(new(track.X + Math.Clamp(line.NormalizedValue, 0, 1) * MathF.Max(0, track.Width - 12 * scale), track.Y - 6 * scale, 12 * scale, 18 * scale), "control.slider_thumb");
                }
                Row(line.Value, valueText with { Y = row.Y, Height = row.Height }, line.IsWarning ? ForgeLineUiPalette.Warning : line.IsFocused ? ForgeLineUiPalette.Accent : ForgeLineUiPalette.TextPrimary, 18, line.IsFocused);
                if (layout.Controls) Panel(row with { X = row.X + row.Width * .35f, Width = scale }, "control.separator");
                if (line.CanDecrease || line.CanIncrease || line.ValueKind != FrontendValueKind.Text)
                {
                    Step("-", layout.Decrease(i), line.CanDecrease, -1, line);
                    Step("+", layout.Increase(i), line.CanIncrease, 1, line);
                }
            }
            skin.SetClip(new(0, 0, width, height));
            int totalRows = Math.Max(view.DetailLines.Count, view.TotalDetailRows);
            int displayedStart = Math.Clamp(view.DetailRowOffset + start, 0, Math.Max(0,totalRows - count));
            if (totalRows > count)
            {
                var track = layout.Details with { X = layout.Details.Right + 4 * scale, Width = 8 * scale };
                Panel(track, "control.scrollbar_track");
                float thumb = MathF.Max(20 * scale, track.Height * count / totalRows);
                Panel(track with { Y = track.Y + (track.Height - thumb) * displayedStart / Math.Max(1, totalRows - count), Height = thumb }, "control.scrollbar_thumb");
                Row($"{displayedStart + 1}-{displayedStart + count} / {totalRows}", layout.Title with { X = layout.Title.X + layout.Title.Width * .62f, Width = layout.Title.Width * .38f }, ForgeLineUiPalette.TextMuted, 13, false, UiTextAlignment.Right);
            }
            if (!string.IsNullOrEmpty(view.DisabledPrimaryAction))
            {
                Control(layout.PrimaryAction, "control.button", false, false, false, false);
                Row(view.DisabledPrimaryAction, layout.PrimaryAction with { X = layout.PrimaryAction.X + 16 * scale, Width = layout.PrimaryAction.Width - 32 * scale }, ForgeLineUiPalette.TextDisabled, 17, true, UiTextAlignment.Center);
            }
            Action(view.PrimaryAction, layout.PrimaryAction, true, view.PrimaryHovered, view.PrimaryPressed);
            Action(view.SecondaryAction, layout.SecondaryAction, false, view.SecondaryHovered, view.SecondaryPressed);
        }
        var motion = view.Motion ?? UiMotionView.Settled;
        if (motion.Reveal < 1)
            skin.Draw(SkinIds["progress.progress_fill"], Rect(layout.Title with
            { Y = layout.Title.Bottom - 4 * scale, Height = 4 * scale }), ForgeLineUiPalette.Accent,
                fill: Math.Clamp(motion.Reveal, 0, 1));
        // One hairline separates the key hints from the content on every screen.
        float ruleWidth = view.Kind is FrontendSurfaceKind.MainMenu or FrontendSurfaceKind.PauseMenu ? layout.Navigation.Width : layout.Details.Width;
        Panel(footerRegion with { Y = layout.Footer.Y - 10 * scale, Width = MathF.Min(footerRegion.Width, ruleWidth), Height = 4 * scale }, "control.separator");
        var footer = Wrap(view.Footer, footerRegion.Width / scale, 15);
        for (int i = 0; i < Math.Min(2, footer.Length); i++) Text(footer[i], footerRegion with { Y = layout.Footer.Y + (6 + i * 22) * scale }, ForgeLineUiPalette.TextMuted, 15f / 22);
        if (!string.IsNullOrEmpty(view.Note)) Text(view.Note, footerRegion with { Y = layout.Footer.Y + 50 * scale }, ForgeLineUiPalette.TextSecondary, 15f / 22);
        if (!string.IsNullOrEmpty(view.Feedback))
        {
            Panel(feedbackRegion, "panel.banner");
            if (view.IsError || view.LoadingIsError) Overlay(UiSkinState.Error, feedbackRegion);
            Row(view.Feedback, feedbackRegion with { X = feedbackRegion.X + 16 * scale, Width = feedbackRegion.Width - 32 * scale },
                view.IsError || view.LoadingIsError ? ForgeLineUiPalette.Warning : ForgeLineUiPalette.TextSecondary, 15);
        }
        if (!string.IsNullOrEmpty(view.ProductVersion))
        {
            var identifier = UiTypography.Style(UiTextRole.Identifier);
            _text.Add($"VERSION {view.ProductVersion}", layout.Footer.X, height - 40 * scale, identifier.Size * scale, ForgeLineUiPalette.TextDisabled,
                width, height, MathF.Max(1, layout.Footer.Width), identifier.Bold, mono: identifier.Mono);
        }

        // Upload colored backing/branding once, before binding it; preserve the native write guard.
        IGraphicsBuffer? buffer = null;
        if (_vertexCount > 0) { buffer = GetFrameVertexBuffer(context.FrameIndex); buffer.SetData<OverlayVertex>(_vertices.AsSpan(0, _vertexCount)); }
        if (backingVertices > 0) Colored(0, backingVertices);
        skin.Flush(context);
        if (_vertexCount > backingVertices) Colored(backingVertices, _vertexCount - backingVertices);
        _text.Render(context);
        LastRenderedVertexCount = _vertexCount + skin.Diagnostics.Vertices + _text.VertexCount + (fullImage ? 6 : 0);

        void Colored(int start, int count) { context.SetPipeline(_pipeline); context.SetVertexBuffer(buffer!, VertexStride); context.Draw(count, start); }
        void Text(string text, FrontendRegion region, Vector4 color, float factor = 1) =>
            EmitText(text, region.X, region.Y, color, width, height, scale * factor, MathF.Max(1, region.Width / (scale * factor)));
        // A faint grid over the picture only. Text never stands on it.
        void ScreenGrid(float left)
        {
            float step = 64 * scale, unit = MathF.Max(1, MathF.Round(scale));
            var line = WithOpacity(ForgeLineUiPalette.Edge, .07f);
            for (float x = MathF.Ceiling(left / step) * step; x < width; x += step) Fill(new(MathF.Round(x), 0, unit, height), line, line);
            for (float y = step; y < height; y += step) Fill(new(left, MathF.Round(y), width - left, unit), line, line);
        }
        void Fill(FrontendRegion region, Vector4 from, Vector4 to)
        {
            float left = region.X / width * 2 - 1, right = region.Right / width * 2 - 1;
            float top = 1 - region.Y / height * 2, bottom = 1 - region.Bottom / height * 2;
            EmitGradient(new(left, top), new(right, bottom), from, to);
        }
        // The active key is filled with the text color. Contact dims it slightly.
        void Inverse(FrontendRegion region, bool contact)
        {
            var color = (ForgeLineUiPalette.Accent * (contact ? .86f : 1)) with { W = 1 };
            Fill(region with { X = region.X + scale, Y = region.Y + scale, Width = region.Width - 2 * scale, Height = region.Height - 2 * scale }, color, color);
        }
        void Triangle(float x, float y, float size) => EmitTriangle(x / width * 2 - 1, 1 - (y - size * .5f) / height * 2,
            (x + size * .8f) / width * 2 - 1, 1 - y / height * 2, x / width * 2 - 1, 1 - (y + size * .5f) / height * 2, ForgeLineUiPalette.TextInverse);
        // Bars carry a tick at every tenth part.
        void Ticks(FrontendRegion track)
        {
            float unit = MathF.Max(1, MathF.Round(scale));
            for (int i = 1; i < 10; i++)
                Fill(new(MathF.Round(track.X + track.Width * i / 10), track.Bottom + 2 * unit, unit, 3 * unit), ForgeLineUiPalette.Edge, ForgeLineUiPalette.Edge);
        }
        // Vertically centered single line, independent of the row height.
        void Row(string text, FrontendRegion region, Vector4 color, float size, bool bold = false, UiTextAlignment alignment = UiTextAlignment.Left)
        {
            var font = UiFontMetrics.Default.Description;
            float line = font.LineHeight / font.PixelSize * size * scale;
            _text.Add(text, region.X, region.Y + (region.Height - line) * .5f, size * scale, color, width, height,
                MathF.Max(1, region.Width), bold, alignment);
        }
        void Caption(string text, FrontendRegion region, Vector4 color) =>
            _text.Add(text, region.X, region.Y, 13 * scale, color, width, height, MathF.Max(1, region.Width), bold: true, tracking: 1.6f * scale);
        void Tinted(FrontendRegion region, string role, Vector4 color) => skin.Draw(SkinIds[role], Rect(region), color, true);
        void Panel(FrontendRegion region, string role, float opacity = 1) => skin.Draw(SkinIds[role], Rect(region), new(1, 1, 1, opacity), true);
        void Overlay(UiSkinState state, FrontendRegion region) => skin.Overlay(state, Rect(region), Vector4.One);
        void Control(FrontendRegion region, string role, bool enabled, bool hover, bool pressed, bool focus, bool selected = false)
        {
            Panel(region, role); LastSkinnedControlCount++;
            if (!enabled) { Overlay(UiSkinState.Disabled, region); return; }
            if (selected) Overlay(UiSkinState.Selected, region);
            if (hover) Overlay(UiSkinState.Hover, region);
            if (pressed) Overlay(UiSkinState.Pressed, region);
            if (focus) Overlay(UiSkinState.Focus, region);
        }
        void Step(string label, FrontendRegion region, bool enabled, int direction, FrontendDetailLineView line)
        {
            Control(region, "control.button_compact", enabled, line.AdjustHover == direction, line.AdjustPress == direction, false);
            Row(label == "-" ? "\u2013" : label, region, enabled ? ForgeLineUiPalette.TextPrimary : ForgeLineUiPalette.TextDisabled, 20, false, UiTextAlignment.Center);
        }
        void Action(string label, FrontendRegion region, bool selected, bool hover, bool pressed)
        {
            if (string.IsNullOrEmpty(label)) return;
            Control(region, "control.button", true, hover && !selected, pressed && !selected, false);
            if (selected) Inverse(region, hover || pressed);
            Row(label, region with { X = region.X + 16 * scale, Width = region.Width - 32 * scale },
                selected ? ForgeLineUiPalette.TextInverse : ForgeLineUiPalette.TextSecondary, 17, true, UiTextAlignment.Center);
        }
    }
    private static UiSkinRect Rect(FrontendRegion region) => new(region.X, region.Y, region.Width, region.Height);
}
