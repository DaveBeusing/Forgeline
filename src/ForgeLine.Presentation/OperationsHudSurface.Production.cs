using ForgeLine.Game;

namespace ForgeLine.Presentation;

internal sealed partial class OperationsHudSurface
{
    private void RenderProduction(in GameplayHudRenderContext context, in GlobalProductionView view)
    {
        var layout = context.Layout;
        var panel = _bounds;
        var selection = context.InformationLayer.SelectedEntities;
        var data = GlobalProductionSnapshot.Resolve(context.Snapshot);
        ProductionControl(layout, view, 26, "OPS");
        ProductionControl(layout, view, 3, view.Collapsed ? "OPEN" : "FOLD");
        ProductionControl(layout, view, 0, "CLOSE");
        Span<char> text = stackalloc char[192];
        var b = new OperationsTextBuilder(text);
        int factories = 0, orders = 0;
        if (data is not null)
            for (int i = 0; i < data.Factories.Count; i++)
                if (GlobalProductionSnapshot.Matches(data.Factories[i], view.Filter, selection))
                { factories++; orders += data.Factories[i].QueueCount; }
        bool deposits = view.Filter == GlobalProductionFilter.Deposits;
        b.Append(HudText.Get("Prod.Title")); b.Append(": "); b.Append(HudText.Get(FilterLabel(view.Filter))); b.Append(", ");
        if (deposits) { b.Number(data?.Deposits.Count ?? 0, "0"); b.Append(" "); b.Append(HudText.Get(data?.Deposits.Count == 1 ? "Prod.Deposit" : "Prod.Deposits")); }
        else
        {
            b.Number(factories, "0"); b.Append(" "); b.Word(factories == 1 ? "Prod.Factory" : "Prod.Factories");
            b.Number(orders, "0"); b.Append(" "); b.Append(HudText.Get(orders == 1 ? "Prod.Job" : "Prod.Jobs"));
        }
        if (!deposits && data?.Limited == true) b.Append("+");
        ProductionLine(panel, 32, b.Written, true);
        if (view.Collapsed) return;
        ProductionControl(layout, view, 1, FilterLabel(view.Filter));
        ProductionControl(layout, view, 2, "PAGE");
        if (deposits) { RenderDeposits(context, view, data); _bounds = panel; return; }
        ProductionControl(layout, view, 4, "INFO");
        for (int i = 0; i < GlobalProductionLayout.PageSize; i++)
        {
            var factory = data is null ? null : GlobalProductionLayout.Row(data, view, i, selection);
            b = new(text);
            if (factory is not null)
            {
                b.Append(HudText.Get(RoleLabel(factory.Capabilities))); b.Append(" "); b.Number(factory.Entity.Index, "0"); b.Append(": ");
                if (factory.Orders.Count > 0)
                { b.Append(HudText.Get(factory.Orders[0].Name)); b.Append(" "); b.Number(factory.Progress * 100, "0"); b.Append("%"); }
                else if (!factory.RepeatedUnit.IsSpecified) b.Append(HudText.Get("IDLE"));
                if (factory.RepeatedUnit.IsSpecified)
                { if (factory.Orders.Count > 0) b.Append(", "); b.Append(UnitMenuText.Text("Repeats", UnitMenuText.Name(CrewDisplay.NameOf(factory.RepeatedUnit)))); }
                if (factory.QueueCount > 1) { b.Append(", "); b.Number(factory.QueueCount,"0"); b.Append(" "); b.Append(HudText.Get("Prod.Jobs")); }
            }
            else if (i == 0) b.Append(HudText.Get(data is null ? "Prod.Waiting" : "Prod.NoMatch"));
            ProductionControl(layout, view, i+10, b.Written, factory is not null,
                factory?.Entity == view.Factory, factory?.BlockReason is not (null or UnitProductionBlockReason.None));
        }
        var selected = data?.Find(view.Factory);
        var order = GlobalProductionLayout.Order(selected, view.Request);
        if (selected is null) ProductionLine(panel, 234, HudText.Get("Prod.Select"));
        else if (view.DetailPage > 0 && order is not null && view.DetailPage <= order.Materials.Count)
        {
            var material = order.Materials[view.DetailPage-1];
            b = new(text); b.Append(HudText.Get(material.Name)); b.Append(": "); b.Word("Prod.Needs"); b.Number(material.Required,"0.##");
            b.Append(", "); b.Append(HudText.Get(order.InputsReserved ? "Prod.Held" : "Prod.NotHeld"));
            ProductionLine(panel, 234, b.Written, true);
            b = new(text);
            var stock = selected.StockIndex >= 0 && selected.StockIndex < data!.Stocks.Count ? data.Stocks[selected.StockIndex] : null;
            if (stock is not { Available: true }) b.Append(HudText.Get("Prod.NoStorage"));
            else
                for (int i=0;i<stock.Amounts.Count;i++)
                    if (stock.Amounts[i].Resource == material.Resource)
                    { b.Append(HudText.Get("Prod.Here")); b.Append(": "); b.Number(stock.Amounts[i].Available,"0.##"); b.Append(" "); b.Append(HudText.Get("Prod.Free")); b.Append(", "); b.Number(stock.Amounts[i].Reserved,"0.##"); b.Append(" "); b.Append(HudText.Get("Prod.Held")); break; }
            ProductionLine(panel, 252, b.Written);
            var sum = data!.Sum(material.Resource, view.Filter, selection);
            b = new(text); b.Append(HudText.Get("Prod.All")); b.Append(": "); b.Number(sum.Available,"0.##"); b.Append(" "); b.Append(HudText.Get("Prod.Free"));
            b.Append(", "); b.Number(sum.Reserved,"0.##"); b.Append(" "); b.Append(HudText.Get("Prod.Held"));
            ProductionLine(panel, 270, b.Written);
        }
        else
        {
            b = new(text); if (order is null) b.Append(HudText.Get(selected.Name));
            if (order is not null) { b.Append(HudText.Get(order.Name)); b.Append(", "); b.Word("Prod.Priority"); b.Append(HudText.Get(PriorityLabel(order.Priority))); }
            ProductionLine(panel, 234, b.Written, true);
            b = new(text); b.Append(HudText.Get(selected.BlockReason == UnitProductionBlockReason.None ? StatusLabel(selected.Status) : BlockLabel(selected.BlockReason)));
            if (order?.Paused == true) { b.Append(", "); b.Append(HudText.Get("Prod.OrderPaused")); }
            if (order is not null) { b.Append(", "); b.Append(HudText.Get(order.InputsReserved ? "Prod.InputsHeld" : "Prod.InputsMissing")); }
            ProductionLine(panel, 252, b.Written);
            b = new(text);
            b.Append(HudText.Get(selected.RallyPoint.HasValue ? "Prod.Rally" : "Prod.NoRally"));
            ProductionLine(panel, 270, string.IsNullOrEmpty(view.Feedback) ? b.Written : HudText.Say(view.Feedback));
        }
        bool visible = selected is not null && OperationsWorldOverlay.CanFocus(context.Snapshot, selected.Entity);
        ProductionControl(layout, view, 20, "FOCUS", visible);
        ProductionControl(layout, view, 21, "SELECT", visible);
        ProductionControl(layout, view, 22, "NEXT", selected?.Orders.Count > 1);
        ProductionControl(layout, view, 23, "CANCEL", order is not null);
        ProductionControl(layout, view, 24, "PRIO", order is not null);
        ProductionControl(layout, view, 25, "RALLY", visible);
        _bounds = panel;
    }

