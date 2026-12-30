using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>The status strip and the warning panel.</summary>
internal sealed partial class ResourcePowerHudRenderer
{
    /// <summary>Three changes per second, so a warning is seen but never disturbs.</summary>
    internal const double FlashesPerSecond = 3;
    private const float StripCaption = 14, StripValue = 20;
    private readonly ResourceTrend _trend = new();

    internal static bool FlashLit(TimeSpan time) => time.TotalSeconds * FlashesPerSecond % 1 < .5;

    private void EmitStatusStrip(PresentationSnapshot snapshot, in PlayerExperienceSnapshot experience,
        in GameplayHudLayout layout, int width, int height)
    {
        _trend.Update(snapshot.SessionId, experience.Tick, snapshot.TickDuration, experience.Resources);
        var strip = ResourceStripLayout.Create(layout);
        if (strip.Scale <= 0) return;
        bool reduced = layout.View == HudViewMode.Reduced;
        float previous = _scale;
        _scale = strip.Scale;
        if (!reduced && !_skin.Panel(strip.Bounds, "panel.resource"))
            EmitQuad(strip.Bounds.X, strip.Bounds.Y, strip.Bounds.Width, strip.Bounds.Height, PanelColor, width, height);
        // The reduced view moves the few fields that need attention together.
        float shifted = strip.Bounds.X;
        HudRect Place(HudRect cell) => reduced ? cell with { X = shifted, Y = strip.Bounds.Y } : cell;
        Span<char> buffer = stackalloc char[64];
        ReadoutLanguage language = HudText.Language;

        if (!reduced)
        {
            Span<char> clock = stackalloc char[16];
            int length = ReadoutFormat.Clock(clock, experience.Tick.Value * snapshot.TickDuration);
            Field(strip.Time, "Strip.Time", clock[..length], false, null, null);
        }
        for (int i = 0; i < ResourceStripLayout.Resources; i++)
        {
            double amount = ResourcePowerHudModel.GetResourceQuantity(experience.Resources, i);
            bool attention = _trend.IsShort(i, amount);
            if (reduced && !attention) continue;
            var cell = Place(strip.Resource(i));
            Field(cell, ResourcePowerHudModel.GetResourceLabel(i), Quantity(buffer, amount, cell.Width / _scale), attention, null, _trend.Direction(i));
        }
        bool constrained = experience.Power.IsConstrained;
        if (!reduced || constrained)
        {
            bool known = double.IsFinite(experience.Power.Generation) && double.IsFinite(experience.Power.Demand);
            int length = 0;
            if (known)
            {
                length = ReadoutFormat.ShortAmount(buffer, Math.Max(0, experience.Power.Generation), language);
                " / ".CopyTo(buffer[length..]); length += 3;
                length += ReadoutFormat.ShortAmount(buffer[length..], Math.Max(0, experience.Power.Demand), language);
            }
            // The bar shows how much of the demand is covered.
            Field(Place(strip.Power), constrained ? "Strip.EnergyShort" : "Strip.Energy", known ? buffer[..length] : HudText.Get("Strip.Unknown"), constrained,
                known ? (float)(experience.Power.Demand <= 0 ? 1 : Math.Clamp(experience.Power.Generation / experience.Power.Demand, 0, 1)) : null, null);
        }
        int units = experience.CriticalSupplyUnits;
        if (!reduced || units > 0)
        {
            var number = new HudTextBuilder(buffer);
            if (units > 0) number.Append(units); else number.Append(HudText.Get("Strip.SupplyGood"));
            Field(Place(strip.Supply), units > 0 ? "Strip.SupplyShort" : "Strip.Supply", number.Written, units > 0, null, null);
        }
        if (!reduced)
        {
            var goal = snapshot.Goal;
            ReadOnlySpan<char> state = goal.Health is { } health ? buffer[..ReadoutFormat.Percent(buffer, health, language)]
                : HudText.Get(goal.Found ? "Strip.GoalFound" : "Strip.GoalHidden");
            Field(strip.Goal, "Strip.Goal", state, false, (float?)goal.Health, null, enemy: true);
        }
        _scale = previous;

        void Field(HudRect cell, string caption, ReadOnlySpan<char> value, bool attention, float? bar, TrendDirection? trend, bool enemy = false)
        {
            if (reduced)
            {
                shifted = cell.Right;
                if (!_skin.Panel(cell, "panel.resource")) EmitQuad(cell.X, cell.Y, cell.Width, cell.Height, PanelColor, width, height);
            }
            else
            {
                if (cell.X > strip.Bounds.X + 1) EmitQuad(cell.X, cell.Y, MathF.Max(1, MathF.Round(_scale)), cell.Height, GameplayHudVisualStyle.QuietBorder, width, height);
                if (cell.Y > strip.Bounds.Y + 1) EmitQuad(cell.X, cell.Y, cell.Width, MathF.Max(1, MathF.Round(_scale)), GameplayHudVisualStyle.QuietBorder, width, height);
            }
            float padding = 9 * _scale, line = UiFontMetrics.Default.Description.LineHeight / UiFontMetrics.Default.Description.PixelSize;
            float captionSize = MathF.Max(11, StripCaption * _scale), valueSize = StripValue * _scale;
            float top = cell.Y + (cell.Height - (captionSize + valueSize) * line) * .5f, x = cell.X + padding, right = cell.Right - padding;
            float captionX = x;
            if (attention)
            {
                EmitLevelMark(HudAlertSeverity.Warning, x, top + (captionSize * line - captionSize * .85f) * .5f, captionSize * .85f, 1, width, height);
                captionX += captionSize * 1.15f;
            }
            string words = HudText.Get(caption);
            if (!AddFitted(words, captionX, top, captionSize, right - captionX, MutedTextColor, width, height))
                EmitText(words, captionX, top, MutedTextColor, width, height);
            float valueY = top + captionSize * line;
            if (!_text.Add(value, x, valueY, valueSize, TextColor, width, height, MathF.Max(1, right - x), bold: true))
                EmitText(value, x, valueY, TextColor, width, height);
            float after = x + UiFontMetrics.Default.Measure(value, valueSize, true) + 8 * _scale;
            float middle = valueY + valueSize * line * .5f;
            if (trend is { } direction && after + 9 * _scale <= right) EmitTrend(direction, after, middle, 9 * _scale, width, height);
            if (bar is { } fraction && right - after > 24 * _scale)
            {
                float thick = MathF.Max(3, 5 * _scale);
                EmitQuad(after, middle - thick * .5f, right - after, thick, ForgeLineUiPalette.BackgroundDeep, width, height);
                EmitQuad(after, middle - thick * .5f, (right - after) * Math.Clamp(fraction, 0, 1), thick,
                    enemy ? ForgeLineUiPalette.Enemy : attention ? GameplayHudVisualStyle.Warning : TextColor, width, height);
                for (int tick = 0; tick <= 10; tick++)
                    EmitQuad(after + (right - after) * tick / 10 - (tick == 10 ? 1 : 0), middle + thick * .5f + 1, 1, MathF.Max(2, 3 * _scale), GameplayHudVisualStyle.Border, width, height);
            }
        }
    }

