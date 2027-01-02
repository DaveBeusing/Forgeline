using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

internal sealed partial class OperationsHudSurface : IGameplayHudSurface
{
    internal const int MaxVertices = 262_144;
    private const int MaxLines = 24;
    private readonly IGraphicsDevice _graphics;
    private readonly UiTextBatch _text;
    public void ConfigureDisplay(TacticalDisplaySettings settings) => _text.HighContrast = settings.HighContrast;
    private readonly IGraphicsPipeline _pipeline;
    private readonly GameplayHudSkin _skin;
    private readonly Dictionary<int, IGraphicsBuffer> _buffers = new(4);
    private readonly OperationsVertex[] _vertices = new OperationsVertex[MaxVertices];
    private readonly NotificationDetailText _notificationDetails = new();
    private readonly OperationsRuleDetailText _ruleDetails = new();
    private readonly OperationsPanelMotion _motion = new();
    private int _count, _line, _width, _height;
    private HudRect _bounds;
    private float _scale;
    private float _panelOpacity;
    private bool _disposed;
    public OperationsHudSurface(IGraphicsDevice graphics, RuntimeAssetCatalog? runtimeAssets = null)
    {
        _graphics = graphics; _text = new(graphics); _pipeline = FlatColorPipeline.Create(graphics);
        try { _skin = new(graphics, runtimeAssets, icons: true); }
        catch { _text.Dispose(); _pipeline.Dispose(); throw; }
    }
    public GameplayHudRegion Regions => GameplayHudRegion.SecondaryView | GameplayHudRegion.AlertStack;
    public UiTextDiagnostics TextDiagnostics => _text.Diagnostics;
    public GameplayHudSkinDiagnostics SkinDiagnostics => _skin.Diagnostics;
    public int LastRenderedVertexCount { get; private set; }
    internal float LastPanelTextSize { get; private set; }
    internal float LastPanelOpacity => _panelOpacity;
    private float _minimumTextScale;
    private bool _panelText, _inverse;
    internal HudRect LastVisiblePanelBounds { get; private set; }
    public void Render(in GameplayHudRenderContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LastRenderedVertexCount = 0; LastPanelTextSize = 0; _panelText = false; _text.Begin();
        _minimumTextScale = MathF.Min(1, context.Layout.Scale);
        _width = context.Graphics.Width; _height = context.Graphics.Height;
        if (_width <= 0 || _height <= 0) return;
        _skin.Begin(context.Graphics, context.Layout.Scale);
        _count = 0; _line = 0; _chartPlace = default; _aboveChart = 0;
        _scale = OperationsLayout.Scale(context.Layout);
        _bounds = OperationsLayout.Panel(context.Layout);
        if (context.PreAlphaUx.Debrief is { } debrief && debrief.IsCurrent(context.Snapshot))
        {
            _motion.Update(false, context.Snapshot.SessionId, context.Layout, context.PresentationTime, false);
            RenderDebrief(context, debrief); Flush(context); return;
        }
        if (context.PreAlphaUx.Mode == PreAlphaUxMode.None && context.Snapshot.PlayerExperience is { IsMatchComplete: false }) RenderPageKeys(context);
        bool panelVisible = context.Operations.Open && !context.Operations.Suppressed &&
            context.Operations.Session == context.Snapshot.SessionId;
        bool activePresentation = context.AnimateOperations && !context.PreAlphaUx.Placement.Visible;
        _panelOpacity = _motion.Update(panelVisible, context.Snapshot.SessionId,
            context.Layout, context.PresentationTime, activePresentation);
        var view = context.Operations;
        if (_panelOpacity > 0 && !panelVisible)
        {
            HudRect departing = LastVisiblePanelBounds.IsEmpty ? OperationsLayout.Panel(context.Layout) : LastVisiblePanelBounds;
            if (!departing.IsEmpty)
            {
                if (!_skin.Panel(departing, "panel.primary", OperationsPanelVisuals.BackgroundOpacity * _panelOpacity))
                    Quad(departing, GameplayHudVisualStyle.PanelBackground with
                        { W = OperationsPanelVisuals.BackgroundOpacity * _panelOpacity });
            }
        }
        if (panelVisible)
        {
            _scale = OperationsLayout.Scale(context.Layout);
            _panelText = true;
            LastPanelTextSize = MathF.Max(14 * _minimumTextScale, 14 * _scale);
            _bounds = view.Production is { } queueView ? GlobalProductionLayout.Panel(context.Layout, queueView.Collapsed) : OperationsLayout.Panel(context.Layout); _line = 0;
            LastVisiblePanelBounds = _bounds;
            if (_scale > 0)
            {
                if (_panelOpacity > 0 &&
                    !_skin.Panel(_bounds, "panel.primary", OperationsPanelVisuals.BackgroundOpacity * _panelOpacity))
                    Quad(_bounds, GameplayHudVisualStyle.PanelBackground with
                        { W = OperationsPanelVisuals.BackgroundOpacity * _panelOpacity });
                if (view.Production is { } production) RenderProduction(context, production);
                else if (view.TemplateControls is { } templates) RenderTemplates(context, templates);
                else if (view.RuleControls is { } rules) RenderRules(context, rules);
                else if (view.Notifications) RenderNotificationDetails(context);
                else
                {
                var header = new HudRect(_bounds.X, _bounds.Y, _bounds.Width, 24 * _scale);
                if (_panelOpacity > 0 &&
                    !_skin.Panel(header, "panel.raised", OperationsPanelVisuals.BackgroundOpacity * _panelOpacity))
                    Quad(header, GameplayHudVisualStyle.PanelHeader with
                        { W = OperationsPanelVisuals.BackgroundOpacity * _panelOpacity });
                var surface = _bounds;
                _bounds = surface with { Y = surface.Y + 25 * _scale, Height = surface.Height - 25 * _scale };
                Control(context.Layout, 16, "QUEUES >", selected: view.QueueEntryFocused);
                Control(context.Layout, 0, "CLOSE");
                Control(context.Layout, 14, "FLOW >", selected: view.MeasurementFocused);
                Control(context.Layout, 12, view.Notifications ? "FACILITIES" : "NOTIFICATIONS");
                var data = OperationsSnapshot.Resolve(context.Snapshot);
                if (data is null) Line(HudText.Get("Ops.Waiting"));
                else
                {
                    Span<char> text = stackalloc char[192];
                    var b = new OperationsTextBuilder(text);
                    b.Word("Ops.Count"); b.Number(data.FacilityCount, "0"); b.Append("   ");
                    b.Word("Ops.Links"); b.Number(data.RouteCount, "0");
                    var causes = OperationsCauseSnapshot.Resolve(context.Snapshot);
                    if (causes is { Groups.Count: > 0 }) { b.Append("   "); b.Word("Ops.Causes"); b.Number(causes.Groups.Count, "0"); }
                    Line(b.Written);
                    if (causes is { Limited: true } || OperationsDiagnosisSnapshot.Resolve(context.Snapshot)?.Observation is { Limited: true } ||
                        data.Facilities.Count < data.FacilityCount) Line(HudText.Get("Ops.Partial"));
                    if (!RenderObservation(context, data, view, text))
                    {
                    for (int i = 0; i < Math.Min(6, data.Resources.Count); i += 2)
                    {
                        b = new(text);
                        for (int j = i; j < Math.Min(i + 2, data.Resources.Count); j++)
                        { b.Append(HudText.Get(data.Resources[j].Name)); b.Append(" "); b.Number(data.Resources[j].Quantity, "0"); b.Append("   "); }
                        Line(b.Written);
                    }
                    if (data.Resources.Count > 6)
                    { b = new(text); b.Append(HudText.Get(data.Resources[6].Name)); b.Append(" "); b.Number(data.Resources[6].Quantity, "0"); Line(b.Written); }
                    }
                    _bounds = surface; _line = 0;
                    Control(context.Layout, 1, view.Filter switch
                    {
                        OperationsCategory.Production => "PRODUCTION",
                        OperationsCategory.Logistics => "LOGISTICS",
                        OperationsCategory.Supply => "SUPPLY",
                        OperationsCategory.Power => "POWER",
                        OperationsCategory.Blocked => "BLOCKED",
                        _ => "ALL FACILITIES"
                    });
                    Control(context.Layout, 2, "NEXT PAGE");
                    for (int i = 0; i < OperationsLayout.PageSize; i++)
                    {
                        b = new(text);
                        if (OperationsLayout.Row(data, view, i) is { } row)
                        {
                            b.Append(HudText.Get(row.Name)); b.Append(": "); b.Append(HudText.State(row.Cause.Length > 0 ? row.Cause : row.Status));
                            if (row.QueueCount > 0) { b.Append(", "); b.Number(row.QueueCount, "0"); b.Append(" "); b.Append(HudText.Get(row.QueueCount == 1 ? "Ops.Job" : "Ops.Queue")); }
                        }
                        else b.Append(i == 0 ? HudText.Get("Ops.NoMatch") : "");
                        var facility = OperationsLayout.Row(data, view, i);
                        Control(context.Layout, i + 3, b.Written,
                            facility is { } active && active.Entity == view.Selected,
                            facility is { } blocked && blocked.Cause.Length > 0,
                            facility.HasValue, facility is { } f ? CategoryIcon(f.Category) : null);
                    }
                    var panel = _bounds; _line = 0;
                    _bounds = new(panel.X, panel.Y + 284 * _scale, panel.Width, 56 * _scale);
                    if (_panelOpacity > 0)
                    {
                        if (!_skin.Panel(_bounds, "panel.inset", OperationsPanelVisuals.BackgroundOpacity * _panelOpacity))
                            Quad(_bounds, GameplayHudVisualStyle.PanelBackground with
                                { W = OperationsPanelVisuals.BackgroundOpacity * _panelOpacity });
                    }
                    OperationsFacility? selected = null;
                    for (int rowIndex = 0; rowIndex < data.Facilities.Count; rowIndex++)
                        if (data.Facilities[rowIndex].Entity == view.Selected) { selected = data.Facilities[rowIndex]; break; }
                    if (selected is { } detail)
                    {
                        var currentDiagnosis = OperationsDiagnosisSnapshot.Resolve(context.Snapshot);
                        var diagnosis = OperationsActionGuidance.ForEntity(currentDiagnosis, detail.Entity);
                        var transport = OperationsActionGuidance.TransportForEntity(currentDiagnosis, detail.Entity);
                        string nextAction = diagnosis is { } current
                            ? OperationsActionGuidance.NextAction(current.PrimaryReason) : string.Empty;
                        if (diagnosis is { } issue && nextAction.Length > 0)
                        {
                            b = new(text); b.Append(HudText.Get(OperationsDiagnosisSnapshot.Label(issue.PrimaryReason)));
                            if (issue.Resource.IsSpecified)
                                for (int resourceIndex = 0; resourceIndex < data.Resources.Count; resourceIndex++)
                                    if (data.Resources[resourceIndex].Resource == issue.Resource)
                                    { b.Append(" ("); b.Append(HudText.Get(data.Resources[resourceIndex].Name)); b.Append(")"); break; }
                            b.Append(". "); b.Append(HudText.Get("Ops.Help")); b.Append(": "); b.Append(HudText.Get(nextAction)); Line(b.Written);
                        }
                        else Line(HudText.Say(detail.Explanation, text));
                        b = new(text);
                        if (diagnosis is { Resource.IsSpecified: true, LocalQuantity: not null } local)
                        {
                            b.Word("Ops.Local"); Number(ref b, local.LocalQuantity);
                            b.Append(", "); b.Word("Ops.Free"); Number(ref b, local.FreeQuantity);
                            b.Append(", "); b.Word("Ops.Reserved"); Number(ref b, local.ReservedQuantity);
                        }
                        else if (detail.InventoryCapacity.HasValue)
                        { b.Word("Ops.Stock"); Number(ref b, detail.InventoryQuantity); b.Append(" / "); Number(ref b, detail.InventoryCapacity); }
                        if (detail.PowerDemand.HasValue)
                        { b.Separate(); b.Word("Ops.Power"); Number(ref b, detail.AllocatedPower); b.Append(" / "); Number(ref b, detail.PowerDemand); }
                        if (detail.GenerationCapacity.HasValue)
                        { b.Separate(); b.Word("Ops.Generation"); Number(ref b, detail.GenerationCapacity); }
                        if (detail.Utilization is { } load && double.IsFinite(load))
                        { b.Separate(); b.Word("Ops.Use"); b.Number(load * 100, "0"); b.Append("%"); }
                        Line(b.Written);
                        int routes = 0, unavailable = 0;
                        for (int routeIndex = 0; routeIndex < data.Routes.Count; routeIndex++)
                        {
                            var route = data.Routes[routeIndex];
                            if (route.Source == detail.Entity || route.Destination == detail.Entity)
                            { routes++; if (!route.Enabled) unavailable++; }
                        }
                        b = new(text);
                        Span<char> service = stackalloc char[96];
                        bool hasRelated = OperationsCauseSnapshot.Resolve(context.Snapshot)?.NextRelatedMember(detail.Entity).IsValid == true;
                        if (currentDiagnosis is { Root.IsValid: true } chain)
                        {
                            b.Append(HudText.Get(OperationsActionGuidance.NextChainEntity(chain, detail.Entity).IsValid ? "Ops.NextCause" :
                                hasRelated ? "Ops.Related" : "Ops.EndCause"));
                            if (transport is { PrimaryReason: not (OperationsDiagnosisReason.None or OperationsDiagnosisReason.Unknown) } transportBlock)
                            { b.Append(": "); b.Append(HudText.Get(OperationsDiagnosisSnapshot.Label(transportBlock.PrimaryReason))); }
                            Control(context.Layout, 11, b.Written,
                                enabled: OperationsActionGuidance.NextChainEntity(chain, detail.Entity).IsValid || hasRelated);
                        }
                        else if (hasRelated)
                            Control(context.Layout, 11, HudText.Get("Ops.Related"), enabled: true);
                        else if (transport is { } reported)
                        {
                            b.Word("Ops.State"); b.Append(HudText.State(reported.Status));
                            if (reported.OutstandingRequestQuantity.HasValue)
                            { b.Append(", "); b.Word("Ops.Ordered"); Number(ref b, reported.OutstandingRequestQuantity); }
                            if (reported.ConfirmedIncomingQuantity.HasValue)
                            { b.Append(", "); b.Word("Ops.Coming"); Number(ref b, reported.ConfirmedIncomingQuantity); }
                            if (reported.LoadedCargoQuantity.HasValue)
                            { b.Append(", "); b.Word("Ops.Loaded"); Number(ref b, reported.LoadedCargoQuantity); }
                            Line(b.Written);
                        }
                        else if (detail.Service.LoadingQueue is { } loading)
                        { b.Append(HudText.Say(LogisticsStatusCatalog.Service(detail.Service), service)); b.Append(", "); b.Word("Ops.Waiting2"); b.Number(loading.WaitingCount, "0"); Line(b.Written); }
                        else if (detail.Service.VehicleQueue is { } vehicle)
                        { b.Append(HudText.Say(LogisticsStatusCatalog.Service(detail.Service), service)); b.Append(", "); b.Word("Ops.Position"); b.Number(vehicle.Position, "0"); Line(b.Written); }
                        else
                        {
                        b.Word("Ops.Links"); b.Number(routes, "0");
                        if (unavailable > 0) { b.Append(", "); b.Number(unavailable, "0"); b.Append(" "); b.Append(HudText.Get("Ops.Off")); }
                        if (detail.TransportCapacity.HasValue) { b.Append(", "); Number(ref b, detail.TransportCapacity); b.Append(" "); b.Append(HudText.Get("Ops.Capacity")); }
                        Line(b.Written);
                        }
                    }
                    else Line(HudText.Get("Ops.SelectHint"));
                    _bounds = panel;
                    Control(context.Layout, 13, "RULES", selected: view.RuleEntryFocused);
                    Control(context.Layout, 15, "TEMPLATES", selected: view.TemplateEntryFocused);
                    Control(context.Layout, 9, selected.HasValue ? "FOCUS FACILITY" : "SELECT FACILITY TO FOCUS", enabled: selected.HasValue);
                    bool controls = selected.HasValue && selected.Value.Controls != PlayerActionPanelMode.Closed;
                    Control(context.Layout, 10, controls ? "OPEN EXISTING CONTROLS" : "NO FACILITY CONTROLS", enabled: controls);
                }
                }
            }
        }
        else if (context.ActionPanel.UnitMenu.Open && !context.PreAlphaUx.Placement.Visible)
        {
            if (context.ActionPanel.Mode == PlayerActionPanelMode.Technology) RenderResearchTree(context); else RenderUnitMenu(context);
        }
        Flush(context);
    }
    /// <summary>The soft keys at the left edge. The key of the open page is inverted.</summary>
    private void RenderPageKeys(in GameplayHudRenderContext context)
    {
        if (context.Layout.PageKeyColumn.IsEmpty) return;
        var open = context.Operations is { Open: true, Suppressed: false } view ? OperationsPages.Of(view) : (OperationsPage?)null;
        float opacity = _panelOpacity, scale = _scale;
        _panelOpacity = 1; _scale = context.Layout.PageKey(0).Height / 36;
        for (int i = 0; i < GameplayHudLayout.PageKeys; i++)
        {
            var key = context.Layout.PageKey(i);
            bool active = open == (OperationsPage)i;
            if (!_skin.Panel(key, "control.button_compact", OperationsPanelVisuals.BackgroundOpacity)) Quad(key, GameplayHudVisualStyle.PanelRaised);
            if (active) Quad(new(key.X + _scale, key.Y + _scale, key.Width - 2 * _scale, key.Height - 2 * _scale), GameplayHudVisualStyle.Focus);
            string label = HudText.Get(OperationsPages.Label((OperationsPage)i));
            float size = 15 * _scale, padding = 12 * _scale, needed = UiFontMetrics.Default.Measure(label, size, active);
            if (needed > key.Width - 2 * padding) size *= (key.Width - 2 * padding) / needed;
            float line = UiFontMetrics.Default.Description.LineHeight / UiFontMetrics.Default.Description.PixelSize * size;
            _text.Add(label, key.X + padding, key.Y + (key.Height - line) * .5f, size,
                active ? GameplayHudVisualStyle.TextInverse : GameplayHudVisualStyle.TextPrimary, _width, _height, key.Width - padding, bold: active);
        }
        _panelOpacity = opacity; _scale = scale;
    }
    private void Flush(in GameplayHudRenderContext context)
    {
        if (_count == 0 && _skin.Vertices == 0 && _text.VertexCount == 0) return;
        IGraphicsBuffer? frameBuffer = null;
        if (_count > 0)
        {
            if (!_buffers.TryGetValue(context.Graphics.FrameIndex, out var buffer))
            { buffer = _graphics.CreateBuffer(new GraphicsBufferDescription(MaxVertices * 24UL, GraphicsBufferMemory.Upload)); _buffers.Add(context.Graphics.FrameIndex, buffer); }
            buffer.SetData<OperationsVertex>(_vertices.AsSpan(0, _count));
            frameBuffer = buffer;
         }
        _skin.Flush(context.Graphics);
        if (frameBuffer is not null && _count > 0)
        { context.Graphics.SetPipeline(_pipeline); context.Graphics.SetVertexBuffer(frameBuffer, 24); context.Graphics.Draw(_chartPlace.IsEmpty ? _count : _aboveChart); }
        if (!_chartPlace.IsEmpty)
        {
            _chart!.Draw(context.Graphics, _chartPlace);
            if (_count > _aboveChart) { context.Graphics.SetPipeline(_pipeline); context.Graphics.SetVertexBuffer(frameBuffer!, 24); context.Graphics.Draw(_count - _aboveChart, _aboveChart); }
        }
        _text.Render(context.Graphics);
        LastRenderedVertexCount = _count + _text.VertexCount + _skin.Vertices;
    }
    private bool RenderObservation(in GameplayHudRenderContext context, OperationsSnapshot data, in OperationsView view, Span<char> text)
    {
        if (!view.Selected.IsValid) return false;
        var diagnosis = OperationsDiagnosisSnapshot.Resolve(context.Snapshot);
        if (OperationsMeasurementDisplay.Find(diagnosis, view.Selected, view.MeasurementPage) is not { } flow)
        { Line(HudText.Get("Ops.NoFlow")); Line(HudText.Get("Ops.NoFlowHint")); return true; }
        var b = new OperationsTextBuilder(text);
        for (int i = 0; i < data.Resources.Count; i++)
            if (data.Resources[i].Resource == flow.Resource) { b.Append(HudText.Get(data.Resources[i].Name)); b.Append(": "); break; }
        b.Word("Ops.Delivered"); Number(ref b, flow.DeliveredQuantity, "0.##");
        b.Append(", "); Number(ref b, flow.DeliveredPerSecond, "0.##"); b.Append(" "); b.Append(HudText.Get("Ops.PerSecond")); Line(b.Written);
        b = new(text); b.Word("Ops.LastSeconds"); b.Number(flow.Seconds, "0"); b.Append(" s, ");
        if (flow.WaitingFraction is { } waiting) { b.Number(waiting * 100, "0"); b.Append("% "); b.Append(HudText.Get("Ops.Waited")); } Line(b.Written);
        b = new(text); b.Word("Ops.Backlog"); Number(ref b, flow.Backlog, "0.##");
        if (flow.MinimumBacklog.HasValue && flow.MaximumBacklog.HasValue)
        {
            b.Append(", "); b.Word("Ops.Between"); Number(ref b, flow.MinimumBacklog, "0.##"); b.Append(" ");
            b.Word("Ops.And"); Number(ref b, flow.MaximumBacklog, "0.##");
        }
        Line(b.Written);
        var current = OperationsMeasurementDisplay.Current(diagnosis, flow);
        b = new(text); b.Word("Ops.Ordered"); Number(ref b, current?.OutstandingRequestQuantity);
        b.Append(", "); b.Word("Ops.Reserved"); Number(ref b, current?.ReservedQuantity);
        b.Append(", "); b.Word("Ops.Coming"); Number(ref b, current?.ConfirmedIncomingQuantity);
        b.Append(", "); b.Word("Ops.Loaded"); Number(ref b, OperationsMeasurementDisplay.Loaded(diagnosis, flow));
        Line(b.Written);
        return true;
    }

