using System.Numerics;
using ForgeLine.Input;

namespace ForgeLine.Presentation;

internal sealed partial class PlayerActionRingHudRenderer
{
    private void EmitObjectRing(in PlayerActionPanelView panel, PlayerActionSnapshot? actions,
        in GameplayHudLayout layout, int width, int height)
    {
        var ring = panel.Ring;
        var geometry = ring.Geometry;
        if (!ring.Resolved || !geometry.IsValid || ring.Opacity <= 0) return;
        float scale = geometry.ContentScale, opacity = Math.Clamp(ring.Opacity, 0, 1);
        _scale = scale;
        // Tether is decoration only. Its width is one physical pixel and never owns input.
        Vector2 delta = geometry.Anchor - geometry.Center;
        if (delta.LengthSquared() > 9)
        {
            Vector2 end = geometry.Center + Vector2.Normalize(delta) * geometry.InnerRadius;
            Vector2 normal = Vector2.Normalize(new Vector2(-delta.Y, delta.X)) * .65f;
            RingQuad(geometry.Anchor - normal, geometry.Anchor + normal, end + normal, end - normal,
                GameplayHudVisualStyle.TextSecondary with { W = .6f * opacity }, width, height);
        }
        Span<char> valueBuffer = stackalloc char[96];
        for (int i = 0; i < 8; i++)
        {
            var slot = ring.Slots[i];
            if (!slot.Present) continue;
            var target = slot.Target;
            bool navigation = slot.Navigation != ActionRingNavigation.None;
            bool mode = target.Kind == PlayerActionDockControlKind.Mode;
            bool item = target.Kind == PlayerActionDockControlKind.Item;
            bool orderItem = item && panel.Mode == PlayerActionPanelMode.Logistics &&
                actions?.Logistics is { } orderList && target.ItemIndex >= orderList.OrderStartIndex &&
                target.ItemIndex < orderList.ItemCount;
            bool orderDetail = ring.Level == ActionRingLevel.Parameters && panel.Mode == PlayerActionPanelMode.Logistics &&
                actions?.Logistics is { } detailList && panel.SelectedIndex >= detailList.OrderStartIndex &&
                panel.SelectedIndex < detailList.ItemCount && i < 6;
            bool coreStock = ring.Level == ActionRingLevel.Parameters && panel.Mode == PlayerActionPanelMode.Logistics &&
                actions?.Logistics is { IsCommandCore: true } core && panel.SelectedIndex >= 0 && panel.SelectedIndex < core.Policies.Count;
            bool bandControl = target.Kind is PlayerActionDockControlKind.DecreaseMinimum or PlayerActionDockControlKind.IncreaseMinimum or
                PlayerActionDockControlKind.DecreaseMaximum or PlayerActionDockControlKind.IncreaseMaximum;
            bool activeStockField = coreStock && bandControl &&
                (target.Kind is PlayerActionDockControlKind.DecreaseMinimum or PlayerActionDockControlKind.IncreaseMinimum
                    ? panel.StockThresholdField == PlayerStockThresholdField.Minimum
                    : panel.StockThresholdField == PlayerStockThresholdField.Maximum);
            bool enabled = slot.Enabled && (slot.Navigation == ActionRingNavigation.GroupControl ? ring.Group?.Participants(target.ItemIndex) > 0 : navigation || mode || PlayerActionDockHudModel.CanUseControl(item ? PlayerActionDockControlKind.Activate : target.Kind,
                panel.Mode, target.ItemIndex, panel, actions));
            if (orderItem || orderDetail) enabled = true;
            bool hovered = ring.Open && ring.HoveredSlot == i;
            bool pending = panel.ContextualPending && item && panel.SelectedIndex == target.ItemIndex;
            Vector4 fill = RadialActionVisuals.Background(enabled, hovered, ring.Pressed && hovered, pending, opacity);
            if (_displaySettings.HighContrast) fill = new(0, 0, 0, opacity);
            RingSegment(geometry, i, fill, width, height);
            RingScale(geometry, i, enabled, hovered, scale, opacity, width, height);
            if (activeStockField && !hovered)
                RingHoverArc(geometry, i, GameplayHudVisualStyle.Focus with { W = opacity },
                    RadialActionVisuals.HoverArcWidth(scale), width, height);
            if (hovered)
                RingHoverArc(geometry, i, RadialActionVisuals.HoverArc(enabled, ring.Pressed, pending, opacity),
                    RadialActionVisuals.HoverArcWidth(scale), width, height);
            bool unavailableGlobal = ring.Global && slot.Key.Kind == 255;
            string label = coreStock && target.Kind == PlayerActionDockControlKind.Activate ? "APPLY STOCK" :
                coreStock && target.Kind == PlayerActionDockControlKind.Cancel ? "REMOVE RULE" : orderDetail ? i switch
            {
                0 => "ORDER ID", 1 => "STATUS", 2 => "RESOURCE", 3 => "QUANTITY",
                4 => "SOURCE", _ => "DESTINATION"
            } : orderItem ? "ORDER" : unavailableGlobal ? "NO TARGET" : slot.Navigation switch
            {
                ActionRingNavigation.Group => "GROUP",
                ActionRingNavigation.GroupControl =>
                    target.ItemIndex == 11 && ring.Group?.CanCreateCargoConvoy == true
                        ? "CREATE CONVOY" : GroupActionRingContext.Label(target.ItemIndex),
                ActionRingNavigation.Back => "BACK", ActionRingNavigation.Close => "CLOSE",
                ActionRingNavigation.Next => "MORE ITEMS", ActionRingNavigation.Previous => "PREVIOUS ITEMS",
                ActionRingNavigation.Parameters => "PARAMETERS", ActionRingNavigation.NextItem => "NEXT ITEM",
                _ => mode ? PlayerActionDockHudModel.ResolveModeLabel(target.Mode) :
                    item ? PlayerActionDockHudModel.ResolveItemTitle(panel.Mode, target.ItemIndex, actions) :
                    target.Kind == PlayerActionDockControlKind.Cancel &&
                    panel.Mode == PlayerActionPanelMode.Logistics &&
                    actions?.Logistics?.SelectedConvoy is not null ? "DISBAND" :
                    target.Kind == PlayerActionDockControlKind.Activate ? PlayerActionDockHudModel.ResolvePrimaryActionLabel(panel.Mode, target.ItemIndex, actions) :
                    PlayerActionDockHudModel.ResolveFooterLabel(target.Kind, panel.Mode)
            };
            Vector4 text = enabled ? TextColor : MutedTextColor; text.W *= opacity;
            var costs = item || !navigation && target.Kind == PlayerActionDockControlKind.Activate
                ? PlayerActionDockHudModel.ResolveCosts(panel.Mode, target.ItemIndex, actions) : null;
            string key = "";
            var value = new HudTextBuilder(valueBuffer);
            if (slot.Navigation == ActionRingNavigation.GroupControl && ring.Group is { } group)
            { if (group.HasOperationalFacts && ring.GroupFactsCurrent) value.Append(group.Participants(target.ItemIndex)); else value.Append("UPDATING"); value.Append(" / "); value.Append(group.SelectedCount); }
            else if (slot.Navigation == ActionRingNavigation.Group && ring.Group is { } summary)
            { value.Append("SELECTED "); value.Append(summary.Count); }
            else if (unavailableGlobal) value.Append(
                panel.Mode is PlayerActionPanelMode.Tactical or PlayerActionPanelMode.Supply
                    ? "SELECT UNIT" : "SELECT BUILDING");
            else if (item && panel.Mode == PlayerActionPanelMode.Tactical && ring.Group is { } participants && actions?.Tactical is { } tactical)
            {
                if (!participants.MatchesSelection(tactical.SelectedEntities)) value.Append("UPDATING");
                else if (!PlayerActionDockHudModel.ResolveItemState(panel.Mode,target.ItemIndex,actions,false).CanActivate) value.Append("BLOCKED");
                else { value.Append(tactical.EligibleCount(target.ItemIndex)); value.Append("/");
                    value.Append(participants.SelectedCount); value.Append(" ELIGIBLE"); }
            }
            else if (orderDetail && actions?.Logistics is { } details)
                AppendOrderDetail(ref value, details.Orders[panel.SelectedIndex - details.OrderStartIndex], i);
            else if (orderItem && actions?.Logistics is { } itemOrders)
            {
                var order = itemOrders.Orders[target.ItemIndex - itemOrders.OrderStartIndex];
                value.Append("#"); value.Append(order.RequestId.Value);
                value.Append(" "); value.Append(OrderState(order.State));
            }
            else if (coreStock && bandControl && actions?.Logistics is { } bandStock)
            {
                if (activeStockField) value.Append("EDIT ");
                if (!enabled) value.Append(PlayerActionDockHudModel.DecideBandAdjustment(panel, bandStock, target.Kind).Reason);
                else value.Append(target.Kind is PlayerActionDockControlKind.DecreaseMinimum or PlayerActionDockControlKind.IncreaseMinimum
                    ? panel.StockMinimum : panel.StockMaximum, "F0");
            }
            else if (coreStock && target.Kind == PlayerActionDockControlKind.Activate)
            {
                value.Append(panel.StockConflict ? "REVIEW / MIN " : "MIN "); value.Append(panel.StockMinimum, "F0");
                value.Append(" / MAX "); value.Append(panel.StockMaximum, "F0");
            }
            else if (coreStock && target.Kind == PlayerActionDockControlKind.Cancel)
                value.Append("AUTO REFILL");
            else if (!navigation && !mode && !item && panel.Mode == PlayerActionPanelMode.Logistics &&
                actions?.Logistics is { } requirements && panel.SelectedIndex >= requirements.Policies.Count &&
                target.Kind is PlayerActionDockControlKind.Decrease or PlayerActionDockControlKind.Increase)
            { value.Append("STEPS "); value.Append(panel.LogisticsSteps); }
            else if (!navigation && !mode && !item && !enabled &&
                panel.Mode == PlayerActionPanelMode.Logistics &&
                actions?.Logistics is { } stock &&
                panel.SelectedIndex < stock.Policies.Count &&
                target.Kind is PlayerActionDockControlKind.Decrease or PlayerActionDockControlKind.Increase)
            {
                var reason = PlayerActionDockHudModel.DecideStockAdjustment(panel, stock,
                    target.Kind == PlayerActionDockControlKind.Increase ? 1 : -1);
                value.Append(reason.Reason);
            }
            else if (!navigation && !mode && !item)
            { AppendRingParameter(ref value, target.Kind, panel); key = (panel.Bindings ?? GameplayBindingRegistry.Default).Prompt(ParameterAction(target.Kind)); }
            else if (mode && target.Mode == PlayerActionPanelMode.Logistics &&
                actions?.Logistics?.SelectedConvoy is { } convoy)
            {
                value.Append("CVY ");
                value.Append(convoy.TruckCount);
                value.Append(" ");
                value.Append(PlayerActionDockHudModel.ResolveCargoConvoyStatusLabel(convoy.Status));
            }
            else if (mode && target.Mode == PlayerActionPanelMode.Logistics && actions?.Logistics is { } logisticsSummary)
            { value.Append("ORDERS "); value.Append(logisticsSummary.TotalOrderCount); }
            else if (item && panel.Mode == PlayerActionPanelMode.Logistics &&
                actions?.BridgeRepairs.Count > 0 && target.ItemIndex < actions.BridgeRepairs.Count)
            {
                var repair = actions.BridgeRepairs[target.ItemIndex];
                value.Append("HP "); value.Append((int)repair.Health); value.Append("/");
                value.Append((int)repair.MaximumHealth); value.Append(" / ");
                value.Append(repair.Paid ? "KIT PAID" : "120 ST / 20 EL");
            }
            else if (item && panel.Mode == PlayerActionPanelMode.Logistics &&
                actions?.Logistics is { } stockRows &&
                target.ItemIndex >= 0 && target.ItemIndex < stockRows.Policies.Count)
            {
                // The entry describes accepted simulation state, not the
                // separately editable PRIOR value on the parameter page.
                var stockPolicy = stockRows.Policies[target.ItemIndex];
                if (stockRows.IsCommandCore)
                {
                    value.Append(stockPolicy.CurrentQuantity, "F0");
                    if (stockPolicy.InboundStatus == "ABOVE CONFIGURED MAXIMUM") value.Append(" / OVER MAX");
                    else if (stockPolicy.InboundStatus == "MAXIMUM STOCK REACHED") value.Append(" / FULL");
                    else if (!stockPolicy.HasPolicy) value.Append(" / SET MIN MAX");
                    else if (!stockPolicy.Enabled) value.Append(" / OFF");
                    else if (stockPolicy.FailureReason != ForgeLine.Game.LogisticsTransportRequestFailureReason.None)
                    { value.Append(" / "); value.Append(PlayerActionDockHudModel.ResolveTransportFailureLabel(stockPolicy.FailureReason)); }
                    else { value.Append(" / "); value.Append(PlayerActionDockHudModel.ResolveDistributionStateLabel(stockPolicy.DistributionState)); }
                }
                else
                {
                value.Append(PlayerActionDockHudModel.ResolveLogisticsPriorityLabel(stockPolicy.Priority));
                if (stockPolicy.DispatchPriority != stockPolicy.Priority &&
                    stockPolicy.Enabled)
                {
                    value.Append(">");
                    value.Append(PlayerActionDockHudModel.ResolveLogisticsPriorityLabel(stockPolicy.DispatchPriority));
                }
                if (stockPolicy.InboundStatus == "ABOVE CONFIGURED MAXIMUM") value.Append(" / OVER MAX");
                else if (stockPolicy.InboundStatus == "MAXIMUM STOCK REACHED") value.Append(" / FULL");
                else if (!stockPolicy.Enabled) value.Append(" / OFF");
                else if (stockPolicy.FailureReason != ForgeLine.Game.LogisticsTransportRequestFailureReason.None)
                {
                    value.Append(" / ");
                    value.Append(PlayerActionDockHudModel.ResolveTransportFailureLabel(stockPolicy.FailureReason));
                }
                else if (stockPolicy.DistributionState != PlayerDistributionActionState.None)
                {
                    value.Append(" / ");
                    value.Append(PlayerActionDockHudModel.ResolveDistributionStateLabel(stockPolicy.DistributionState));
                }
                else value.Append(" / IDLE");
                }
            }
            else if (item && panel.Mode == PlayerActionPanelMode.Tactical)
            {
                var state = PlayerActionDockHudModel.ResolveItemState(panel.Mode, target.ItemIndex, actions,
                    panel.ContextualPending && panel.ContextualActivationTick == actions?.Tick);
                if (!state.CanActivate) value.Append(state.DisabledReason);
            }
            else if (item)
            {
                var state = PlayerActionDockHudModel.ResolveItemState(panel.Mode, target.ItemIndex, actions,
                    panel.ContextualPending && panel.ContextualActivationTick == actions?.Tick);
                if (!state.CanActivate) value.Append(state.DisabledReason);
                else if (costs is null) value.Append(PlayerActionDockHudModel.ResolvePrimaryActionLabel(panel.Mode, target.ItemIndex, actions));
            }
            else if (slot.Navigation == ActionRingNavigation.NextItem)
                value.Append(PlayerActionDockHudModel.ResolveItemTitle(panel.Mode, ring.Slots[0].Target.ItemIndex, actions));
            if (mode) key = PlayerActionDockHudModel.ResolveModeShortcut(target.Mode, panel.Bindings);
            else if (item && panel.Mode == PlayerActionPanelMode.Tactical && GameplayBindingRegistry.HasTacticalAction(target.ItemIndex))
                key = (panel.Bindings ?? GameplayBindingRegistry.Default).Prompt(GameplayBindingRegistry.TacticalAction(target.ItemIndex));
            // A missing amount is marked in the price. Any other reason is written out, and the card beside the ring names the price.
            bool priced = costs is { Count: > 0 } && (enabled || MissesOnlyMaterial(costs, value.Written));
            var sign = slot.Navigation == ActionRingNavigation.GroupControl ? OrderSigns.Group(target.ItemIndex) :
                navigation ? OrderSigns.Navigation(slot.Navigation) : mode ? OrderSigns.Mode(target.Mode) :
                orderItem ? OrderSign.Transport : orderDetail ? OrderSign.List :
                item ? OrderSigns.Item(panel.Mode, target.ItemIndex, actions) : OrderSigns.Control(target.Kind, panel.Mode);
            var picture = item && sign == OrderSign.None ? PlayerActionDockHudModel.ResolveItemIcon(panel.Mode, target.ItemIndex, actions) : RtsUiIcon.None;
            EmitRingContent(geometry, i, sign, picture, label, key, value.Written, priced ? costs : null, enabled, text, scale, width, height);
        }
    }