    /// <summary>The full number if it fits the field, otherwise the short form.</summary>
    private static ReadOnlySpan<char> Quantity(Span<char> buffer, double amount, float units)
    {
        if (!double.IsFinite(amount)) return HudText.Get("Strip.Unknown");
        amount = Math.Max(0, amount);
        if (amount < 1e6)
        {
            var full = buffer[..ReadoutFormat.Amount(buffer, Math.Floor(amount), 0, HudText.Language)];
            if (UiFontMetrics.Default.Measure(full, StripValue, true) <= units - 36) return full;
        }
        return buffer[..ReadoutFormat.ShortAmount(buffer, amount, HudText.Language)];
    }

    /// <summary>A line that gets a little smaller before it loses letters.</summary>
    private bool AddFitted(ReadOnlySpan<char> text, float x, float y, float size, float available, Vector4 color, int width, int height, bool bold = false)
    {
        float needed = UiFontMetrics.Default.Measure(text, size, bold);
        float fitted = needed <= available ? size : Math.Clamp(size * available / needed * .99f, size * .75f, size);
        return _text.Add(text, x, y + (size - fitted) * .5f, fitted, color, width, height, MathF.Max(1, available), bold: bold);
    }

    private void EmitTrend(TrendDirection direction, float x, float middle, float size, int width, int height)
    {
        var color = MutedTextColor;
        if (direction == TrendDirection.Steady)
        {
            EmitQuad(x, middle - 1, size, MathF.Max(2, size * .2f), color, width, height);
            return;
        }
        int rows = Math.Max(3, (int)MathF.Round(size * .7f));
        float step = size * .75f / rows;
        for (int i = 0; i < rows; i++)
        {
            float part = size * (i + 1) / rows;
            float y = direction == TrendDirection.Rising ? middle - size * .375f + i * step : middle + size * .375f - (i + 1) * step;
            EmitQuad(x + (size - part) * .5f, y, part, step + .5f, color, width, height);
        }
    }

