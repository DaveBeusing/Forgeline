using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public readonly record struct NotificationCardLayout(AlertNotification Item, HudRect Bounds, HudRect Text,
    HudRect Action, HudRect Details, bool Truncated, ulong Revision = 0, AlertIdentity Identity = default,
    HudRect ExpansionBounds = default, bool ExpansionActive = false)
{
    public HudRect InteractiveBounds => !ExpansionActive || ExpansionBounds.IsEmpty ? Bounds :
        Bounds with { Height = ExpansionBounds.Bottom - Bounds.Y };
}

public readonly record struct NotificationStackLayout(HudRect Bounds, float FontSize, int Count,
    NotificationCardLayout First = default, NotificationCardLayout Second = default,
    NotificationCardLayout Third = default, NotificationCardLayout Overflow = default, int Revision = 0,
    HudRect Header = default, HudRect Acknowledge = default)
{
    public HudRect PaintedBounds => Count==0 ? default : Bounds with
        {Height=Card(Count-1).InteractiveBounds.Bottom+ActionableAlertLayout.Foot*FontSize/14-Bounds.Y};
    public NotificationCardLayout Card(int index) => index >= 0 && index < Count ? index switch
    { 0 => First, 1 => Second, 2 => Third, _ => Overflow } : default;
    public int Hit(Vector2 point)
    { for (int i = 0; i < Count; i++) if (Card(i).InteractiveBounds.Contains(point)) return i; return -1; }
    public bool Contains(Vector2 point) => PaintedBounds.Contains(point);
}