    private static bool MissesOnlyMaterial(IReadOnlyList<PlayerActionResourceAmount> costs, ReadOnlySpan<char> reason)
    {
        if (reason is not ("MISSING MATERIALS" or "MISSING INPUT" or "MATERIALS")) return false;
        for (int i = 0; i < costs.Count; i++) if (!costs[i].IsAvailable) return true;
        return false;
    }

    /// <summary>The sign with its key, the name, and the price or the state, as one block in the middle of the field.</summary>
    private void EmitRingContent(in RadialActionLayout geometry, int slot, OrderSign sign, RtsUiIcon picture, string label, string key,
        ReadOnlySpan<char> state, IReadOnlyList<PlayerActionResourceAmount>? costs, bool enabled, Vector4 color, float scale, int width, int height)
    {
        Vector2 center = geometry.LabelCenter(slot);
        float half = geometry.LabelHalfWidth, line = 15 * scale;
        Span<Range> names = stackalloc Range[2], states = stackalloc Range[2];
        string name = HudText.Short(label);
        int nameCount = WrapRing(name, half * 2, scale, true, names, out float nameSize);
        Span<char> spoken = stackalloc char[160];
        var words = HudText.SayShort(state, spoken);
        float stateSize = 14 * scale;
        int priceRows = costs is null ? 0 : (Math.Min(costs.Count, 4) + 1) / 2;
        int stateCount = costs is not null || words.IsEmpty ? 0 : WrapRing(words, half * 2, scale, false, states, out stateSize);
        // With four lines the sign gets smaller, so that the block stays inside the field.
        float icon = (nameCount + priceRows + stateCount > 3 ? 19 : 24) * scale;
        float total = icon + 2 * scale + (nameCount + priceRows + stateCount) * line, y = center.Y - total / 2;
        var tint = enabled ? new Vector4(1, 1, 1, color.W) : color;
        key = key switch { "LEFT" => "\u2190", "RIGHT" => "\u2192", "UP" => "\u2191", "DOWN" => "\u2193", "ENTER" => "\u21B5", _ => key };
        bool shownKey = key.Length is > 0 and <= 6 && key is not ("UNBOUND" or "CAMERA KEY");
        float keyWidth = shownKey ? MathF.Max(16 * scale, UiFontMetrics.Default.Measure(key, 14 * scale, true) + 6 * scale) : 0;
        float x = center.X - (icon + (shownKey ? 4 * scale + keyWidth : 0)) / 2;
        if (picture != RtsUiIcon.None) _skin.Icon(picture, x, y, icon, enabled ? tint : new(.55f, .55f, .55f, color.W));
        else _skin.Order(sign, x, y, icon, tint);
        if (shownKey)
        {
            var cap = new HudRect(x + icon + 4 * scale, y + (icon - 18 * scale) / 2, keyWidth, 18 * scale);
            Outline(cap, MathF.Max(1, scale), GameplayHudVisualStyle.TextSecondary with { W = .8f * color.W }, width, height);
            _text.AddCentered(key, cap, 14 * scale, color, width, height, true);
        }
        y += icon + 2 * scale;
        for (int i = 0; i < nameCount; i++, y += line) EmitRingLine(name, names[i], center.X, y, half, nameSize, line, color, true, width, height);
        for (int i = 0; i < stateCount; i++, y += line) EmitRingLine(words, states[i], center.X, y, half, stateSize, line, enabled ? MutedTextColor with { W = color.W } : GameplayHudVisualStyle.Warning with { W = color.W }, false, width, height);
        for (int row = 0; row < priceRows; row++, y += line) EmitPrice(costs!, row * 2, center.X, y, half, line, scale, color, width, height);
    }