    // The words of the keys only change with the page.
    private readonly string[] _ruleKeys = new string[OperationsRulePanelLayout.ControlCount];
    private (OperationsRulePanelView View, bool Compact, CultureInfo? Culture) _ruleKeysFor;

    private void RenderRules(in GameplayHudRenderContext context, in OperationsRulePanelView view)
    {
        Line(HudText.Get("RULES"), true);
        var panel = _bounds;
        _bounds = panel with { Y = panel.Y + 28 * _scale, Height = 24 * _scale };
        _line = 0;
        bool compact = panel.Width < 320 * MathF.Min(1, context.Layout.Scale);
        if (_ruleKeysFor.View != view || _ruleKeysFor.Compact != compact || !ReferenceEquals(_ruleKeysFor.Culture, CultureInfo.CurrentUICulture))
        {
            _ruleKeysFor = (view, compact, CultureInfo.CurrentUICulture);
            for (int i = 0; i < _ruleKeys.Length; i++) _ruleKeys[i] = RuleKey(i, view, compact);
        }
        Line(HudText.Get(view.Data is null ? "Rule.SelectOne" : "Rule.Selected"));
        _bounds = panel;
        for (int i = 0; i < OperationsRulePanelLayout.ControlCount; i++)
        {
            var bounds = OperationsRulePanelLayout.Control(context.Layout, i);
            bool enabled = OperationsRulePanelController.CanUse(i, view);
            bool focused = view.Focus == i;
            if (!_skin.Panel(bounds, "control.button_compact", OperationsPanelVisuals.BackgroundOpacity * _panelOpacity))
                Quad(bounds, (focused ? GameplayHudVisualStyle.PanelSelected : GameplayHudVisualStyle.PanelRaised)
                    with { W = OperationsPanelVisuals.BackgroundOpacity * _panelOpacity });
            if (focused) FocusFrame(bounds);
            string label = _ruleKeys[i];
            if (!AddKey(label, bounds,
                enabled ? GameplayHudVisualStyle.TextPrimary : GameplayHudVisualStyle.TextSecondary))
            { _bounds = bounds; _line = 0; Line(label, enabled); _bounds = panel; }
        }
        var detail = OperationsRulePanelLayout.Details(context.Layout);
        _ruleDetails.Update(view, MathF.Max(1, detail.Width - 16 * _scale), LastPanelTextSize);
        _bounds = detail; _line = 0;
        for (int i = 0; i < _ruleDetails.Lines.Count; i++) Line(_ruleDetails.Lines[i], true);
        _bounds = panel;
    }
    private static string RuleKey(int i, in OperationsRulePanelView view, bool compact) => HudText.Say(i switch
    {
        0 => "BACK",
        1 => view.NewDraft && compact ? "NEW / NEXT RULE" : OperationsRulePanelController.SelectorLabel(view),
        2 => view.Draft.Template == ForgeLine.Game.OperationsRuleTemplate.PauseUntilOutputAvailable ? compact ? "OUTPUT FULL" : "OUTPUT RECOVERY" : compact ? "INPUT STOCK" : "INPUT STOCK POLICY",
        3 => ResourceLabel(view),
        4 => OperationsRulePanelController.FieldLabel(view),
        5 => compact ? "-" : "DECREASE",
        6 => compact ? "+" : "INCREASE",
        7 => view.Pending ? "PENDING" : "APPLY",
        8 => view.NewDraft ? view.DraftEnabled ? compact ? "ON" : "DRAFT ENABLED" : compact ? "OFF" : "DRAFT DISABLED" : view.Observed is { Enabled: true } ? "DISABLE" : "ENABLE",
        9 => "REMOVE",
        10 => view.NewDraft ? "RESET" : "RELOAD",
        _ => compact ? "DETAILS / NEXT" : "DETAILS / NEXT PAGE"
    });
    private static string ResourceLabel(in OperationsRulePanelView view)
    {
        if (view.Draft.Template == ForgeLine.Game.OperationsRuleTemplate.PauseUntilOutputAvailable) return "REAL OUTPUT CAPACITY";
        if (view.Data is not null)
            foreach (var input in view.Data.Inputs.Each()) if (input.ResourceId == view.Draft.Resource) return HudText.Get(input.DisplayName);
        return "QUEUE AN INPUT RECIPE";
    }