/// <summary>
/// The warning panel: a title with one key for all, then at most three reports with title and detail, the most important one first.
/// The same geometry drives rendering and input.
/// </summary>
public static class ActionableAlertLayout
{
    public const int ContractVersion = 6;
    public const int MaximumCards = 3;
    internal const float HeaderHeight = 31, RowHeight = 44, Foot = 6;
    public static float Scale(in GameplayHudLayout layout) => MathF.Max(1, layout.NotificationScale);
    /// <summary>The room of a title next to its one key.</summary>
    internal static float TitleWidth(in GameplayHudLayout layout)
    {
        float scale = Scale(layout), width = layout.NotificationBounds(false).Width;
        return width - (24 + 14 + 4) * scale - KeyWidth(width, scale);
    }
    private static float KeyWidth(float width, float scale) => MathF.Min(68 * scale, MathF.Max(28 * scale, width * .2f));
    public static NotificationStackLayout Resolve(PresentationSnapshot? snapshot, in GameplayHudLayout layout,
        bool expanded = false, string localFeedback = "", NotificationExpansion expansion = default) =>
        snapshot?.PlayerExperience is { } experience && experience.Tick == snapshot.Tick
            ? Resolve(experience, layout, expanded, ActionableAlertSnapshot.Resolve(snapshot), localFeedback, expansion) : default;
    public static NotificationStackLayout Resolve(in PlayerExperienceSnapshot experience, in GameplayHudLayout layout,
        bool expanded = false, ActionableAlertSnapshot? alerts = null, string localFeedback = "",
        NotificationExpansion expansion = default)
    {
        var displayed = alerts?.Preferences.Apply(experience) ?? experience;
        localFeedback ??= "";
        var bounds = layout.NotificationBounds(expanded);
        float scale = Scale(layout), font = 14 * scale, padding = 8 * scale, gap = 4 * scale;
        float line = UiFontMetrics.Default.Description.LineHeight / UiFontMetrics.Default.Description.PixelSize * font;
        float summary = RowHeight * scale, more = line + gap, header = HeaderHeight * scale;
        int total = ResourcePowerHudModel.ResolveNotificationCount(displayed) + (localFeedback.Length > 0 ? 1 : 0);
        if (bounds.IsEmpty || total == 0 || bounds.Width < 64 || bounds.Height < header + summary + Foot * scale) return new(bounds, font, 0);
        Span<NotificationCardLayout> cards = stackalloc NotificationCardLayout[4];
        cards.Clear();
        var revision = new HashCode();
        revision.Add(experience.Player); revision.Add(experience.Alerts); revision.Add(experience.Feedback);
        revision.Add(experience.CriticalSupplyUnits); revision.Add(experience.BlockedProductionFacilities);
        revision.Add(localFeedback);
        if (alerts is not null)
            for (int a = 0; a < alerts.Alerts.Count; a++) revision.Add(alerts.Alerts[a]);
        Span<char> text = stackalloc char[NotificationText.Capacity];
        // The foot stays free, so the last row never ends below the region.
        float y = bounds.Y + header, end = bounds.Bottom - Foot * scale;
        int count = 0, consumed = 0;
        // Reserve the regular rows first: expanding one card must never make a
        // subsequent actionable row or overflow card disappear.
        float freeHeight = MathF.Max(0, end - y -
            (Math.Min(total, MaximumCards) * summary + (total > MaximumCards ? more : 0)));
        float detailBudget = MathF.Min(140 * scale, freeHeight);
        for (int i = 0; i < Math.Min(total, MaximumCards); i++)
        {
            var item = i == ResourcePowerHudModel.ResolveNotificationCount(displayed) ? new AlertNotification(default, Local: true) : Ordered(displayed, i);
            var value = NotificationText.Title(displayed, alerts, item, text, localFeedback);
            float height = summary;
            float icon = font, controlWidth = KeyWidth(bounds.Width, scale);
            float textStart = bounds.X + padding + icon + padding;
            float available = MathF.Max(1, bounds.Right - padding - textStart);
            bool actionRequired = !item.Feedback && !item.Local;
            controlWidth = MathF.Min(controlWidth, MathF.Max(1, available - gap - 1));
            float reserved = actionRequired ? controlWidth + gap : 0;
            float textWidth = MathF.Max(1, available - reserved);
            bool truncated = NotificationText.Truncated(value, textWidth, font);
            bool separateDetails = truncated && actionRequired &&
                available >= 2 * (controlWidth + gap) + 16 * scale;
            if (separateDetails)
                textWidth = MathF.Max(1, available - 2 * (controlWidth + gap));
            else if (truncated)
                textWidth = MathF.Max(1, available - controlWidth - gap);
            truncated = NotificationText.Truncated(value, textWidth, font);
            float required = height + (i + 1 < total ? more : 0);
            if (y + required > end + .01f) break;
            var rect = new HudRect(bounds.X, y, bounds.Width, height);
            var content = new HudRect(textStart, rect.Y + (height - 2 * line) * .5f, textWidth, line);
            var action = actionRequired || truncated
                ? new HudRect(rect.Right - padding - controlWidth, rect.Y + (height - line - gap) * .5f, controlWidth, line + gap) : default;
            var details = truncated && actionRequired
                ? separateDetails ? new HudRect(action.X - gap - controlWidth, rect.Y + (height - line - gap) * .5f, controlWidth, line + gap)
                    : action
                : default;
            AlertIdentity identity = default;
            if (alerts is not null && !item.Feedback && !item.Local)
                for (int a = 0; a < alerts.Alerts.Count; a++)
                    if (alerts.Alerts[a].Identity.Kind == item.Kind)
                    { identity = alerts.Alerts[a].Identity; break; }
            ulong textRevision = NotificationText.Revision(value) * 31 + NotificationText.Revision(NotificationText.Detail(displayed, alerts, item, text[value.Length..]));
            HudRect expandedBounds = default;
            if ((expansion.Open || expansion.Progress > 0) && item.Hidden == 0 && expansion.Item == item &&
                expansion.Identity == identity && expansion.Revision == textRevision &&
                detailBudget >= line + 2 * padding)
            {
                float visibleHeight = detailBudget * Math.Clamp(expansion.Progress, 0, 1);
                if (visibleHeight > 0)
                    expandedBounds = new HudRect(rect.X, rect.Bottom, rect.Width, visibleHeight);
            }
            cards[count++] = new(item, rect, content, action, details, truncated,
                textRevision, identity, expandedBounds, expansion.Open);
            consumed++; y += height + (expandedBounds.IsEmpty ? 0 : expandedBounds.Height);
        }
        if (consumed < total && y + more <= end + .01f)
        {
            var rect = new HudRect(bounds.X, y, bounds.Width, more);
            var representative = consumed == ResourcePowerHudModel.ResolveNotificationCount(displayed)
                ? new AlertNotification(default, Local: true) : Ordered(displayed, consumed);
            for (int i = consumed + 1; i < total; i++)
            {
                var candidate = i == ResourcePowerHudModel.ResolveNotificationCount(displayed)
                    ? new AlertNotification(default, Local: true) : Ordered(displayed, i);
                if (NotificationText.Severity(displayed, candidate) > NotificationText.Severity(displayed, representative)) representative = candidate;
            }
            cards[count++] = new(representative with { Hidden = total - consumed }, rect,
                new(rect.X + 2 * padding + font, rect.Y + (rect.Height - line) * .5f,
                    MathF.Max(1, rect.Width - 3 * padding - font), line), rect, rect, false);
        }
        return new(bounds, font, count, cards[0], cards[1], cards[2], cards[3], revision.ToHashCode(),
            bounds with { Height = header }, new(bounds.Right - padding - 116 * scale, bounds.Y + (header - line - gap) * .5f, 116 * scale, line + gap));
    }
    internal static AlertNotification Ordered(in PlayerExperienceSnapshot experience, int index)
    {
        int ordinal = 0;
        // An accepted order can wait. A refused one follows the warnings that need action at once.
        int feedbackSlot = experience.Feedback.State == PlayerCommandFeedbackState.Accepted ? 10 : 4;
        for (int slot = 0; slot < AlertLifecycleTracker.Categories + 1; slot++)
        {
            bool feedback = slot == feedbackSlot;
            var kind = feedback ? default : AlertLifecycleTracker.Kind(
                (slot > feedbackSlot ? slot - 1 : slot) switch { 0 => 0, 1 => 6, 2 => 1, 3 => 2, 4 => 9, 5 => 8, 6 => 3, 7 => 10, 8 => 5, 9 => 4, _ => 7 });
            if (feedback ? !ResourcePowerHudModel.IsCommandFeedbackVisible(experience) : (experience.Alerts & kind) == 0) continue;
            if (ordinal++ == index) return new(kind, feedback);
        }
        return default;
    }
    public static bool Contains(in PlayerExperienceSnapshot experience, in GameplayHudLayout layout, Vector2 point, bool expanded = false) =>
        Resolve(experience, layout, expanded).Contains(point);

}

