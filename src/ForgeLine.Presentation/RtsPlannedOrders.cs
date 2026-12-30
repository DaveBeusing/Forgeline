using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Follows the orders given during a planning pause until the simulation resolves them. It only marks intent:
/// the command boundary and the simulation decide what is accepted.
/// </summary>
public sealed class RtsPlannedOrders
{
    /// <summary>Matches the host boundary. The command boundary accepts fewer.</summary>
    public const int Capacity = 256;
    private const float RejectedSeconds = 4;
    private static readonly BuildingDefinitionCatalog Buildings = InitialBuildingDefinitions.CreateCatalog();
    private static readonly Vector4 PendingColor = RtsSelectionVisualStyle.Queued;
    private static readonly Vector4 RejectedColor = RtsSelectionVisualStyle.Blocked;

    private readonly List<Entry> _entries = [];
    // A result can be drained before its submission receipt.
    private readonly List<PlayerCommandResultReadModel> _earlyResults = [];
    private bool _planning;
    private int _accepted;
    private int _rejected;

    /// <summary>Orders that still wait for the simulation.</summary>
    public int PendingCount { get; private set; }

    public bool HasMarkers => _entries.Count > 0;

    public void SetPlanning(bool planning) => _planning = planning;

    /// <summary>Follows a submitted order. Orders given while time runs are ignored.</summary>
    public void Track(ulong hostSequence, Vector3? position = null, AxisAlignedBounds? footprint = null)
    {
        if (!_planning || PendingCount >= Capacity) return;
        _entries.Add(new(hostSequence, default, default, position, footprint, 0));
        PendingCount++;
    }

    public void ObserveSubmission(ulong hostSequence, PlayerCommandSubmissionReceipt? receipt)
    {
        int index = _entries.FindIndex(entry => entry.HostSequence == hostSequence);
        if (index < 0) return;
        if (receipt is not { Accepted: true } accepted)
        {
            // The client already reports a refused submission.
            RemovePending(index);
        }
        else
        {
            _accepted++;
            _entries[index] = _entries[index] with
            { HostSequence = 0, Session = accepted.SessionId, Correlation = accepted.CorrelationId };
            int early = _earlyResults.FindIndex(result =>
                result.SessionId == accepted.SessionId && result.CorrelationId == accepted.CorrelationId);
            if (early >= 0) Resolve(index, _earlyResults[early]);
        }
        if (!AwaitsReceipt()) _earlyResults.Clear();
    }

    public void ObserveResult(in PlayerCommandResultReadModel result)
    {
        for (int index = 0; index < _entries.Count; index++)
        {
            Entry entry = _entries[index];
            if (!entry.Correlation.IsSpecified || entry.Session != result.SessionId ||
                entry.Correlation != result.CorrelationId) continue;
            Resolve(index, result);
            return;
        }
        if (_earlyResults.Count < Capacity && AwaitsReceipt()) _earlyResults.Add(result);
    }

    public void Advance(TimeSpan elapsed)
    {
        float seconds = MathF.Max(0, (float)elapsed.TotalSeconds);
        for (int index = _entries.Count - 1; index >= 0; index--)
        {
            Entry entry = _entries[index];
            if (entry.RejectedFor <= 0) continue;
            if (entry.RejectedFor <= seconds) _entries.RemoveAt(index);
            else _entries[index] = entry with { RejectedFor = entry.RejectedFor - seconds };
        }
    }

    /// <summary>Reports once per plan, after the last planned order was resolved, and only if something failed.</summary>
    public bool TryTakeSummary(out string summary)
    {
        summary = string.Empty;
        if (_planning || PendingCount > 0 || _accepted == 0) return false;
        if (_rejected > 0) summary = $"{_rejected} OF {_accepted} PLANNED ORDERS REJECTED";
        _accepted = _rejected = 0;
        return summary.Length > 0;
    }

    public void Draw(DebugDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (Entry entry in _entries)
        {
            bool rejected = entry.RejectedFor > 0;
            Vector4 color = rejected ? RejectedColor : PendingColor;
            if (entry.Footprint is { } footprint) draw.Box(footprint, color);
            else if (entry.Position is { } position)
                RtsWorldMarkerVisualization.DrawTarget(draw, position, !rejected, PendingColor, RejectedColor);
        }
    }

    public static AxisAlignedBounds? FootprintOf(in BuildingPlacementRequest request) =>
        Buildings.TryGet(request.BuildingId, out BuildingDefinition? definition)
            ? ConstructionGrid.BuildingEnvelope(request.Position, definition.Footprint, request.Orientation) : null;

    private bool AwaitsReceipt()
    {
        foreach (Entry entry in _entries)
            if (entry.HostSequence != 0) return true;
        return false;
    }

    private void Resolve(int index, in PlayerCommandResultReadModel result)
    {
        if (result.State != PlayerCommandFeedbackState.Rejected)
        {
            RemovePending(index);
            return;
        }
        _rejected++;
        PendingCount--;
        _entries[index] = _entries[index] with { Correlation = default, RejectedFor = RejectedSeconds };
    }

    private void RemovePending(int index)
    {
        _entries.RemoveAt(index);
        PendingCount--;
    }

    private readonly record struct Entry(ulong HostSequence, SimulationSessionId Session,
        PlayerCommandCorrelationId Correlation, Vector3? Position, AxisAlignedBounds? Footprint, float RejectedFor);
}
