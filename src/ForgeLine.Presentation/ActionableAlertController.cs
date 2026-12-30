using System.Globalization;
using System.Numerics;
using System.Text;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

public readonly record struct AlertNotification(PlayerAlertState Kind, bool Feedback = false, int Hidden = 0, bool Local = false);
public readonly record struct AlertActivation(bool Captured, EntityId Target = default, bool OpenOperations = false,
    OperationsCategory Category = OperationsCategory.Blocked, bool NotificationDetails = false)
{
    /// <summary>Set instead of a target when the alert is about an area.</summary>
    public Vector3? Position { get; init; }
}

/// <summary>Presentation-only identity, page and reversible expansion progress. Never grants target authority.</summary>
public readonly record struct NotificationExpansion(AlertNotification Item, AlertIdentity Identity, ulong Revision,
    bool Open = false, float Progress = 0, int Page = 0, string Content = "")
{
    /// <summary>Warnings that nobody has acknowledged yet.</summary>
    public PlayerAlertState Unacknowledged { get; init; }
    public bool Matches(in NotificationCardLayout card) =>
        (Open || Progress > 0) && card.Item == Item && card.Identity == Identity &&
        card.Revision == Revision && card.Item.Hidden == 0;
}

/// <summary>Navigation only; retains short clicks, rejects lifecycle edges and never emits simulation commands.</summary>
public sealed class ActionableAlertController
{
    private ulong _press, _keyPress;
    private SimulationSessionId _session;
    private PlayerId _player;
    private SimulationTick _tick;
    private GameplayHudLayout _layout;
    private bool _initialized;
    private double _feedbackSeconds;
    private bool _pending;
    private int _row;
    private AlertNotification _item;
    private AlertIdentity _identity;
    private NotificationStackLayout _pressedStack;
    private bool _details;
    private EntityId _target;
    private Vector3? _position;
    private AlertIdentity _focusCursor;
    private int _focusRevision;
    private bool _hasFocusCursor;
    private bool _pressFocus;
    private bool _pressPaging;
    private OperationsCauseSnapshot? _pressedCauses;
    private OperationsCauseSnapshot? _expandedCauses;
    private OperationsCauseSnapshot? _focusedCauses;
    private EntityId _lastPowerMember;
    private float _expansionPosition;
    private EntityId _expandedTarget;
    private int _expandedStackRevision;
    private NotificationExpansion _expansion;
    public NotificationExpansion Expansion => _expansion with
    {
        Unacknowledged = _unacknowledged,
        Progress = UiMotionTimeline.SmoothStep(TimeSpan.FromMilliseconds(_expansionPosition * 200),
            TimeSpan.FromMilliseconds(200))
    };
    /// <summary>An acknowledged warning that still holds asks for attention again after this time.</summary>
    public static readonly TimeSpan RepeatAfter = TimeSpan.FromSeconds(60);
    private readonly AlertIdentity[] _acknowledged = new AlertIdentity[AlertLifecycleTracker.Categories];
    private readonly SimulationTick[] _acknowledgedAt = new SimulationTick[AlertLifecycleTracker.Categories];
    private PlayerAlertState _unacknowledged;
    private bool _pressHeader;
    private ulong _acknowledgePress;
    public string Feedback { get; private set; } = string.Empty;
    public void Unavailable() { Feedback = "TARGET UNAVAILABLE - OPEN OPERATIONS"; _feedbackSeconds = 3; }
    public void CancelInput(InputState input) { _press = input.MousePressSequence(PlatformMouseButton.Left); _pending = false; }
    public AlertActivation Update(InputState input, PresentationSnapshot? snapshot, in GameplayHudLayout layout, bool blocked = false, double seconds = 0, bool dockExpanded = false, string localFeedback = "",
        bool animateDetails = true, GameplayBindingRegistry? bindings = null)
    {
        if (_session.IsSpecified && snapshot?.SessionId is { IsSpecified: true } incoming &&
            (incoming.Value < _session.Value || incoming == _session && snapshot.Tick.Value < _tick.Value))
        { CancelInput(input); _keyPress = input.KeyPressSequence((bindings ?? GameplayBindingRegistry.Default).Key(GameplayAction.NextAlert)); ResetTransient(); return default; }
        _feedbackSeconds = Math.Max(0, _feedbackSeconds - Math.Max(0, seconds));
        if (_feedbackSeconds == 0) Feedback = string.Empty;
        PlatformKey key = (bindings ?? GameplayBindingRegistry.Default).Key(GameplayAction.NextAlert);
        ulong keyPress = input.KeyPressSequence(key);
        bool nextAlert = input.WasKeyPressed(key) && keyPress != _keyPress;
        _keyPress = keyPress;
        PlatformKey acknowledgeKey = (bindings ?? GameplayBindingRegistry.Default).Key(GameplayAction.AcknowledgeAlerts);
        ulong acknowledgePress = input.KeyPressSequence(acknowledgeKey);
        bool acknowledge = input.WasKeyPressed(acknowledgeKey) && acknowledgePress != _acknowledgePress;
        _acknowledgePress = acknowledgePress;
        ulong press = input.MousePressSequence(PlatformMouseButton.Left); bool fresh = press != _press; _press = press;
        PlayerId currentPlayer = snapshot?.PlayerExperience?.Player ?? default;
        bool changed = _initialized && (_layout != layout || _session != snapshot?.SessionId ||
            _player != currentPlayer);
        _initialized = true; _layout = layout;
        if (_session != snapshot?.SessionId || _player != currentPlayer)
        { Feedback = string.Empty; _feedbackSeconds = 0; ResetTransient(); }
        _session = snapshot?.SessionId ?? default;
        _player = currentPlayer;
        _tick = snapshot?.Tick ?? default;
        if (blocked || input.FocusLostThisFrame || snapshot?.PlayerExperience is not { IsMatchComplete: false } experience)
        { _pending = false; _expansionPosition = _expansion.Open ? 1 : 0; return default; }
        ObserveAcknowledged(ActionableAlertSnapshot.Resolve(snapshot), snapshot.TickDuration);
        var plain = ActionableAlertLayout.Resolve(snapshot, layout, dockExpanded, localFeedback);
        var alerts = ActionableAlertSnapshot.Resolve(snapshot);
        experience = alerts?.Preferences.Apply(experience) ?? experience;
        var causes = OperationsCauseSnapshot.Resolve(snapshot);
        if ((_expansion.Open || _expansionPosition > 0) &&
            (!HasExpandedCard(plain) || _expandedStackRevision != plain.Revision ||
                !ExpandedSourceCurrent(alerts, causes)))
        { _expansion = default; _expansionPosition = 0; }
        float requested = _expansion.Open ? 1 : 0;
        bool settleDetails = !animateDetails || changed || !double.IsFinite(seconds) ||
            seconds > .25;
        _expansionPosition = settleDetails ? requested : Math.Clamp(_expansionPosition +
            (float)Math.Max(0, seconds) / .2f * (requested > _expansionPosition ? 1 : -1), 0, 1);
        if (!_expansion.Open && _expansionPosition == 0) _expansion = default;
        var stack = _expansion.Open || _expansionPosition > 0
            ? ActionableAlertLayout.Resolve(snapshot, layout, dockExpanded, localFeedback, Expansion)
            : plain;
        bool originValid = input.TryGetMousePressPosition(PlatformMouseButton.Left, out var origin);
        bool captured = _pending || input.HasPointerPosition && stack.Contains(input.PointerPosition) || fresh && originValid && stack.Contains(origin);
        if (changed) { _pending = false; return new(captured); }
        if (acknowledge && _unacknowledged != PlayerAlertState.None)
        {
            _pending = false;
            Acknowledge(alerts, _unacknowledged);
            return new(captured);
        }
        if (nextAlert && !input.IsKeyDown(PlatformKey.LeftControl) && !input.IsKeyDown(PlatformKey.RightControl) &&
            !input.IsKeyDown(PlatformKey.LeftShift) && !input.IsKeyDown(PlatformKey.RightShift) && !input.WasKeyPressedWithShift(key) && !input.WasKeyPressedWithControl(key))
        {
            _pending = false;
            return NextAlert(experience, alerts, plain.Revision);
        }
        if (fresh)
        {
            _pending = false; _identity = default;
            if (!originValid || !stack.Contains(origin)) return new(captured);
            _row = stack.Hit(origin);
            _pressHeader = _row < 0 && stack.Header.Contains(origin);
            if (_pressHeader) { _pending = true; _pressedStack = stack; return new(true); }
            if (_row < 0) return new(captured);
            var card = stack.Card(_row);
            _item = card.Item;
            _pressedCauses = causes;
            _pressedStack = stack;
            _details = card.Item.Hidden > 0 || card.Truncated && !card.Details.IsEmpty && card.Details.Contains(origin);
            _pressFocus = !_details && !card.Action.IsEmpty && card.Action.Contains(origin);
            _pressPaging = !card.ExpansionBounds.IsEmpty && card.ExpansionBounds.Contains(origin);
            _pending = true;
            _target = default; _position = null;
            if (alerts is not null)
                for (int i = 0; i < alerts.Alerts.Count; i++)
                    if (alerts.Alerts[i].Identity.Kind == _item.Kind)
                    { _identity = alerts.Alerts[i].Identity; _target = alerts.Alerts[i].Target; _position = alerts.Alerts[i].Position; }
        }
        if (!_pending || input.IsMouseButtonDown(PlatformMouseButton.Left)) return new(captured);
        _pending = false;
        if (_pressHeader)
        {
            _pressHeader = false;
            if (input.HasPointerPosition && stack.Header.Contains(input.PointerPosition)) Acknowledge(alerts, _unacknowledged);
            return new(true);
        }
        if (!input.HasPointerPosition || _row < 0 || _row >= stack.Count ||
            !stack.Card(_row).InteractiveBounds.Contains(input.PointerPosition) || stack != _pressedStack) return new(true);
        var item = stack.Card(_row).Item;
        if (item.Kind != _item.Kind || (item.Hidden > 0) != (_item.Hidden > 0)) return new(true);
        var releasedCard = stack.Card(_row);
        bool releasedDetails = item.Hidden > 0 || releasedCard.Truncated &&
            !releasedCard.Details.IsEmpty && releasedCard.Details.Contains(input.PointerPosition);
        bool releasedFocus = !_details && !releasedCard.Action.IsEmpty &&
            releasedCard.Action.Contains(input.PointerPosition);
        bool releasedPaging = !releasedCard.ExpansionBounds.IsEmpty &&
            releasedCard.ExpansionBounds.Contains(input.PointerPosition);
        if (_details != releasedDetails || _pressFocus != releasedFocus || _pressPaging != releasedPaging) return new(true);
        // Whoever opens a report has seen it.
        Acknowledge(alerts, item.Kind);
        if (_details) return new(true, OpenOperations: true, NotificationDetails: true);
        if (_pressPaging)
        {
            _expansion = _expansion with { Page = _expansion.Page + 1 };
            return new(true);
        }
        if (!_pressFocus)
        {
            if (_expansion.Open && _expansion.Matches(releasedCard))
                _expansion = _expansion with { Open = false };
            else
            {
                _expansion = new(item, releasedCard.Identity, releasedCard.Revision, true,
                    _expansionPosition, 0, BuildDetail(experience, alerts, item, localFeedback, causes, snapshot.TickDuration));
                _expandedTarget = _target;
                _expandedCauses = causes;
                _expandedStackRevision = plain.Revision;
                _expansionPosition = 0;
            }
            return new(true);
        }
        if (item.Kind == PlayerAlertState.None) return new(true, OpenOperations: true, NotificationDetails: true);
        if (alerts is null) { Unavailable(); return new(true, OpenOperations: true, Category: AlertLifecycleTracker.Category(item.Kind)); }
        bool stillCurrent = false;
        for (int i = 0; i < alerts.Alerts.Count; i++)
            if (alerts.Alerts[i].Identity == _identity && alerts.Alerts[i].Target == _target &&
                alerts.Alerts[i].Identity.Kind == item.Kind) { stillCurrent = true; break; }
        if (!stillCurrent) return new(true);
        if (item.Kind == PlayerAlertState.LowPower && causes is not null)
        {
            if (!OperationsCauseSnapshot.SameMembership(_pressedCauses, causes)) return new(true);
            EntityId previous = OperationsCauseSnapshot.SameMembership(_focusedCauses, causes) ? _lastPowerMember : default;
            EntityId member = causes.NextPowerMember(previous);
            if (member.IsValid)
            {
                _focusedCauses = causes; _lastPowerMember = member;
                return new(true, member, Category: OperationsCategory.Power);
            }
        }
        if (!_target.IsValid && !_position.HasValue)
        {
            Unavailable();
            return new(true, OpenOperations: true, Category: AlertLifecycleTracker.Category(item.Kind));
        }
        // Cycle only through currently published, locally authorized, focusable conditions.
        // Count/order/target revisions reset the cursor instead of reusing a stale index.
        bool advance = _hasFocusCursor && _focusRevision == plain.Revision;
        int count = ResourcePowerHudModel.ResolveNotificationCount(experience);
        int start = 0;
        for (int i = 0; i < count; i++)
        {
            var candidate = ActionableAlertLayout.Ordered(experience, i);
            if ((advance && candidate.Kind == _focusCursor.Kind) ||
                (!advance && candidate.Kind == item.Kind))
            {
                start = advance ? (i + 1) % count : i;
                break;
            }
        }
        for (int offset = 0; offset < count; offset++)
        {
            var candidate = ActionableAlertLayout.Ordered(experience, (start + offset) % count);
            if (candidate.Feedback || candidate.Kind == PlayerAlertState.None) continue;
            for (int a = 0; a < alerts.Alerts.Count; a++)
                if (alerts.Alerts[a].Identity.Kind == candidate.Kind &&
                    alerts.Alerts[a].CanFocus)
                {
                    Acknowledge(alerts, candidate.Kind);
                    _focusCursor = alerts.Alerts[a].Identity;
                    _hasFocusCursor = true;
                    _focusRevision = plain.Revision;
                    return new(true, alerts.Alerts[a].Target, Category: alerts.Alerts[a].Operations) { Position = alerts.Alerts[a].Position };
                }
        }
        _hasFocusCursor = false;
        Unavailable();
        return new(true, OpenOperations: true, Category: AlertLifecycleTracker.Category(item.Kind));
    }

