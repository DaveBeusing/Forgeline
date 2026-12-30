using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

public readonly record struct OperationsView(bool Open, OperationsCategory Filter = OperationsCategory.All,
    int Page = 0, EntityId Selected = default, SimulationSessionId Session = default, bool Suppressed = false, bool Notifications = false)
{
    public OperationsRulePanelView? RuleControls { get; init; }
    public PolicyTemplatePanelView? TemplateControls { get; init; }
    public bool TemplateEntryFocused { get; init; }
    public bool RuleEntryFocused { get; init; }
    public int MeasurementPage { get; init; }
    public bool MeasurementFocused { get; init; }
    public GlobalProductionView? Production { get; init; }
    public bool QueueEntryFocused { get; init; }
}
public readonly record struct OperationsInteraction(bool Captured, EntityId Navigate = default,
    PlayerActionPanelMode Controls = PlayerActionPanelMode.Closed, bool BeginRally = false);

/// <summary>The four pages behind the soft keys at the left edge.</summary>
public enum OperationsPage : byte { Production, Supply, Facilities, Reports }

public static class OperationsPages
{
    public static OperationsPage Of(in OperationsView view) => view.Production.HasValue ? OperationsPage.Production :
        view.Notifications ? OperationsPage.Reports :
        view.Filter == OperationsCategory.Supply && !view.RuleControls.HasValue && !view.TemplateControls.HasValue ? OperationsPage.Supply : OperationsPage.Facilities;

    internal static string Label(OperationsPage page) => page switch
    {
        OperationsPage.Production => "Page.Production", OperationsPage.Supply => "Page.Supply",
        OperationsPage.Facilities => "Page.Facilities", _ => "Page.Reports"
    };

    /// <summary>The key at the position, or -1.</summary>
    public static int KeyAt(System.Numerics.Vector2 position, in GameplayHudLayout layout)
    {
        for (int i = 0; i < GameplayHudLayout.PageKeys; i++) if (layout.PageKey(i).Contains(position)) return i;
        return -1;
    }
}

public static class OperationsLayout
{
    public const int PageSize = 6;
    internal const float DesignHeight = 400;
    public static HudRect Panel(in GameplayHudLayout layout)
    {
        HudRect area = layout.PageArea;
        return new(area.X, area.Y, MathF.Min(450 * layout.Scale, area.Width), MathF.Min(area.Height, DesignHeight * layout.Scale));
    }
    // Narrow columns fit horizontally without shrinking text and row height.
    public static float Scale(in GameplayHudLayout layout) { var p = Panel(layout); return p.IsEmpty ? 0 : MathF.Min(layout.Scale, p.Height / DesignHeight); }
    public static HudRect Control(in GameplayHudLayout layout, int index)
    {
        var p = Panel(layout); float s = Scale(layout), x = MathF.Min(layout.Scale, p.Width / 450);
        if (s <= 0) return default;
        return index switch
        {
            16 => new(p.X + 6 * x, p.Y + 6 * s, 120 * x, 22 * s),
            14 => new(p.X + 132 * x, p.Y + 6 * s, 84 * x, 22 * s),
            12 => new(p.X + 222 * x, p.Y + 6 * s, 138 * x, 22 * s),
            0 => new(p.X + 366 * x, p.Y + 6 * s, 78 * x, 22 * s),
            1 => new(p.X + 6 * x, p.Y + 120 * s, 210 * x, 22 * s),
            2 => new(p.X + 222 * x, p.Y + 120 * s, 222 * x, 22 * s),
            >= 3 and <= 8 => new(p.X + 6 * x, p.Y + (146 + (index - 3) * 22) * s, 438 * x, 22 * s),
            9 => new(p.X + 6 * x, p.Y + 372 * s, 210 * x, 22 * s),
            11 => new(p.X + 6 * x, p.Y + 344 * s, 210 * x, 22 * s),
            13 => new(p.X + 222 * x, p.Y + 344 * s, 105 * x, 22 * s),
            15 => new(p.X + 333 * x, p.Y + 344 * s, 111 * x, 22 * s),
            _ => new(p.X + 222 * x, p.Y + 372 * s, 222 * x, 22 * s)
        };
    }
    public static float NotificationTextSize(in GameplayHudLayout layout) => 14 * ActionableAlertLayout.Scale(layout);
    public static HudRect NotificationControl(in GameplayHudLayout layout, int index)
    {
        var panel = Panel(layout); float size = NotificationTextSize(layout);
        float line = UiFontMetrics.Default.Description.LineHeight / UiFontMetrics.Default.Description.PixelSize * size;
        float height = line + 8, half = MathF.Max(0, (panel.Width - 18) / 2);
        return index switch
        {
            0 => new(panel.Right - MathF.Min(90 * ActionableAlertLayout.Scale(layout), panel.Width * .3f) - 6, panel.Y + 4,
                MathF.Min(90 * ActionableAlertLayout.Scale(layout), panel.Width * .3f), height),
            1 => new(panel.X + 6, panel.Bottom - height - 6, half, height),
            2 => new(panel.X + 12 + half, panel.Bottom - height - 6, half, height),
            _ => new(panel.X + 8, panel.Y + height + 12 + (index - 3) * (line + 4),
                MathF.Max(0, panel.Width - 16), line + 4)
        };
    }
    public static int NotificationRows(in GameplayHudLayout layout)
    {
        var first = NotificationControl(layout, 3); var footer = NotificationControl(layout, 1);
        return Math.Clamp((int)((footer.Y - 4 - first.Y) / MathF.Max(1, first.Height)), 0, PageSize);
    }

