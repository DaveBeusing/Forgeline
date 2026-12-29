using ForgeLine.Core;

namespace ForgeLine.Presentation;

public sealed class RenderWorld
{
    private PresentationSnapshot? _previous;
    private PresentationSnapshot? _current;
    private readonly RenderSnapshotIndex _index = new();

    internal long IndexRetainedBytes => _index.RetainedBytes;
    /// <summary>Index of the same entity in the previous snapshot, or -1.</summary>
    internal int PreviousIndex(int index) => _index.PreviousIndex(index);
    /// <summary>Index of an entity in the current snapshot, or -1.</summary>
    internal int FindCurrent(EntityId entity) => _index.FindCurrent(entity);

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
            return true;
        }

        _previous = _current;
        _current = latest;
        _index.Rebuild(latest, _previous);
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
        int previousIndex = MovesBetweenTicks(snapshot.GetCore(index)) ? _index.PreviousIndex(index) : -1;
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

    /// <summary>False for effects and other things that stand where the current tick puts them.</summary>
    internal static bool MovesBetweenTicks(in InstanceCore instance) => instance.Features.Details is not { } details || details.Decoration.HasTransformMotion ||
        !(details.Decoration.IsSpecified || details.Vfx.IsSpecified || details.Decal.IsSpecified && details.Decal.Surface == DecalSurface.Ground);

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