    private void ObserveAcknowledged(ActionableAlertSnapshot? alerts, TimeSpan tickDuration)
    {
        _unacknowledged = PlayerAlertState.None;
        if (alerts is null) return;
        for (int i = 0; i < alerts.Alerts.Count; i++)
        {
            var identity = alerts.Alerts[i].Identity;
            if (alerts.Alerts[i].Severity == AlertSeverity.Information) continue;
            int slot = AlertLifecycleTracker.Slot(identity.Kind);
            bool seen = _acknowledged[slot] == identity && _acknowledgedAt[slot].Value <= _tick.Value &&
                (_tick.Value - _acknowledgedAt[slot].Value) * tickDuration.TotalSeconds < RepeatAfter.TotalSeconds;
            if (!seen) _unacknowledged |= identity.Kind;
        }
    }

    private void Acknowledge(ActionableAlertSnapshot? alerts, PlayerAlertState kinds)
    {
        if (alerts is null) return;
        for (int i = 0; i < alerts.Alerts.Count; i++)
        {
            var identity = alerts.Alerts[i].Identity;
            if ((kinds & identity.Kind) == 0) continue;
            int slot = AlertLifecycleTracker.Slot(identity.Kind);
            _acknowledged[slot] = identity; _acknowledgedAt[slot] = _tick;
            _unacknowledged &= ~identity.Kind;
        }
    }

