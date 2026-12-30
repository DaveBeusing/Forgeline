using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>Bounded presentation-only world annotations. No gameplay authority.</summary>
public sealed class SelectedUnitOrderOverlay
{
    public const float LineAlpha = 0.22f;
    /// <summary>The way of a few units is drawn at full strength. With more the lines step back, and only the targets stay strong.</summary>
    public const int StrongConnections = 12;
    public const int MaximumLines = 8192;
    public const int MaximumTargets = 1024;
    private readonly HashSet<Vector3> _targets = [];
    private readonly List<Vector3> _orderedTargets = [];
    private readonly HashSet<Vector3> _nextTargets = [];

    public int LastConnectionCount { get; private set; }
    public int LastUniqueTargetCount { get; private set; }

    public void Draw(
        DebugDraw draw,
        RenderWorld world,
        IReadOnlyCollection<EntityId>? currentSelection,
        SimulationSessionId session,
        RtsCamera camera,
        float interpolation,
        int viewportHeight,
        float uiScale,
        TimeSpan presentationTime,
        bool reducedMotion)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(camera);
        LastConnectionCount = LastUniqueTargetCount = 0;
        _targets.Clear();
        _orderedTargets.Clear();
        _nextTargets.Clear();
        draw.Clear();

        var snapshot = world.CurrentSnapshot;
        SelectedUnitOrderSnapshot? orders = snapshot?.SelectedOrders;
        if (orders is null || snapshot?.SessionId != session || !session.IsSpecified || orders.Tick != snapshot.Tick ||
            snapshot.PlayerExperience is not { IsMatchComplete: false } experience || experience.Tick != snapshot.Tick ||
            !orders.MatchesSelection(session, currentSelection) ||
            viewportHeight <= 0)
            return;

        draw.Enabled = true;
        float displayScale = float.IsFinite(uiScale)
            ? Math.Clamp(uiScale, 0.5f, 4.0f) : 1.0f;
        float metersPerPixel = 2.0f * camera.Distance *
            MathF.Tan(camera.Settings.VerticalFieldOfViewRadians * 0.5f) /
            viewportHeight * displayScale;
        if (!float.IsFinite(metersPerPixel) || metersPerPixel <= 0)
            return;

        Vector4 stroke = RtsSelectionVisualStyle.Selected with { W = orders.Orders.Length <= StrongConnections ? 0.85f : LineAlpha };
        foreach (ref readonly SelectedUnitOrderView order in orders.Orders)
        {
            // 1,024 connections plus seven strokes per target fit the existing 8,192-line renderer.
            if (LastConnectionCount == MaximumTargets) break;
            if ((!order.HasTarget || !Finite(order.Target)) && (!order.HasNextTarget || !Finite(order.NextTarget)))
                continue;
            if (!world.TryGetInterpolatedInstance(order.Entity, interpolation, out RenderInstance instance))
                continue;
            if (!OperationsWorldOverlay.IsOwnedVisible(instance, experience.Player)) continue;
            Vector3 start = instance.Transform.Position;
            if (!Finite(start))
                continue;

            if (order.HasTarget && Finite(order.Target) && order.Stage is { } stage && LastConnectionCount < MaximumTargets - 1)
            {
                draw.Line(start, stage, stroke);
                LastConnectionCount++;
                start = stage;
            }
            if (order.HasTarget && Finite(order.Target))
            { draw.Line(start, order.Target, stroke); LastConnectionCount++; }
            if (order.HasNextTarget && Finite(order.NextTarget) && LastConnectionCount < MaximumTargets)
            {
                draw.Line(order.HasTarget && Finite(order.Target) ? order.Target : start,
                    order.NextTarget, RtsSelectionVisualStyle.Queued with { W = stroke.W });
                LastConnectionCount++;
                _nextTargets.Add(order.NextTarget);
            }
            // Several formation members may share one destination. Blend a
            // given pulse once, not once per member.
            if (order.HasTarget && Finite(order.Target) && _targets.Count < MaximumTargets && _targets.Add(order.Target))
            {
                _orderedTargets.Add(order.Target);
                LastUniqueTargetCount++;
            }
        }

        float pulse = reducedMotion ? 0.0f :
            MathF.Sin((float)(presentationTime.TotalSeconds * (MathF.Tau / 1.2)));
        float radius = metersPerPixel * (3.0f + pulse * 0.45f);
        Vector4 dot = RtsSelectionVisualStyle.Selected with { W = reducedMotion ? 0.95f : 0.90f + 0.10f * pulse };
        _orderedTargets.Sort(static (a, b) =>
        {
            int first = a.X.CompareTo(b.X);
            if (first != 0) return first;
            int second = a.Z.CompareTo(b.Z);
            return second != 0 ? second : a.Y.CompareTo(b.Y);
        });
        foreach (Vector3 target in _orderedTargets)
        {
            // Three chords fill a small square, and four strokes point at it like the corners of a selection frame.
            for (int row = -1; row <= 1; row++)
            {
                Vector3 center = target + new Vector3(0, 0, row * radius * 0.5f);
                draw.Line(center - new Vector3(radius * 0.75f, 0, 0), center + new Vector3(radius * 0.75f, 0, 0), dot);
            }
            for (int corner = 0; corner < 4; corner++)
            {
                Vector3 outward = new Vector3((corner & 1) == 0 ? -1 : 1, 0, corner < 2 ? -1 : 1) * radius;
                draw.Line(target + outward * 1.4f, target + outward * 2.4f, dot);
            }
        }
        // An open diamond marks where the way goes on after that.
        foreach (Vector3 next in _nextTargets)
        {
            if (_targets.Contains(next)) continue;
            if (draw.Lines.Length + 4 > MaximumLines) break;
            Vector3 x = new(radius * 2.2f, 0, 0), z = new(0, 0, radius * 2.2f);
            draw.Line(next - x, next - z, RtsSelectionVisualStyle.Queued);
            draw.Line(next - z, next + x, RtsSelectionVisualStyle.Queued);
            draw.Line(next + x, next + z, RtsSelectionVisualStyle.Queued);
            draw.Line(next + z, next - x, RtsSelectionVisualStyle.Queued);
        }
    }

    private static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