    private void EmitRingLine(ReadOnlySpan<char> text, Range range, float x, float y, float half, float size, float line, Vector4 color, bool bold, int width, int height)
    {
        Span<char> buffer = stackalloc char[96];
        var part = text[range].Trim();
        int length = 0;
        foreach (char letter in part) if (letter != SoftHyphen && length < buffer.Length - 1) buffer[length++] = letter;
        if (range.End.GetOffset(text.Length) is var end && end < text.Length && end > 0 && text[end - 1] == SoftHyphen) buffer[length++] = '-';
        _text.AddCentered(buffer[..length], new(x - half, y, half * 2, line), size, color, width, height, bold);
    }

    /// <summary>Two resources next to each other: the sign and the amount, in the warning color where it is missing.</summary>
    private void EmitPrice(IReadOnlyList<PlayerActionResourceAmount> costs, int first, float x, float y, float half, float line, float scale, Vector4 color, int width, int height)
    {
        float icon = 14 * scale, gap = 2 * scale, between = 6 * scale, size = 14 * scale, total = 0;
        int count = Math.Min(2, costs.Count - first);
        Span<char> digits = stackalloc char[16];
        Span<float> widths = stackalloc float[2];
        for (int i = 0; i < count; i++)
        {
            costs[first + i].RequiredQuantity.TryFormat(digits, out int length, "0", System.Globalization.CultureInfo.InvariantCulture);
            widths[i] = UiFontMetrics.Default.Measure(digits[..length], size, true);
            total += icon + gap + widths[i] + (i > 0 ? between : 0);
        }
        if (total > half * 2) { between -= total - half * 2; total = half * 2; }
        x -= total / 2;
        for (int i = 0; i < count; i++)
        {
            var cost = costs[first + i];
            cost.RequiredQuantity.TryFormat(digits, out int length, "0", System.Globalization.CultureInfo.InvariantCulture);
            _skin.Icon(ResourcePowerHudModel.GetResourceIcon(cost.ResourceId), x, y + (line - icon) / 2, icon, new(1, 1, 1, color.W));
            x += icon + gap;
            _text.AddCentered(digits[..length], new(x, y, widths[i] + 1, line), size, (cost.IsAvailable ? TextColor : GameplayHudVisualStyle.Warning) with { W = color.W }, width, height, true);
            x += widths[i] + between;
        }
    }