    public static OperationsFacility? Row(OperationsSnapshot snapshot, in OperationsView view, int index)
    {
        int skip = Math.Max(0, view.Page) * PageSize + index;
        for (int rowIndex = 0; rowIndex < snapshot.Facilities.Count; rowIndex++)
        {
            var row = snapshot.Facilities[rowIndex];
            if (view.Filter == OperationsCategory.All || row.Category == view.Filter ||
                view.Filter == OperationsCategory.Power && (row.PowerDemand.HasValue || row.GenerationCapacity.HasValue) ||
                view.Filter == OperationsCategory.Blocked && row.Cause.Length > 0)
            { if (skip-- == 0) return row; }
        }
        return null;
    }
}

/// <summary>Nonmodal navigation, existing action entry and local rule requests; no live simulation mutation.</summary>
public sealed class OperationsController
{
    private readonly GameplayBindingRegistry _bindings;
    private readonly OperationsRulePanelController _rules;
    private readonly PolicyTemplatePanelController _templates;
    private readonly GlobalProductionController _production;
    private bool _templateSubmission;
    private readonly ulong[] _keys = new ulong[Enum.GetValues<PlatformKey>().Length];
    private int _overviewFocus = 13;
    public OperationsController(GameplayBindingRegistry? bindings = null, TimeProvider? timeProvider = null)
    { _bindings = bindings ?? GameplayBindingRegistry.Default; _rules = new(_bindings, timeProvider: timeProvider); _templates = new(_bindings); _production = new(_bindings); }
    public bool HasKeyboardFocus => View.Open && !View.Suppressed && !View.Notifications && View.Production is not { Collapsed: true };
    public bool TryTakeProductionCommand(out GlobalProductionCommand command) => _production.TryTakeCommand(out command);
    public void ProductionSubmitted(bool accepted, ulong sequence)
    { _production.Submitted(accepted, sequence); if (View.Production.HasValue) View = View with { Production = _production.View }; }
    public bool TryTakeRuleRequest(out PlayerActionRequest request)
    {
        if (_templates.TryTakeRequest(out request)) { _templateSubmission = true; return true; }
        _templateSubmission = false;
        return _rules.TryTakeRequest(out request);
    }
    public void ExpectRuleSubmission(ulong sequence)
    { if (_templateSubmission) _templates.ExpectSubmission(sequence); else _rules.ExpectSubmission(sequence); }
    public void RuleSubmissionFailed()
    { if (_templateSubmission) _templates.SubmissionFailed(); else _rules.SubmissionFailed(); }
    public void ObserveRuleSubmission(ulong sequence, PlayerCommandSubmissionReceipt? receipt)
    { _rules.ObserveSubmission(sequence, receipt); _templates.ObserveSubmission(sequence, receipt); _production.ObserveSubmission(sequence, receipt); }
    public void ObserveRuleResult(in PlayerCommandResultReadModel result)
    { _rules.ObserveResult(result); _templates.ObserveResult(result); _production.ObserveResult(result); }
    private ulong _press;
    private bool _armed;
    private ulong _armedPress;
    private System.Numerics.Vector2 _armedOrigin;
    private OperationsView _armedView;
    private int _armedRowIndex = -1;
    private EntityId _armedRowEntity;
    private EntityId _armedNavigationTarget;
    private SimulationSessionId _session;
    private GameplayHudLayout _layout;
    private bool _initialized;
    private EntityId _lastRouteFocus;
    private bool _consumeLeftGesture;
    public OperationsView View { get; private set; }
    public void OpenCategory(OperationsCategory category, SimulationSessionId session, PresentationInteractionState interaction)
    { _armed = false; _rules.Close(); _templates.Close(); _production.Close(); View = new(true, category, Session: session); interaction.SetOperationsOpen(true); }
    public bool OpenEntity(PresentationSnapshot? snapshot, EntityId entity, PresentationInteractionState interaction, SelectionSet selection)
    {
        if (!OperationsWorldOverlay.CanFocus(snapshot, entity)) return false;
        OpenCategory(OperationsCategory.All, snapshot!.SessionId, interaction);
        _session = snapshot.SessionId; _initialized = false;
        View = View with { Selected = entity };
        selection.SetSingle(entity); interaction.SetSelection(selection.Entities);
        return true;
    }
    public bool ContainsSurface(System.Numerics.Vector2 point, in GameplayHudLayout layout) =>
        View.Open && !View.Suppressed && SurfaceBounds(layout).Contains(point);
    private HudRect SurfaceBounds(in GameplayHudLayout layout) => View.Production is { } production
        ? GlobalProductionLayout.Panel(layout, production.Collapsed) : OperationsLayout.Panel(layout);
    public void Close(InputState input, PresentationInteractionState interaction)
    {
        _rules.Close(); _templates.Close(); _production.Close(); View = default; _lastRouteFocus = default;
        CancelInput(input); interaction.SetOperationsOpen(false);
    }
    public void OpenNotifications(SimulationSessionId session, PresentationInteractionState interaction)
    { _armed = false; _rules.Close(); _templates.Close(); _production.Close(); View = new(true, Session: session, Notifications: true); interaction.SetOperationsOpen(true); }
    public void CancelInput(InputState input)
    {
        _production.CancelInput(input);
        _rules.CancelInput(input); _templates.CancelInput(input);
        SynchronizeKeys(input);
        _consumeLeftGesture |= _armed && input.IsMouseButtonDown(PlatformMouseButton.Left);
        _press = input.MousePressSequence(PlatformMouseButton.Left); _armed = false;
    }
    public OperationsInteraction Update(InputState input, PresentationSnapshot? snapshot, in GameplayHudLayout layout,
        PresentationInteractionState interaction, bool blocked = false, bool inputCaptured = false, SelectionSet? selection = null)
    {
        ulong press = input.MousePressSequence(PlatformMouseButton.Left);
        bool fresh = press != _press; _press = press;
        bool consumedGesture = _consumeLeftGesture;
        if (fresh && input.TryGetMousePressPosition(PlatformMouseButton.Left, out var capturedOrigin))
        {
            _consumeLeftGesture = View.Open
                ? SurfaceBounds(layout).Contains(capturedOrigin) ||
                    _initialized && SurfaceBounds(_layout).Contains(capturedOrigin)
                : layout.TopStatusBar.Contains(capturedOrigin);
            _consumeLeftGesture |= OperationsPages.KeyAt(capturedOrigin, layout) >= 0;
            consumedGesture |= _consumeLeftGesture;
        }
        if (!input.IsMouseButtonDown(PlatformMouseButton.Left)) _consumeLeftGesture = false;
        bool transition = _initialized && (_layout != layout || _session != snapshot?.SessionId);
        bool newSession = _session != snapshot?.SessionId;
        _initialized = true; _layout = layout; _session = snapshot?.SessionId ?? default;
        if (newSession || snapshot?.PlayerExperience?.IsMatchComplete == true)
        {
            _rules.Close(); _templates.Close(); _production.Close(); _templates.Reset(_session); View = default; _lastRouteFocus = default; _armed = false;
            interaction.SetOperationsOpen(false);
        }
        View = View with { Suppressed = blocked || input.FocusLostThisFrame };
        if (View.Suppressed)
        {
            _production.CancelInput(input);
            _armed = false;
            if (View.TemplateControls.HasValue)
            { _templates.Update(input, snapshot, layout, true, selection); View = View with { TemplateControls = _templates.View }; }
            if (View.RuleControls.HasValue)
            { _rules.Update(input, snapshot, layout, true, selection); View = View with { RuleControls = _rules.View }; }
            SynchronizeKeys(input);
            interaction.SetOperationsOpen(false);
            return new(consumedGesture);
        }
        interaction.SetOperationsOpen(View.Open);
        bool usable = !inputCaptured && !transition && snapshot is { SessionId.IsSpecified: true, PlayerExperience: not null };
        if (fresh)
            _pageKey = usable && input.TryGetMousePressPosition(PlatformMouseButton.Left, out var keyOrigin) ? OperationsPages.KeyAt(keyOrigin, layout) : -1;
        if (_pageKey >= 0)
        {
            if (!usable) _pageKey = -1;
            else if (!input.IsMouseButtonDown(PlatformMouseButton.Left))
            {
                int key = _pageKey;
                _pageKey = -1;
                if (input.HasPointerPosition && OperationsPages.KeyAt(input.PointerPosition, layout) == key)
                    TogglePage((OperationsPage)key, input, interaction);
            }
            return new(true);
        }
        if (View.Open && View.Production.HasValue)
        {
            var result = _production.Update(input, snapshot, layout, selection?.Entities,
                inputCaptured || transition || snapshot?.PlayerExperience is null);
            View = View with { Production = _production.View };
            if (result.Close) Close(input, interaction);
            else if (result.Back) { _production.Close(); View = View with { Production = null }; input.SuppressHeldInput(); }
            return new(result.Captured || consumedGesture, result.Navigate,
                result.Controls ? PlayerActionPanelMode.UnitProduction : PlayerActionPanelMode.Closed, result.Rally);
        }
        var panel = OperationsLayout.Panel(layout);
        bool captured = consumedGesture || input.HasPointerPosition && View.Open && panel.Contains(input.PointerPosition);
        if (View.Open && View.TemplateControls.HasValue)
        {
            _armed = false;
            _templates.Update(input, snapshot, layout, inputCaptured || transition || snapshot?.PlayerExperience is null, selection);
            View = View with { TemplateControls = _templates.View.Open ? _templates.View : null };
            return new(captured || input.HasPointerPosition && panel.Contains(input.PointerPosition));
        }
        if (View.Open && View.RuleControls.HasValue)
        {
            _armed = false;
            _rules.Update(input, snapshot, layout, inputCaptured || transition || snapshot?.PlayerExperience is null, selection);
            View = View with { RuleControls = _rules.View.Open ? _rules.View : null };
            return new(captured || input.HasPointerPosition && panel.Contains(input.PointerPosition));
        }
        if (inputCaptured || transition || snapshot?.PlayerExperience is null ||
            !snapshot.SessionId.IsSpecified || snapshot.PlayerExperience.Value.IsMatchComplete)
        {
            _armed = false;
            SynchronizeKeys(input);
            return new(captured);
        }
        if (View.Open && !View.Notifications && !panel.IsEmpty)
        {
            if (Pressed(input, GameplayAction.NextItem)) _overviewFocus = _overviewFocus == 13 ? 15 : _overviewFocus == 15 ? 0 : _overviewFocus == 0 ? 14 : _overviewFocus == 14 ? 16 : 13;
            View = View with { RuleEntryFocused = _overviewFocus == 13, TemplateEntryFocused = _overviewFocus == 15, MeasurementFocused = _overviewFocus == 14, QueueEntryFocused = _overviewFocus == 16 };
            if (Pressed(input, GameplayAction.Activate))
            {
                if (_overviewFocus == 0) Close(input, interaction);
                else if (_overviewFocus == 14) NextMeasurement();
                else if (_overviewFocus == 15) OpenTemplates(input, snapshot, layout, selection);
                else if (_overviewFocus == 16) OpenProduction(input);
                else OpenRules(input, snapshot, layout, selection);
                return new(true);
            }
        }
        else SynchronizeKeys(input);

        if (fresh && input.TryGetMousePressPosition(PlatformMouseButton.Left, out var pressOrigin))
        {
            _armed = View.Open ? panel.Contains(pressOrigin) : layout.TopStatusBar.Contains(pressOrigin);
            _armedPress = press;
            _armedOrigin = pressOrigin;
            _armedView = View;
            _armedRowIndex = -1;
            _armedRowEntity = default;
            _armedNavigationTarget = default;
            if (_armed && View.Open && !View.Notifications &&
                OperationsSnapshot.Resolve(snapshot) is { } pressedData)
                for (int index = 3; index <= 8; index++)
                    if (OperationsLayout.Control(layout, index).Contains(pressOrigin))
                    {
                        _armedRowIndex = index;
                        _armedRowEntity = OperationsLayout.Row(pressedData, View, index - 3)?.Entity ?? default;
                        break;
                    }
        }
        if (fresh && _armed && View.Open && !View.Notifications && OperationsSnapshot.Resolve(snapshot) is { } navigationData)
            for (int index = 9; index <= 11; index++)
                if (OperationsLayout.Control(layout, index).Contains(_armedOrigin))
                    _armedNavigationTarget = NavigationTarget(snapshot, navigationData, index);
        captured |= _armed && View.Open && panel.Contains(_armedOrigin);
        if (!input.WasMouseButtonReleased(PlatformMouseButton.Left)) return new(captured);

        bool activate = _armed && _armedPress == press && _armedView == View && input.HasPointerPosition;
        var origin = _armedOrigin;
        _armed = false;
        if (!activate) return new(captured);
        var release = input.PointerPosition;

        if (!View.Open)
        {
            if (layout.TopStatusBar.Contains(origin) && layout.TopStatusBar.Contains(release))
            {
                View = new(true, Session: _session);
                interaction.SetOperationsOpen(true);
                return new(true);
            }
            return new(captured);
        }
        if (!panel.Contains(origin) || !panel.Contains(release)) return new(captured);
        if (View.Notifications)
        {
            if (OperationsLayout.NotificationControl(layout, 0).Contains(origin) &&
                OperationsLayout.NotificationControl(layout, 0).Contains(release))
            { View = default; interaction.SetOperationsOpen(false); }
            else if (OperationsLayout.NotificationControl(layout, 1).Contains(origin) &&
                     OperationsLayout.NotificationControl(layout, 1).Contains(release))
                View = View with { Notifications = false, Page = 0 };
            else if (OperationsLayout.NotificationControl(layout, 2).Contains(origin) &&
                     OperationsLayout.NotificationControl(layout, 2).Contains(release))
                View = View with { Page = View.Page == int.MaxValue ? 0 : View.Page + 1 };
            return new(true);
        }
        if (OperationsLayout.Control(layout, 0).Contains(origin) &&
            OperationsLayout.Control(layout, 0).Contains(release))
        { View = default; interaction.SetOperationsOpen(false); return new(true); }
        if (OperationsLayout.Control(layout, 12).Contains(origin) &&
            OperationsLayout.Control(layout, 12).Contains(release))
        { View = View with { Notifications = true, Page = 0 }; return new(true); }
        if (OperationsLayout.Control(layout, 13).Contains(origin) && OperationsLayout.Control(layout, 13).Contains(release))
        { OpenRules(input, snapshot, layout, selection); return new(true); }
        if (OperationsLayout.Control(layout, 15).Contains(origin) && OperationsLayout.Control(layout, 15).Contains(release))
        { OpenTemplates(input, snapshot, layout, selection); return new(true); }
        if (OperationsLayout.Control(layout, 14).Contains(origin) && OperationsLayout.Control(layout, 14).Contains(release))
        { NextMeasurement(); return new(true); }
        if (OperationsLayout.Control(layout, 16).Contains(origin) && OperationsLayout.Control(layout, 16).Contains(release))
        { OpenProduction(input); return new(true); }
        if (OperationsSnapshot.Resolve(snapshot) is not { } data) return new(true);
        for (int index = 1; index <= 11; index++)
        {
            var control = OperationsLayout.Control(layout, index);
            if (!control.Contains(origin) || !control.Contains(release)) continue;
            if (index == 1) View = View with { Filter = (OperationsCategory)(((int)View.Filter + 1) % 6), Page = 0, Selected = default };
            else if (index == 2) View = View with { Page = OperationsLayout.Row(data, View with { Page = View.Page + 1 }, 0) is null ? 0 : View.Page + 1, Selected = default };
            else if (index is >= 3 and <= 8 && OperationsLayout.Row(data, View, index - 3) is { } row &&
                     _armedRowIndex == index && _armedRowEntity == row.Entity)
                View = View with { Selected = row.Entity, MeasurementPage = 0 };
            else if (index == 11)
            {
                EntityId target = NavigationTarget(snapshot, data, index);
                if (target != _armedNavigationTarget || !OperationsWorldOverlay.CanFocus(snapshot, target)) return new(true);
                _lastRouteFocus = target;
                if (OperationsDiagnosisSnapshot.Resolve(snapshot) is { Root.IsValid: true } ||
                    OperationsCauseSnapshot.Resolve(snapshot)?.NextRelatedMember(View.Selected).IsValid == true)
                    View = View with { Selected = target };
                return new(true, target);
            }
            else if (index is 9 or 10)
            {
                foreach (var facility in data.Facilities)
                    if (facility.Entity == View.Selected)
                    {
                        if (index == 10 && facility.Controls == PlayerActionPanelMode.Closed) return new(true);
                        EntityId target = LogisticsStatusCatalog.IsBlocked(facility.Service) &&
                            facility.Service.VehicleQueue is { WaitReason: not VehicleQueueWaitReason.Unavailable } queue
                            ? queue.Building : facility.Entity;
                        if (target != _armedNavigationTarget || !OperationsWorldOverlay.CanFocus(snapshot, target)) return new(true);
                        return new(true, target, index == 10 ? facility.Controls : PlayerActionPanelMode.Closed);
                    }
            }
            break;
        }
        return new(true);
    }