internal static class NotificationText
{
    internal const int Capacity = 1024;

    public static string Level(HudAlertSeverity severity) => HudText.Get(severity switch
    { HudAlertSeverity.Critical => "Alert.Critical", HudAlertSeverity.Warning => "Alert.Warning", _ => "Alert.Information" });

    /// <summary>The problem in one line.</summary>
    public static ReadOnlySpan<char> Title(in PlayerExperienceSnapshot experience, ActionableAlertSnapshot? alerts,
        in AlertNotification item, Span<char> buffer, string localFeedback = "")
    {
        if (item.Hidden > 0)
        {
            var more = new ResourcePowerHudRenderer.HudTextBuilder(buffer);
            // The summary names the level when one of the hidden reports needs action at once.
            if (Severity(experience, item) == HudAlertSeverity.Critical) { more.Append(Level(HudAlertSeverity.Critical)); more.Append(": "); }
            more.Append(item.Hidden); more.Append(" ");
            more.Append(HudText.Get(item.Hidden == 1 ? "Alert.OneMore" : "Alert.More"));
            return more.Written;
        }
        if (item.Local) return HudText.Say(localFeedback, buffer);
        if (item.Feedback) return HudText.Say(experience.Feedback.State switch
            { PlayerCommandFeedbackState.Accepted => "ACCEPTED", PlayerCommandFeedbackState.Partial => "PARTIAL", _ => "REJECTED" }, buffer);
        return HudText.Say(Source(alerts, item.Kind)?.Label ?? AlertLifecycleTracker.Label(item.Kind), buffer);
    }

    /// <summary>The level in words and how much is affected. The words repeat what the mark shows.</summary>
    public static ReadOnlySpan<char> Detail(in PlayerExperienceSnapshot experience, ActionableAlertSnapshot? alerts,
        in AlertNotification item, Span<char> buffer)
    {
        var b = new ResourcePowerHudRenderer.HudTextBuilder(buffer);
        if (item.Hidden > 0) return b.Written;
        if (item.Feedback)
        {
            b.Append(HudText.Get(ResourcePowerHudRenderer.CommandLabel(experience.Feedback.Kind)));
            string reason = ResourcePowerHudRenderer.ResolveFailureLabel(experience.Feedback);
            if (reason.Length > 0) { b.Append(": "); b.Append(HudText.Say(reason)); }
            if (experience.Feedback.RejectedTargets > 0 && experience.Feedback.AcceptedTargets > 0)
            {
                b.Append(", "); b.Append(experience.Feedback.AcceptedTargets); b.Append(" / ");
                b.Append(experience.Feedback.AcceptedTargets + experience.Feedback.RejectedTargets);
            }
            return b.Written;
        }
        b.Append(Level(Severity(experience, item)));
        if (item.Local) return b.Written;
        if (Source(alerts, item.Kind) is { Square.Length: > 0 } placed) { b.Append(", "); b.Append(placed.Square); }
        if (item.Kind == PlayerAlertState.SupplyCritical) Count(ref b, experience.CriticalSupplyUnits, "Alert.Unit", "Alert.Units");
        else if (item.Kind == PlayerAlertState.ProductionBlocked) Count(ref b, experience.BlockedProductionFacilities, "Alert.Facility", "Alert.Facilities");
        else if (item.Kind == PlayerAlertState.CargoFleetShortage && Source(alerts, item.Kind)?.Fleet is { } fleet)
        {
            Count(ref b, fleet.BacklogRequests, "Alert.Loads", "Alert.Loads");
            Count(ref b, fleet.ActiveTrucks, "Alert.Trucks", "Alert.Trucks");
        }
        return b.Written;
    }