    internal const char SoftHyphen = '\u00AD';

    /// <summary>One or two lines of 14 pixels at scale 1. Only a narrow ring uses smaller letters before a word is cut.</summary>
    internal static int WrapRing(ReadOnlySpan<char> text, float width, float scale, bool bold, Span<Range> lines, out float size)
    {
        int count = 0;
        foreach (float candidate in stackalloc[] { 14 * scale, 11.5f * scale })
        {
            size = candidate;
            int rest = 0;
            count = 0;
            while (rest < text.Length && count < lines.Length)
            {
                int length = RingPrefix(text[rest..], width, candidate, bold, count == lines.Length - 1);
                lines[count++] = rest..(rest + length);
                rest += length;
            }
            if (rest >= text.Length && Fits(text, lines[..count], width, candidate, bold)) return count;
        }
        size = 14 * scale;
        return count;
    }

    private static bool Fits(ReadOnlySpan<char> text, ReadOnlySpan<Range> lines, float width, float size, bool bold)
    {
        foreach (Range line in lines) if (Measure(text[line].Trim(), size, bold) > width) return false;
        return true;
    }

    private static float Measure(ReadOnlySpan<char> text, float size, bool bold)
    {
        float hidden = 0;
        int count = text.Count(SoftHyphen);
        if (count > 0) hidden = count * UiFontMetrics.Default.Measure([SoftHyphen], size, bold);
        return UiFontMetrics.Default.Measure(text, size, bold) - hidden + (text.EndsWith([SoftHyphen]) ? UiFontMetrics.Default.Measure("-", size, bold) : 0);
    }

