using System.Text;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>One bounded detail cache owned by the existing Operations surface.</summary>
internal sealed class NotificationDetailText
{
    private readonly string?[] _labels = new string?[AlertLifecycleTracker.Categories];
    private CargoFleetCapacityObservation? _fleet;
    private readonly string[] _lines = new string[6];
    private string _content = "";
    private int _page = -1, _pageSize;
    public int PageCount { get; private set; } = 1;
    private PlayerExperienceSnapshot _experience;
    private float _width, _size;
    private string _local = "";
    private ulong _session;
    private OperationsCauseSnapshot? _causes;
    public IReadOnlyList<string> Lines => _lines;
    public void Update(PresentationSnapshot snapshot, float width, float size, string local, int page = 0, int pageSize = 6)
    {
        local ??= "";
        pageSize = Math.Clamp(pageSize, 1, 6);
        var experience = snapshot.PlayerExperience ?? default;
        var alerts = ActionableAlertSnapshot.Resolve(snapshot);
        var causes = OperationsCauseSnapshot.Resolve(snapshot);
        bool causesChanged = !OperationsCauseSnapshot.SameMembership(_causes, causes);
        _causes = causes;
        bool changed = causesChanged || _session != snapshot.SessionId.Value || _width != width || _size != size || _local != local ||
            _experience.Alerts != experience.Alerts || _experience.Feedback != experience.Feedback ||
            _experience.CriticalSupplyUnits != experience.CriticalSupplyUnits ||
            _experience.BlockedProductionFacilities != experience.BlockedProductionFacilities ||
            ResourcePowerHudModel.IsCommandFeedbackVisible(_experience) != ResourcePowerHudModel.IsCommandFeedbackVisible(experience);
        CargoFleetCapacityObservation? currentFleet = null;
        if (alerts is not null)
            for (int i = 0; i < alerts.Alerts.Count; i++)
                if (alerts.Alerts[i].Identity.Kind == PlayerAlertState.CargoFleetShortage)
                    currentFleet = alerts.Alerts[i].Fleet;
        changed |= currentFleet != _fleet;
        _fleet = currentFleet;
        for (int i = 0; i < _labels.Length; i++)
        {
            string? label = alerts is not null && i < alerts.Alerts.Count ? alerts.Alerts[i].Label : null;
            changed |= _labels[i] != label; _labels[i] = label;
        }
        _experience = experience; _session = snapshot.SessionId.Value; _width = width; _size = size; _local = local;
        if (!changed && _page == page && _pageSize == pageSize) return;
        if (changed)
        {
            var text = new StringBuilder();
            int notifications = ResourcePowerHudModel.ResolveNotificationCount(experience);
            for (int i = 0; i < notifications; i++)
                text.Append(NotificationText.Line(experience, alerts, ActionableAlertLayout.Ordered(experience, i))).Append('\n');
            if (causes is not null)
            {
                foreach (var group in causes.Groups)
                    text.Append(HudText.Get(OperationsDiagnosisSnapshot.Label(group.Reason))).Append(": ").Append(group.Members.Count).Append(' ')
                        .Append(HudText.Get(group.Members.Count == 1 ? "Alert.Facility" : "Alert.Facilities")).Append('\n');
                if (causes.Limited) text.Append(HudText.Get("Alert.Partial")).Append('\n');
            }
            if (local.Length > 0) text.Append(HudText.Say(local)).Append('\n');
            _content = text.Length > 0 ? text.ToString() : HudText.Get("Alert.None");
        }
        _page = page; _pageSize = pageSize;
        int count = 0, offset = 0;
        while (offset < _content.Length)
        { _ = NotificationText.Line(_content.AsSpan(offset), MathF.Max(1, width), size, out int used); offset += used; count++; }
        PageCount = Math.Max(1, (count + pageSize - 1) / pageSize);
        int first = Math.Max(0, page) % PageCount * pageSize;
        Array.Fill(_lines, ""); offset = 0;
        for (int i = 0; i < first + pageSize && offset < _content.Length; i++)
        {
            var line = NotificationText.Line(_content.AsSpan(offset), MathF.Max(1, width), size, out int used);
            if (i >= first) _lines[i - first] = line.ToString();
            offset += used;
        }
    }
}