    private AlertActivation NextAlert(in PlayerExperienceSnapshot experience, ActionableAlertSnapshot? alerts, int revision)
    {
        if (alerts is null) { Unavailable(); return new(false, OpenOperations: true); }
        int count = ResourcePowerHudModel.ResolveNotificationCount(experience), start = 0;
        if (count == 0) { Feedback = "NO ACTIVE ALERTS"; _feedbackSeconds = 3; return default; }
        if (_hasFocusCursor && _focusRevision == revision)
            for (int i = 0; i < count; i++)
                if (ActionableAlertLayout.Ordered(experience, i).Kind == _focusCursor.Kind) { start = (i + 1) % count; break; }
        for (int offset = 0; offset < count; offset++)
        {
            var candidate = ActionableAlertLayout.Ordered(experience, (start + offset) % count);
            if (candidate.Feedback) continue;
            foreach (var alert in alerts.Alerts)
                if (alert.Identity.Kind == candidate.Kind && alert.CanFocus)
                {
                    Acknowledge(alerts, alert.Identity.Kind);
                    _focusCursor = alert.Identity; _hasFocusCursor = true; _focusRevision = revision;
                    return new(false, alert.Target, Category: alert.Operations) { Position = alert.Position };
                }
        }
        Unavailable();
        return new(false, OpenOperations: true, NotificationDetails: true);
    }