    private static int RingPrefix(ReadOnlySpan<char> text, float width, float size, bool bold, bool last)
    {
        if (last || Measure(text, size, bold) <= width) return text.Length;
        int best = 0;
        for (int i = 0; i < text.Length; i++)
            if (text[i] is ' ' or SoftHyphen && (best == 0 || Measure(text[..(i + 1)].TrimEnd(), size, bold) <= width)) best = i + 1;
        return best > 0 ? best : text.Length;
    }

    private static string OrderState(ForgeLine.Game.LogisticsTransportRequestState state) => state switch
    {
        ForgeLine.Game.LogisticsTransportRequestState.Pending => "PENDING",
        ForgeLine.Game.LogisticsTransportRequestState.Assigned => "ASSIGNED",
        ForgeLine.Game.LogisticsTransportRequestState.InTransit => "IN TRANSIT",
        ForgeLine.Game.LogisticsTransportRequestState.RetryPending => "RETRY",
        ForgeLine.Game.LogisticsTransportRequestState.Failed => "FAILED",
        _ => "UNKNOWN"
    };

    private static void AppendOrderDetail(ref HudTextBuilder value, in PlayerLogisticsOrderReadModel order, int slot)
    {
        switch (slot)
        {
            case 0:
                value.Append("#"); value.Append(order.RequestId.Value);
                break;
            case 1:
                value.Append(OrderState(order.State));
                if (order.FailureReason != ForgeLine.Game.LogisticsTransportRequestFailureReason.None)
                {
                    value.Append(" ");
                    value.Append(PlayerActionDockHudModel.ResolveTransportFailureLabel(order.FailureReason));
                }
                break;
            case 2:
                value.Append(order.ResourceName);
                break;
            case 3:
                value.Append(order.RequestedQuantity, "F0");
                value.Append(" / LOAD "); value.Append(order.LoadedQuantity, "F0");
                if (order.AssignedTruck.IsValid)
                { value.Append(" TRK "); value.Append(order.AssignedTruck.Index); }
                break;
            case 4:
                value.Append(order.OriginName);
                break;
            case 5:
                value.Append(order.DestinationName);
                break;
        }
    }