    private void RenderNotificationDetails(in GameplayHudRenderContext context)
    {
        LastPanelTextSize = OperationsLayout.NotificationTextSize(context.Layout);
        _scale = LastPanelTextSize / 14;
        var panel = _bounds;
        var close = OperationsLayout.NotificationControl(context.Layout, 0);
        var title = new HudRect(panel.X + 8, close.Y, MathF.Max(0, close.X - panel.X - 16), close.Height);
        _text.AddCentered(HudText.Get("Page.Reports"), title, LastPanelTextSize, GameplayHudVisualStyle.TextPrimary, _width, _height, true);
        NotificationControl(context.Layout, 0, "CLOSE");
        NotificationControl(context.Layout, 1, "FACILITIES");
        NotificationControl(context.Layout, 2, "NEXT PAGE");
        var row = OperationsLayout.NotificationControl(context.Layout, 3);
        int rows = OperationsLayout.NotificationRows(context.Layout);
        _notificationDetails.Update(context.Snapshot, MathF.Max(1, row.Width), LastPanelTextSize,
            context.PreAlphaUx.Placement.Visible ? "" : context.PreAlphaUx.InteractionHint, context.Operations.Page, rows);
        for (int i = 0; i < rows; i++)
        {
            row = OperationsLayout.NotificationControl(context.Layout, i + 3);
            _text.Add(_notificationDetails.Lines[i], row.X, row.Y + 2, LastPanelTextSize,
                GameplayHudVisualStyle.TextPrimary, _width, _height, row.Width);
        }
    }
    private void NotificationControl(in GameplayHudLayout layout, int index, string label)
    {
        var bounds = OperationsLayout.NotificationControl(layout, index);
        if (!_skin.Panel(bounds, "control.button_compact", OperationsPanelVisuals.BackgroundOpacity * _panelOpacity))
            Quad(bounds, GameplayHudVisualStyle.PanelRaised with { W = OperationsPanelVisuals.BackgroundOpacity * _panelOpacity });
        AddKey(HudText.Get(label), bounds, GameplayHudVisualStyle.TextPrimary);
    }

