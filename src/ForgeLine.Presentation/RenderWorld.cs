using ForgeLine.Presentation.RenderContracts;
using ForgeLine.Core;

namespace ForgeLine.Presentation;

public sealed class RenderWorld
{
    private PresentationSnapshot? _previous;
    private PresentationSnapshot? _current;
    private readonly RenderSnapshotIndex _index = new(false);
    private readonly IInstanceVisibilityIndex _visibility;

    public RenderWorld() : this(new InstanceVisibilityIndex()) { }
    internal RenderWorld(IInstanceVisibilityIndex visibility)
    {
        _visibility = visibility ?? throw new ArgumentNullException(nameof(visibility));
    }
    internal bool ClusterVisible(int firstIndex, in ViewFrustum frustum) => _visibility.IsVisible(firstIndex, frustum);
    internal long IndexRetainedBytes => _index.RetainedBytes + _visibility.RetainedBytes;

    public PresentationSnapshot? CurrentSnapshot => _current;

    public PresentationSnapshot? PreviousSnapshot => _previous;

    public int InstanceCount => _current?.InstanceCount ?? 0;

    /// <summary>Shows a snapshot of things that never move: nothing is matched with the snapshot before.</summary>
    internal void Replace(PresentationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _previous = null;
        _current = snapshot;
        _index.Rebuild(snapshot, null);
        _visibility.Rebuild(snapshot, null, _index);
    }

    public bool Update(PresentationSnapshotBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        if (!buffer.TryReadLatest(out PresentationSnapshot latest))
        {
            return false;
        }

        if (ReferenceEquals(_current, latest))
        {
            return false;
        }

        if (_current is not null &&
            latest.SessionId == _current.SessionId &&
            latest.Tick < _current.Tick)
        {
            return false;
        }

        if (_current is not null &&
            latest.SessionId != _current.SessionId)
        {
            _previous = null;
            _current = latest;
            _index.Rebuild(latest, _previous);
            _visibility.Rebuild(latest, _previous, _index);
            return true;
        }

        _previous = _current;
        _current = latest;
        _index.Rebuild(latest, _previous);
        _visibility.Rebuild(latest, _previous, _index);
        return true;
    }

    public RenderInstance GetInterpolatedInstance(
        int index,
        float alpha)
    {
        PresentationSnapshot current = _current ??
            throw new InvalidOperationException(
                "No presentation snapshot has been received.");

        if ((uint)index >= (uint)current.InstanceCount)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        Interpolate(current, index, alpha, out RenderInstance instance);
        return instance;
    }

    /// <summary>Writes straight to the destination. An instance is large, so every avoided copy counts.</summary>
    internal void GetInterpolatedInstance(int index, float alpha, out RenderInstance instance) =>
        Interpolate(_current!, index, alpha, out instance);

    private void Interpolate(PresentationSnapshot snapshot, int index, float alpha, out RenderInstance instance)
    {
        RenderInstance current = snapshot.GetInstance(index);
        int previousIndex = current.Decoration.IsSpecified || current.VfxFeature.IsSpecified ||
            current.DecalFeature.IsSpecified && current.DecalFeature.Surface == DecalSurface.Ground ? -1 : _index.PreviousIndex(index);
        if (_previous is null || previousIndex < 0) { instance = current; return; }

        ref readonly InstanceCore previous = ref _previous.GetCore(previousIndex);
        InstanceMotion? before = previous.Motion;
        instance = current with
        {
            Transform = RenderTransform.Interpolate(previous.Transform, current.Transform, alpha),
            MechanicalPose = MechanicalPose.Interpolate(before?.PoseAt(_previous.Instances.ClockSeconds) ?? default, current.MechanicalPose, alpha),
            UnitFeature = current.UnitFeature with { AimYawRadians = InterpolateYaw(before?.UnitAim ?? 0, current.UnitFeature.AimYawRadians, alpha) },
            BuildingFeature = current.BuildingFeature with { AimYawRadians = InterpolateYaw(before?.BuildingAim ?? 0, current.BuildingFeature.AimYawRadians, alpha) }
        };
    }

    public bool TryGetInterpolatedInstance(
        EntityId entity,
        float alpha,
        out RenderInstance instance)
    {
        int index = _index.FindCurrent(entity);
        if (_current is null || index < 0) { instance = default; return false; }
        instance = GetInterpolatedInstance(index, alpha);
        return true;
    }

    private static float InterpolateYaw(float previous, float current, float alpha) =>
        previous + MathF.IEEERemainder(current - previous, MathF.Tau) * (float.IsFinite(alpha) ? Math.Clamp(alpha, 0, 1) : 1);

}