    private static void AppendRingParameter(ref HudTextBuilder text, PlayerActionDockControlKind kind, in PlayerActionPanelView panel)
    {
        if (kind == PlayerActionDockControlKind.CyclePrimary)
            text.Append(panel.Mode == PlayerActionPanelMode.Supply ? PlayerActionDockHudModel.ResolveSupplyPriorityLabel(panel.SupplyPriority) :
                panel.Mode == PlayerActionPanelMode.Logistics ? PlayerActionDockHudModel.ResolveLogisticsPriorityLabel(panel.LogisticsPriority) :
                PlayerActionDockHudModel.ResolvePriorityLabel(panel.Priority));
        else if (kind == PlayerActionDockControlKind.CycleSecondary)
        {
            if (panel.Mode == PlayerActionPanelMode.Production) text.Append(PlayerActionDockHudModel.ResolveProductionModeLabel(panel.ProductionMode));
            else if (panel.Mode == PlayerActionPanelMode.Supply) text.Append(panel.AutomaticResupplyEnabled ? "AUTO ON" : "AUTO OFF");
            else text.Append(panel.StockThresholdField switch { PlayerStockThresholdField.Minimum => "MINIMUM", PlayerStockThresholdField.Maximum => "MAXIMUM", _ => "TARGET" });
        }
        else if (kind is PlayerActionDockControlKind.Decrease or PlayerActionDockControlKind.Increase)
        {
            if (panel.Mode == PlayerActionPanelMode.Supply)
            { text.Append((panel.SelectedIndex == 0 ? panel.AutomaticFuelThreshold : panel.AutomaticAmmunitionThreshold) * 100, "F0"); text.Append("%"); }
            else text.Append(panel.Mode == PlayerActionPanelMode.Logistics ? panel.StockThresholdField switch
                { PlayerStockThresholdField.Minimum => panel.StockMinimum, PlayerStockThresholdField.Maximum => panel.StockMaximum, _ => panel.StockTarget } :
                panel.DesiredStockQuantity, "F0");
        }
    }