    /// <summary>The name of a key, a little smaller if it would not fit.</summary>
    private bool AddKey(string label, in HudRect bounds, Vector4 color)
    {
        float needed = UiFontMetrics.Default.Measure(label, LastPanelTextSize), room = MathF.Max(1, bounds.Width - 8 * _scale);
        return _text.AddCentered(label, bounds, needed <= room ? LastPanelTextSize : MathF.Max(LastPanelTextSize * .7f, LastPanelTextSize * room / needed * .99f),
            color, _width, _height);
    }

    private static void Number(ref OperationsTextBuilder builder, double? value, string format = "0")
    { if (value.HasValue && double.IsFinite(value.Value)) builder.Number(value.Value, format); else builder.Append(HudText.Get("Ops.Unknown")); }
    internal static RtsUiIcon CategoryIcon(OperationsCategory category) => category switch
    {
        OperationsCategory.Production => RtsUiIcon.BuildingFactory,
        OperationsCategory.Logistics => RtsUiIcon.UnitLogistics,
        OperationsCategory.Supply => RtsUiIcon.BuildingSupply,
        OperationsCategory.Power => RtsUiIcon.BuildingPower,
        _ => RtsUiIcon.StatusAlert
    };
    /// <summary>Inset state mark that follows the rounded control edge.</summary>
    private HudRect Rail(in HudRect bounds) => new(bounds.X + _scale, bounds.Y + 4 * _scale, 2 * _scale, MathF.Max(1, bounds.Height - 8 * _scale));
    private void FocusFrame(in HudRect bounds)
    {
        if (_skin.Ready) _skin.State(bounds, UiSkinState.Focus, _panelOpacity);
        else Quad(Rail(bounds), GameplayHudVisualStyle.Focus);
    }
    /// <summary>An active key is inverted, so it also stands out without color.</summary>
    private void Control(in GameplayHudLayout layout, int index, ReadOnlySpan<char> label, bool selected = false, bool blocked = false,
        bool enabled = true, RtsUiIcon? icon = null, HudRect? bounds = null, bool focused = false)
    {
        var previous = _bounds; int line = _line;
        _bounds = bounds ?? OperationsLayout.Control(layout, index); _line = 0;
        Span<char> buffer = stackalloc char[192];
        ReadOnlySpan<char> words = HudText.Say(label, buffer);
        if (_skin.Ready && words.IsEmpty) { _bounds = previous; _line = line; return; }
        if (!_skin.Panel(_bounds, "control.button_compact", OperationsPanelVisuals.BackgroundOpacity * _panelOpacity))
            Quad(_bounds, (selected ? GameplayHudVisualStyle.PanelSelected : GameplayHudVisualStyle.PanelRaised)
                with { W = OperationsPanelVisuals.BackgroundOpacity * _panelOpacity });
        bool inverse = selected && _skin.Ready;
        // Icons lie below the fill, so they keep their own dark field in front of it.
        float field = icon.HasValue ? 20 * _scale : _scale;
        if (inverse) Quad(new(_bounds.X + field, _bounds.Y + _scale, _bounds.Width - field - _scale, _bounds.Height - 2 * _scale),
            GameplayHudVisualStyle.Focus with { W = _panelOpacity });
        if (focused && !inverse) FocusFrame(_bounds);
        if (blocked && _skin.Ready && !inverse) _skin.State(_bounds, UiSkinState.Warning, _panelOpacity);
        else if (selected && !inverse || blocked)
        {
            var rail = Rail(_bounds);
            Quad(rail, blocked ? GameplayHudVisualStyle.Warning : GameplayHudVisualStyle.Focus);
            if (blocked) Quad(rail with { X = rail.X + 3 * _scale }, GameplayHudVisualStyle.Warning);
        }
        if (icon.HasValue && _skin.Icon(icon.Value, _bounds.X + 5 * _scale, _bounds.Y + 3 * _scale, 14 * _scale))
            _bounds = _bounds with { X = _bounds.X + 16 * _scale, Width = _bounds.Width - 16 * _scale };
        // The caution picture keeps its corner free of letters.
        if (blocked && _skin.Ready && !inverse) _bounds = _bounds with { Width = _bounds.Width - 10 * _scale };
        _inverse = inverse;
        Line(words, enabled, fit: true);
        _inverse = false;
        _bounds = previous; _line = line;
    }
    private void Line(ReadOnlySpan<char> text, bool primary = false, bool fit = false)
    {
        if (text.IsEmpty || _line >= MaxLines) return;
        float padding = 8 * _scale, x = _bounds.X + padding;
        float size = _panelText ? LastPanelTextSize : 12 * _scale;
        if (fit)
        {
            // Command names shrink a little before they lose letters.
            float needed = UiFontMetrics.Default.Measure(text, size, primary);
            if (needed > _bounds.Width - 2 * padding)
            {
                padding = 5 * _scale; x = _bounds.X + padding;
                float fitted = Math.Clamp(size * (_bounds.Width - 2 * padding) / needed * .99f, size * .6f, size);
                _bounds = _bounds with { Y = _bounds.Y + (size - fitted) / 2 };
                size = fitted;
            }
        }
        float leading = _panelText ? MathF.Max(15 * _minimumTextScale, 16 * _scale) : 14 * _scale;
        float y = _bounds.Y + (_panelText ? 4 : 2) * _scale + _line++ * leading;
        if (y + size > _bounds.Bottom - (_panelText ? 2 * _scale : 0)) return;
        int characters = Math.Min(68, Math.Max(0, (int)((_bounds.Width - 16 * _scale) / (6.4f * _scale))));
        var color = _inverse ? GameplayHudVisualStyle.TextInverse :
            primary ? GameplayHudVisualStyle.TextPrimary : GameplayHudVisualStyle.TextSecondary;
        if (_text.Add(text, x, y, size, color, _width, _height,
            MathF.Max(0, _bounds.Right - padding - x), bold: primary)) return;
        for (int i = 0; i < Math.Min(text.Length, characters); i++)
        {
            string pattern = HudOverlayPrimitives.TextGlyphPattern(char.ToUpperInvariant(text[i]));
            if (pattern.Length != 35) continue;
            for (int pixel = 0; pixel < 35; pixel++)
                if (pattern[pixel] == '1')
                    Quad(new HudRect(x + (i * 6.4f + pixel % 5) * _scale,
                        y + pixel / 5 * _scale, _scale, _scale), color);
        }
    }

