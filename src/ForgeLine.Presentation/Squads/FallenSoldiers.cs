using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation.Squads;

/// <summary>Soldiers whom a living squad has lost. They fall where they stood and stay for a while.</summary>
internal sealed class FallenSoldiers
{
    internal const int Maximum = 128;
    internal const double Seconds = 14;
    private const uint FirstIdentity = 0xD900_0000u;
    private const double FallSeconds = 1, SinkSeconds = 2;
    private const float SinkMeters = .5f;
    private readonly List<(RenderInstance Instance, SquadSoldiers Standing, int Soldier, double Since)> _fallen = [];
    private uint _next;

    internal int Count => _fallen.Count;
    internal void Clear() => _fallen.Clear();

    /// <summary>Finds out who of a squad is missing since the last tick. A squad that is seen for the first time has lost nobody.</summary>
    internal void Compare(InstanceDraft squad, SquadSoldiers now, MechanicalPoseHistory history, EntityId entity)
    {
        if (!history.TryGetSoldiersBefore(entity, out SquadSoldiers before, out Vector3 position, out Quaternion rotation)) return;
        for (int i = 0; i < SquadSoldiers.Count; i++)
        {
            if (!before[i].IsPresent || now[i].IsPresent) continue;
            // The same tick can be shown more than once.
            if (_fallen.Exists(known => known.Instance.DebugIdentity == entity.Index && known.Soldier == i && known.Since == history.Seconds)) continue;
            if (_fallen.Count == Maximum) _fallen.RemoveAt(0);
            // Indices are never reused within a session, so interpolation cannot mix two of them.
            var place = new RenderTransform(position, rotation, squad.Transform.Scale);
            _fallen.Add((new(new EntityId(FirstIdentity + _next++ % 0x0100_0000u, 1), place, squad.Mesh, squad.Material, squad.Visibility, entity.Index,
                new(squad.Selectable.Owner, ControllableEntityCategory.None), UnitFeature: squad.UnitFeature), before, i, history.Seconds));
        }
    }

    internal void AddTo(InstanceListBuilder instances, double seconds, Func<Vector3, bool> isVisible)
    {
        _fallen.RemoveAll(fallen => seconds - fallen.Since is < 0 or >= Seconds);
        foreach ((RenderInstance instance, SquadSoldiers standing, int soldier, double since) in _fallen)
        {
            if (!isVisible(instance.Transform.Position)) continue;
            double age = seconds - since;
            var pose = new InfantryAnimationPose(true, InfantryAction.Death, Math.Min(1, age / FallSeconds), false);
            float sunk = (float)Math.Clamp((age - Seconds + SinkSeconds) / SinkSeconds, 0, 1) * SinkMeters;
            instances.Add(instance with
            {
                Transform = instance.Transform with { Position = instance.Transform.Position - new Vector3(0, sunk, 0) },
                MechanicalPose = new MechanicalPose(true, 0, 0, seconds, -1, 0, 0) { Infantry = pose with { Soldiers = SquadMovement.Alone(standing, soldier, pose) } }
            });
        }
    }
}