    private static GameplayAction ParameterAction(PlayerActionDockControlKind kind) => kind switch
    {
        PlayerActionDockControlKind.Activate => GameplayAction.Activate, PlayerActionDockControlKind.Cancel => GameplayAction.CancelJob,
        PlayerActionDockControlKind.CyclePrimary => GameplayAction.PrimarySetting, PlayerActionDockControlKind.CycleSecondary => GameplayAction.SecondarySetting,
        PlayerActionDockControlKind.Decrease => GameplayAction.Decrease, _ => GameplayAction.Increase
    };

    /// <summary>
    /// The edge of a field looks like the scale of an instrument. A field that cannot be used has only the marks and no line,
    /// so it is recognizable without color.
    /// </summary>
    private void RingScale(in RadialActionLayout geometry, int slot, bool enabled, bool hovered, float scale, float opacity, int width, int height)
    {
        var line = GameplayHudVisualStyle.TextSecondary with { W = (hovered ? .95f : enabled ? .7f : .4f) * opacity };
        float start = geometry.Start(slot), end = geometry.End(slot), thin = MathF.Max(1, scale);
        if (enabled) RingArc(geometry, slot, geometry.OuterRadius - thin, geometry.OuterRadius, line, 12, width, height);
        if (enabled) RingArc(geometry, slot, geometry.InnerRadius, geometry.InnerRadius + thin, line, 6, width, height);
        const int marks = 8;
        for (int i = 0; i <= marks; i++)
        {
            float length = (i is 0 or marks or marks / 2 ? 7 : 4) * scale;
            var direction = RadialActionLayout.Direction(start + (end - start) * i / marks);
            var side = new Vector2(-direction.Y, direction.X) * thin * .5f;
            Vector2 outer = geometry.Center + direction * geometry.OuterRadius, inner = outer - direction * length;
            RingQuad(inner - side, outer - side, outer + side, inner + side, line, width, height);
        }
    }