    /// <summary>Red square, yellow triangle or white ring: every level has a shape of its own.</summary>
    private void EmitLevelMark(HudAlertSeverity severity, float x, float y, float size, float alpha, int width, int height)
    {
        var color = SeverityColor(severity) with { W = alpha };
        var dark = ForgeLineUiPalette.BackgroundDeep with { W = alpha };
        float line = MathF.Max(1, size * .14f);
        if (severity == HudAlertSeverity.Critical)
        {
            EmitQuad(x, y, size, size, color, width, height);
            EmitQuad(x + (size - line) * .5f, y + size * .18f, line, size * .4f, dark, width, height);
            EmitQuad(x + (size - line) * .5f, y + size * .7f, line, line, dark, width, height);
        }
        else if (severity == HudAlertSeverity.Warning)
        {
            int rows = Math.Max(5, (int)MathF.Round(size));
            for (int i = 0; i < rows; i++)
            {
                float part = size * (i + 1) / rows;
                EmitQuad(x + (size - part) * .5f, y + size * i / rows, part, size / rows + .3f, color, width, height);
            }
            EmitQuad(x + (size - line) * .5f, y + size * .4f, line, size * .28f, dark, width, height);
            EmitQuad(x + (size - line) * .5f, y + size * .78f, line, line, dark, width, height);
        }
        else
        {
            float corner = size * .28f;
            EmitQuad(x + corner, y, size - 2 * corner, line, color, width, height);
            EmitQuad(x + corner, y + size - line, size - 2 * corner, line, color, width, height);
            EmitQuad(x, y + corner, line, size - 2 * corner, color, width, height);
            EmitQuad(x + size - line, y + corner, line, size - 2 * corner, color, width, height);
            for (int side = 0; side < 4; side++)
                EmitQuad(side % 2 == 0 ? x + corner * .4f : x + size - corner * .4f - line, side < 2 ? y + corner * .4f : y + size - corner * .4f - line,
                    line, line, color, width, height);
            EmitQuad(x + (size - line) * .5f, y + size * .42f, line, size * .32f, color, width, height);
            EmitQuad(x + (size - line) * .5f, y + size * .24f, line, line, color, width, height);
        }
    }