    private bool HasExpandedCard(in NotificationStackLayout stack)
    {
        for (int i = 0; i < stack.Count; i++)
            if ((_expansion with { Progress = _expansionPosition }).Matches(stack.Card(i))) return true;
        return false;
    }

    private bool ExpandedSourceCurrent(ActionableAlertSnapshot? alerts, OperationsCauseSnapshot? causes)
    {
        if (_expansion.Item.Feedback || _expansion.Item.Local) return true;
        if (_expansion.Item.Kind == PlayerAlertState.LowPower &&
            !OperationsCauseSnapshot.SameMembership(_expandedCauses, causes)) return false;
        if (alerts is null) return false;
        for (int i = 0; i < alerts.Alerts.Count; i++)
            if (alerts.Alerts[i].Identity == _expansion.Identity &&
                alerts.Alerts[i].Target == _expandedTarget) return true;
        return false;
    }

    private static string BuildDetail(in PlayerExperienceSnapshot experience,
        ActionableAlertSnapshot? alerts, in AlertNotification item, string localFeedback, OperationsCauseSnapshot? causes, TimeSpan tickDuration)
    {
        Span<char> buffer = stackalloc char[NotificationText.Capacity];
        var text = new StringBuilder(320);
        text.Append(NotificationText.FullTitle(experience, alerts, item, localFeedback)).Append('\n');
        Add("Alert.Kind", NotificationText.Level(NotificationText.Severity(experience, item)));
        if (item.Local || item.Feedback)
        {
            string reason = item.Local ? "" : ResourcePowerHudRenderer.ResolveFailureLabel(experience.Feedback);
            if (reason.Length > 0) Add("Alert.Reason", HudText.Say(reason));
            Add("Alert.Next", HudText.Get("Alert.NextReports"));
            return text.ToString();
        }
        ActionableAlert? source = NotificationText.Source(alerts, item.Kind);
        if (item.Kind == PlayerAlertState.CargoFleetShortage && source?.Fleet is { } fleet)
        {
            text.Append(NotificationText.Detail(experience, alerts, item, buffer)).Append('\n');
            Add("Alert.IdleTrucks", fleet.IdleTrucks.ToString(CultureInfo.InvariantCulture));
            Add("Alert.Next", HudText.Get("Alert.NextFleet"));
            return text.ToString();
        }
        bool shared = false;
        if (item.Kind == PlayerAlertState.LowPower && causes is not null)
        {
            int members = 0;
            foreach (var group in causes.Groups)
                if (group.Reason == OperationsDiagnosisReason.NoPower) members += group.Members.Count;
            shared = members > 0;
            if (shared) Add("Alert.Affected", $"{members} {HudText.Get(members == 1 ? "Alert.Facility" : "Alert.Facilities")}");
            if (causes.Limited) text.Append(HudText.Get("Alert.Partial")).Append('\n');
        }
        int affected = item.Kind == PlayerAlertState.SupplyCritical ? experience.CriticalSupplyUnits :
            item.Kind == PlayerAlertState.ProductionBlocked ? experience.BlockedProductionFacilities : 0;
        if (affected > 0)
            Add("Alert.Affected", $"{affected} {HudText.Get(item.Kind == PlayerAlertState.SupplyCritical ?
                affected == 1 ? "Alert.Unit" : "Alert.Units" : affected == 1 ? "Alert.Facility" : "Alert.Facilities")}");
        if (source is { } alert && tickDuration > TimeSpan.Zero)
        {
            Span<char> clock = stackalloc char[16];
            Add("Alert.Since", clock[..ReadoutFormat.Clock(clock, alert.Identity.Started.Value * tickDuration)].ToString());
        }
        Add("Alert.Next", HudText.Get(shared ? "Alert.NextPower" : source is { Target.IsValid: true } ? "Alert.NextShow" :
            source is { Position: not null } ? "Alert.NextSector" : "Alert.NextOpen"));
        return text.ToString();

        void Add(string caption, string value) => text.Append(HudText.Get(caption)).Append(": ").Append(value).Append('\n');
    }

    private void ResetTransient()
    {
        _pending = false;
        _hasFocusCursor = false;
        _focusCursor = default;
        _focusRevision = 0;
        _expansion = default;
        _expansionPosition = 0;
        _expandedTarget = default;
        _expandedStackRevision = 0;
        _pressedCauses = null; _expandedCauses = null; _focusedCauses = null; _lastPowerMember = default;
    }
}