    /// <summary>How long the condition lasts, for the end of the detail line. It is not part of the detail, because a card closes when its words change.</summary>
    public static int Age(Span<char> buffer, PresentationSnapshot? snapshot, in AlertNotification item)
    {
        if (snapshot is null || item.Hidden > 0 || item.Feedback || item.Local ||
            Source(ActionableAlertSnapshot.Resolve(snapshot), item.Kind) is not { } alert || alert.Identity.Started.Value > snapshot.Tick.Value) return 0;
        ", ".CopyTo(buffer);
        return 2 + ReadoutFormat.ShortClock(buffer[2..], TimeSpan.FromTicks((long)(snapshot.Tick.Value - alert.Identity.Started.Value) * snapshot.TickDuration.Ticks));
    }

    /// <summary>The title without the limit of a row on the screen.</summary>
    public static string FullTitle(in PlayerExperienceSnapshot experience, ActionableAlertSnapshot? alerts, in AlertNotification item, string localFeedback = "")
    {
        if (item is { Hidden: 0, Local: true }) return HudText.Say(localFeedback);
        if (item is { Hidden: 0, Feedback: false } && Source(alerts, item.Kind) is { } source) return HudText.Say(source.Label);
        Span<char> title = stackalloc char[Capacity];
        return Title(experience, alerts, item, title, localFeedback).ToString();
    }

    /// <summary>Title and detail as one line of the report list.</summary>
    public static string Line(in PlayerExperienceSnapshot experience, ActionableAlertSnapshot? alerts, in AlertNotification item, string localFeedback = "")
    {
        Span<char> detail = stackalloc char[Capacity];
        return $"{FullTitle(experience, alerts, item, localFeedback)}. {Detail(experience, alerts, item, detail)}";
    }

    internal static ActionableAlert? Source(ActionableAlertSnapshot? alerts, PlayerAlertState kind)
    {
        if (alerts is not null)
            for (int i = 0; i < alerts.Alerts.Count; i++)
                if (alerts.Alerts[i].Identity.Kind == kind) return alerts.Alerts[i];
        return null;
    }

    private static void Count(ref ResourcePowerHudRenderer.HudTextBuilder b, int count, string one, string many)
    {
        if (count <= 0) return;
        b.Append(", "); b.Append(count); b.Append(" "); b.Append(HudText.Get(count == 1 ? one : many));
    }

    public static HudAlertSeverity Severity(in PlayerExperienceSnapshot experience, in AlertNotification item) =>
        item.Local ? HudAlertSeverity.Information : item.Feedback ? experience.Feedback.State switch
        { PlayerCommandFeedbackState.Rejected or PlayerCommandFeedbackState.Partial => HudAlertSeverity.Warning, _ => HudAlertSeverity.Information }
        : ResourcePowerHudModel.ResolveAlertSeverity(item.Kind);

    public static bool Truncated(ReadOnlySpan<char> text, float width, float size)
    {
        if (text.IndexOfAny('\r', '\n') >= 0) return true;
        return UiFontMetrics.Default.FitPrefix(text, MathF.Max(1, width), size, false) < text.Length;
    }

    public static ReadOnlySpan<char> Ellipsized(ReadOnlySpan<char> text, float width, float size, Span<char> output)
    {
        int newline = text.IndexOfAny('\r', '\n');
        var first = newline >= 0 ? text[..newline] : text;
        bool clipped = newline >= 0 || UiFontMetrics.Default.FitPrefix(first, MathF.Max(1, width), size, false) < first.Length;
        float allowance = clipped ? MathF.Max(0, width - UiFontMetrics.Default.Measure("…", size)) : width;
        int count = Math.Min(output.Length - (clipped ? 1 : 0), UiFontMetrics.Default.FitPrefix(first, allowance, size, false));
        first[..count].CopyTo(output);
        if (clipped) output[count++] = '…';
        return output[..count];
    }

    public static ulong Revision(ReadOnlySpan<char> text)
    { ulong hash = 14695981039346656037; foreach (char c in text) hash = unchecked((hash ^ c) * 1099511628211); return hash; }

    public static ReadOnlySpan<char> Line(ReadOnlySpan<char> text, float width, float size, out int consumed, bool bold = false)
    {
        int newline = text.IndexOf('\n');
        var paragraph = newline < 0 ? text : text[..newline];
        int length = UiFontMetrics.Default.FitPrefix(paragraph, width, size, bold);
        if (length < paragraph.Length) { int space = paragraph[..length].LastIndexOf(' '); if (space > 0) length = space; }
        consumed = length;
        if (consumed == 0 && paragraph.Length > 0) { int next = 0; _ = UiFontMetrics.Default.Next(paragraph, ref next); consumed = next; }
        while (consumed < text.Length && text[consumed] is ' ' or '\r') consumed++;
        if (consumed < text.Length && text[consumed] == '\n') consumed++;
        return paragraph[..length];
    }
}