    private void RingArc(in RadialActionLayout geometry, int slot, float inner, float outer, Vector4 color, int steps, int width, int height)
    {
        float start = geometry.Start(slot), end = geometry.End(slot);
        for (int i = 0; i < steps; i++)
        {
            Vector2 a = RadialActionLayout.Direction(start + (end - start) * i / steps), b = RadialActionLayout.Direction(start + (end - start) * (i + 1) / steps), c = geometry.Center;
            RingQuad(c + a * inner, c + a * outer, c + b * outer, c + b * inner, color, width, height);
        }
    }

    private void Outline(in HudRect r, float line, Vector4 color, int width, int height)
    {
        void Box(float x, float y, float w, float h) => RingQuad(new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h), color, width, height);
        Box(r.X, r.Y, r.Width, line); Box(r.X, r.Bottom - line, r.Width, line);
        Box(r.X, r.Y, line, r.Height); Box(r.Right - line, r.Y, line, r.Height);
    }

    private void RingSegment(in RadialActionLayout geometry, int slot, Vector4 color, int width, int height)
    {
        const int steps = 20;
        float start = geometry.Start(slot), end = geometry.End(slot);
        for (int j = 0; j < steps; j++)
        {
            float a = start + (end - start) * j / steps, b = start + (end - start) * (j + 1) / steps;
            Vector2 da = RadialActionLayout.Direction(a), db = RadialActionLayout.Direction(b), c = geometry.Center;
            float inner = geometry.InnerRadius, outer = geometry.OuterRadius;
            RingQuad(c + da * inner, c + da * outer, c + db * outer, c + db * inner, color, width, height);
            Vector4 clear = color with { W = 0 };
            RingQuadGradient(c + da * (inner - 1), c + da * inner, c + db * inner, c + db * (inner - 1),
                clear, color, color, clear, width, height);
            RingQuadGradient(c + da * outer, c + da * (outer + 1), c + db * (outer + 1), c + db * outer,
                color, clear, clear, color, width, height);
        }
    }
    private void RingHoverArc(in RadialActionLayout geometry, int slot, Vector4 color, float thickness, int width, int height)
    {
        const int steps = 20;
        float outer = geometry.OuterRadius - 1;
        float inner = MathF.Max(geometry.InnerRadius + 1, outer - thickness);
        float start = geometry.Start(slot), end = geometry.End(slot);
        for (int i = 0; i < steps; i++)
        {
            float a = start + (end - start) * i / steps;
            float b = start + (end - start) * (i + 1) / steps;
            Vector2 da = RadialActionLayout.Direction(a), db = RadialActionLayout.Direction(b), c = geometry.Center;
            RingQuad(c + da * inner, c + da * outer, c + db * outer, c + db * inner,
                color, width, height);
        }
    }

    private void RingQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector4 color, int width, int height) =>
        RingQuadGradient(a, b, c, d, color, color, color, color, width, height);
    private void RingQuadGradient(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector4 ca, Vector4 cb, Vector4 cc, Vector4 cd, int width, int height)
    {
        if (_vertexCount > MaxVertices - 6) return;
        _vertices[_vertexCount++] = new(RingNdc(a, width, height), ca);
        _vertices[_vertexCount++] = new(RingNdc(b, width, height), cb);
        _vertices[_vertexCount++] = new(RingNdc(c, width, height), cc);
        _vertices[_vertexCount++] = new(RingNdc(a, width, height), ca);
        _vertices[_vertexCount++] = new(RingNdc(c, width, height), cc);
        _vertices[_vertexCount++] = new(RingNdc(d, width, height), cd);
    }
    private static Vector2 RingNdc(Vector2 point, int width, int height) => new(point.X / width * 2 - 1, 1 - point.Y / height * 2);
}