    private void Quad(HudRect rect, Vector4 color)
    {
        if (_count > MaxVertices - 6) return;
        var a = new Vector2(rect.X / _width * 2 - 1, 1 - rect.Y / _height * 2);
        var b = new Vector2(rect.Right / _width * 2 - 1, 1 - rect.Bottom / _height * 2);
        _vertices[_count++] = new(a, color);
        _vertices[_count++] = new(b, color);
        _vertices[_count++] = new(new Vector2(b.X, a.Y), color);
        _vertices[_count++] = new(a, color);
        _vertices[_count++] = new(new Vector2(a.X, b.Y), color);
        _vertices[_count++] = new(b, color);
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var buffer in _buffers.Values) buffer.Dispose();
        _buffers.Clear();
        _chart?.Dispose();
        _text.Dispose();
        _skin.Dispose();
        _pipeline.Dispose();
        _disposed = true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct OperationsVertex(Vector2 Position, Vector4 Color);

    private ref struct OperationsTextBuilder(Span<char> buffer)
    {
        private readonly Span<char> _buffer = buffer;
        private int _length;
        public readonly ReadOnlySpan<char> Written => _buffer[.._length];
        public void Append(scoped ReadOnlySpan<char> value)
        {
            int length = Math.Min(value.Length, _buffer.Length - _length);
            value[..length].CopyTo(_buffer[_length..]);
            _length += length;
        }
        /// <summary>A caption and a space for its value.</summary>
        public void Word(string key) { Append(HudText.Get(key)); Append(" "); }
        public void Separate() { if (_length > 0) Append(", "); }
        public void Number(double value, string format)
        {
            if (!double.IsFinite(value)) { Append(HudText.Get("Ops.Unknown")); return; }
            if (value.TryFormat(_buffer[_length..], out int written, format, CultureInfo.InvariantCulture)) _length += written;
        }
    }
}