    private void EmitNotificationStack(PresentationSnapshot? snapshot, in PlayerExperienceSnapshot experience,
        in GameplayHudLayout layout, bool expanded, int width, int height, string localFeedback,
        TimeSpan presentationTime, bool animateNotifications, NotificationExpansion expansion)
    {
        var alerts = ActionableAlertSnapshot.Resolve(snapshot);
        var stack = ActionableAlertLayout.Resolve(snapshot, layout, expanded, localFeedback, expansion);
        _notificationMotion.Update(stack, snapshot?.SessionId ?? default, layout, presentationTime, animateNotifications);
        _scale = stack.FontSize / 12;
        if (stack.Count > 0)
        {
            var panel = stack.PaintedBounds;
            if (!_skin.Panel(panel, "panel.primary", NotificationSurfaceVisuals.BackgroundOpacity))
                EmitQuad(panel.X, panel.Y, panel.Width, panel.Height, PanelColor with { W = NotificationSurfaceVisuals.BackgroundOpacity }, width, height);
        }
        Span<char> buffer = stackalloc char[NotificationText.Capacity];
        Span<char> ellipsis = stackalloc char[NotificationText.Capacity + 4];
        float unit = ActionableAlertLayout.Scale(layout), size = stack.FontSize;
        float lineHeight = UiFontMetrics.Default.Description.LineHeight / UiFontMetrics.Default.Description.PixelSize * size;
        PlayerAlertState urgent = PlayerAlertState.None;
        for (int i = 0; i < stack.Count; i++)
        {
            var card = stack.Card(i);
            var item = card.Item;
            float visibility = _notificationMotion.Opacity(i);
            HudRect incoming = _notificationMotion.EnteringBounds(card.Bounds, i);
            var severity = NotificationText.Severity(experience, item);
            bool open = item.Hidden == 0 && item.Kind != PlayerAlertState.None && (expansion.Unacknowledged & item.Kind) != 0;
            if (open && severity == HudAlertSeverity.Critical)
            {
                urgent |= item.Kind;
                // Without motion the field stays lit.
                float light = !animateNotifications || FlashLit(presentationTime) ? .34f : .12f;
                EmitQuad(incoming.X + 2 * unit, incoming.Y, incoming.Width - 4 * unit, incoming.Height,
                    GameplayHudVisualStyle.Critical with { W = light * visibility }, width, height);
            }
            else if (visibility < .999f)
                EmitQuad(incoming.X + 2 * unit, incoming.Y, incoming.Width - 4 * unit, incoming.Height,
                    TextColor with { W = .22f * (1 - visibility) }, width, height);
            EmitQuad(card.Bounds.X + 2 * unit, card.Bounds.Y, card.Bounds.Width - 4 * unit, 1, GameplayHudVisualStyle.QuietBorder, width, height);
            // Foreground geometry advances with the row and becomes visible only
            // once its complete clip-safe bounds have entered from the right.
            float shift = incoming.X - card.Bounds.X;
            float iconX = card.Bounds.X + 8 * unit + shift;
            if (iconX + size <= layout.SafeArea.Right)
                EmitLevelMark(severity, iconX, card.Bounds.Y + (card.Bounds.Height - size) * .5f, size, visibility, width, height);
            HudRect title = card.Text with { X = card.Text.X + shift };
            if (title.Right <= layout.SafeArea.Right)
            {
                var words = NotificationText.Title(experience, alerts, item, buffer, localFeedback);
                var visible = NotificationText.Ellipsized(words, title.Width, size, ellipsis);
                if (!_text.Add(visible, title.X, title.Y, size, TextColor with { W = visibility }, width, height, title.Width, bold: false))
                    EmitText(visible, title.X, title.Y, TextColor with { W = visibility }, width, height);
                var detail = NotificationText.Detail(experience, alerts, item, buffer);
                if (detail.Length > 0 && !AddFitted(detail, title.X, title.Y + lineHeight, size * .93f, title.Width, MutedTextColor with { W = visibility }, width, height))
                    EmitText(detail, title.X, title.Y + lineHeight, MutedTextColor with { W = visibility }, width, height);
            }
            if (!card.Action.IsEmpty && item.Hidden == 0)
            {
                bool collapsedMore = card.Truncated && card.Action == card.Details;
                string label = collapsedMore || item.Feedback || item.Local ? "Alert.Details" : "Alert.Open";
                if (!collapsedMore && NotificationText.Source(alerts, item.Kind) is { CanFocus: true }) label = "Alert.Show";
                HudRect moving = card.Action with { X = card.Action.X + shift };
                if (moving.Right <= layout.SafeArea.Right) EmitNotificationAction(HudText.Get(label), moving, size, width, height, visibility);
            }
            if (card.Truncated && !card.Details.IsEmpty && card.Details != card.Action && item.Hidden == 0)
            {
                HudRect moving = card.Details with { X = card.Details.X + shift };
                if (moving.Right <= layout.SafeArea.Right) EmitNotificationAction(HudText.Get("Alert.Details"), moving, size, width, height, visibility);
            }
            if (visibility >= .999f && expansion.Matches(card) && !card.ExpansionBounds.IsEmpty)
                EmitExpandedNotification(card.ExpansionBounds, expansion, size, width, height);
        }
        if (stack.Count > 0)
        {
            // The title is the master warning: inverted while something urgent waits, and one click confirms everything.
            bool master = urgent != PlayerAlertState.None, waiting = expansion.Unacknowledged != PlayerAlertState.None;
            var header = stack.Header;
            if (master) EmitQuad(header.X + 2 * unit, header.Y + 2 * unit, header.Width - 16 * unit, header.Height - 3 * unit,
                GameplayHudVisualStyle.Critical with { W = !animateNotifications || FlashLit(presentationTime) ? 1 : .45f }, width, height);
            var color = master ? GameplayHudVisualStyle.TextInverse : TextColor;
            string words = HudText.Get("Alert.Title");
            float y = header.Y + (header.Height - lineHeight * 15 / 14) * .5f;
            if (!_text.Add(words, header.X + 10 * unit, y, size * 15 / 14, color, width, height, header.Width * .5f, bold: true))
                EmitText(words, header.X + 10 * unit, y, color, width, height);
            if (waiting)
            {
                EmitQuad(stack.Acknowledge.X, stack.Acknowledge.Y, stack.Acknowledge.Width, stack.Acknowledge.Height, ForgeLineUiPalette.BackgroundDeep, width, height);
                EmitNotificationAction(HudText.Get("Alert.Acknowledge"), stack.Acknowledge, size, width, height, 1);
            }
        }
        // Retired cards paint only a short-lived, noninteractive background. Their old
        // text and targets never cross a resolved/session boundary.
        for (int i = 0; i < _notificationMotion.RetiredCount; i++)
        {
            var (bounds, alpha) = _notificationMotion.Retired(i);
            bool overlaps = false;
            for (int active = 0; active < stack.Count; active++)
                if (bounds.Intersects(stack.Card(active).Bounds)) { overlaps = true; break; }
            if (!overlaps && alpha > 0)
                EmitQuad(bounds.X, bounds.Y, bounds.Width, bounds.Height,
                    GameplayHudVisualStyle.PanelRaised with { W = NotificationSurfaceVisuals.BackgroundOpacity * alpha },
                    width, height);
        }
        _scale = layout.Scale;
    }
}