    private void RenderDeposits(in GameplayHudRenderContext context, in GlobalProductionView view, GlobalProductionSnapshot? data)
    {
        Span<char> text = stackalloc char[192], amount = stackalloc char[96];
        for (int i = 0; i < GlobalProductionLayout.PageSize; i++)
        {
            var b = new OperationsTextBuilder(text);
            DepositView? row = GlobalProductionLayout.Deposit(data, view, i);
            if (row is { } deposit)
            {
                b.Append(HudText.Get(deposit.Name)); b.Append(": ");
                b.Append(amount[..deposit.Write(amount, true)]);
            }
            else if (i == 0) b.Append(HudText.Get(data is null ? "Prod.Waiting" : "Prod.NoDeposits"));
            ProductionControl(context.Layout, view, i + 10, b.Written, row is { } item && OperationsWorldOverlay.CanFocus(context.Snapshot, item.Extractor),
                blocked: row is { } low && (low.Remaining <= 0 || low.Left is { } left && left.TotalSeconds < DepositWatch.WarningSeconds));
        }
        if (data?.Deposits.Count > 0) ProductionLine(_bounds, 234, HudText.Get("Prod.DepositHint"));
    }

    private void ProductionControl(in GameplayHudLayout layout, in GlobalProductionView view, int index,
        ReadOnlySpan<char> text, bool enabled = true, bool selected = false, bool blocked = false) =>
        Control(layout, index, text, selected, blocked, enabled,
            bounds: GlobalProductionLayout.Control(layout, index), focused: view.Focus == index);
    private void ProductionLine(HudRect panel, float y, ReadOnlySpan<char> text, bool primary = false)
    { var previous = _bounds; _bounds = new(panel.X, panel.Y+y*_scale, panel.Width, 22*_scale); _line=0; Line(text,primary); _bounds=previous; }
    private static string FilterLabel(GlobalProductionFilter filter) => filter switch
    { GlobalProductionFilter.Selected=>"SELECTED", GlobalProductionFilter.Blocked=>"BLOCKED", GlobalProductionFilter.All=>"ALL", GlobalProductionFilter.Deposits=>"DEPOSITS", _=>UnitMenuText.Group((UnitGroup)(filter - GlobalProductionFilter.Infantry)) };
    private static string RoleLabel(UnitProductionCapability capability) => capability switch
    { UnitProductionCapability.Infantry=>"INF", UnitProductionCapability.Vehicle=>"VEH", UnitProductionCapability.Logistics=>"LOG", UnitProductionCapability.Air=>"AIR", UnitProductionCapability.Runway=>"JET", _=>"MIXED" };
    private static string StatusLabel(UnitProductionStatus status) => status switch
    { UnitProductionStatus.Running=>"RUNNING", UnitProductionStatus.NoInput=>"NO INPUT", UnitProductionStatus.NoPower=>"NO POWER", UnitProductionStatus.Paused=>"PAUSED", UnitProductionStatus.OutputBlocked=>"OUTPUT BLOCKED", _=>"IDLE" };
    private static string BlockLabel(UnitProductionBlockReason reason) => reason switch
    { UnitProductionBlockReason.NoInput=>"NO INPUT", UnitProductionBlockReason.NoPower=>"NO POWER", UnitProductionBlockReason.Paused=>"PAUSED", UnitProductionBlockReason.UnsupportedUnit=>"UNSUPPORTED UNIT", UnitProductionBlockReason.InvalidFacility=>"INVALID FACILITY", UnitProductionBlockReason.OutputBlocked=>"OUTPUT BLOCKED", _=>"UNKNOWN BLOCK" };
    private static string PriorityLabel(ForgeLine.Economy.ProductionPriority priority) => priority switch
    { ForgeLine.Economy.ProductionPriority.High=>"HIGH", ForgeLine.Economy.ProductionPriority.Low=>"LOW", _=>"NORMAL" };
}