    private EntityId NavigationTarget(PresentationSnapshot? snapshot, OperationsSnapshot data, int index)
    {
        if (!OperationsWorldOverlay.CanFocus(snapshot, View.Selected)) return default;
        if (index == 11)
        {
            EntityId chain = OperationsActionGuidance.NextChainEntity(OperationsDiagnosisSnapshot.Resolve(snapshot), View.Selected);
            if (chain.IsValid) return OperationsWorldOverlay.CanFocus(snapshot, chain) ? chain : default;
            EntityId related = OperationsCauseSnapshot.Resolve(snapshot)?.NextRelatedMember(View.Selected, _lastRouteFocus) ?? default;
            if (related.IsValid) return OperationsWorldOverlay.CanFocus(snapshot, related) ? related : default;
            EntityId first = default, next = default;
            foreach (var route in data.Routes)
            {
                EntityId target = route.Source == View.Selected ? route.Destination :
                    route.Destination == View.Selected ? route.Source : default;
                if (!OperationsWorldOverlay.CanFocus(snapshot, target)) continue;
                if (!first.IsValid || target.CompareTo(first) < 0) first = target;
                if (target.CompareTo(_lastRouteFocus) > 0 && (!next.IsValid || target.CompareTo(next) < 0)) next = target;
            }
            return next.IsValid ? next : first;
        }
        foreach (var facility in data.Facilities)
            if (facility.Entity == View.Selected)
                return LogisticsStatusCatalog.IsBlocked(facility.Service) &&
                    facility.Service.VehicleQueue is { WaitReason: not VehicleQueueWaitReason.Unavailable } queue
                    ? queue.Building : facility.Entity;
        return default;
    }
    private int _pageKey = -1;
    /// <summary>Opens a page, or closes it if it is the open one.</summary>
    private void TogglePage(OperationsPage page, InputState input, PresentationInteractionState interaction)
    {
        if (View.Open && OperationsPages.Of(View) == page) { Close(input, interaction); return; }
        if (page == OperationsPage.Reports) OpenNotifications(_session, interaction);
        else OpenCategory(page == OperationsPage.Supply ? OperationsCategory.Supply : OperationsCategory.All, _session, interaction);
        if (page == OperationsPage.Production) OpenProduction(input);
        _press = input.MousePressSequence(PlatformMouseButton.Left);
    }
    private void NextMeasurement() => View = View with { MeasurementPage = View.MeasurementPage == int.MaxValue ? 0 : View.MeasurementPage + 1 };
    private void OpenProduction(InputState input)
    { _armed = false; _rules.Close(); _templates.Close(); _production.Open(); _production.CancelInput(input); View = View with { Production = _production.View }; input.SuppressHeldInput(); }
    private void OpenTemplates(InputState input, PresentationSnapshot? snapshot, in GameplayHudLayout layout, SelectionSet? selection)
    {
        _armed = false; _rules.Close();
        _templates.Open();
        _templates.Update(input, snapshot, layout, true, selection);
        View = View with { RuleControls = null, TemplateControls = _templates.View, Selected = default };
    }
    private void OpenRules(InputState input, PresentationSnapshot? snapshot, in GameplayHudLayout layout, SelectionSet? selection)
    {
        _armed = false;
        _templates.Close();
        _rules.Open();
        _rules.Update(input, snapshot, layout, true, selection);
        View = View with { RuleControls = _rules.View, Selected = _rules.View.Data?.Facility ?? default };
    }
    private bool Pressed(InputState input, GameplayAction action)
    {
        PlatformKey key = _bindings.Key(action);
        ulong sequence = input.KeyPressSequence(key);
        bool pressed = sequence != _keys[(int)key] && input.IsKeyDown(key);
        _keys[(int)key] = sequence;
        return pressed;
    }
    private void SynchronizeKeys(InputState input)
    { for (int i = 0; i < _keys.Length; i++) _keys[i] = input.KeyPressSequence((PlatformKey)i); }

}
