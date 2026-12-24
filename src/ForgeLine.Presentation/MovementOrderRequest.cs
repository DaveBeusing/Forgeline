using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public sealed class MovementOrderRequest
{
    private readonly EntityId[] _entities;

    public MovementOrderRequest(
        ReadOnlySpan<EntityId> entities,
        Vector3 worldTarget,
        bool append = false, bool patrol = false,
        MoveShape? shape = null)
    {
        if (entities.IsEmpty)
        {
            throw new ArgumentException(
                "A movement order request requires selected entities.",
                nameof(entities));
        }

        if (!float.IsFinite(worldTarget.X) ||
            !float.IsFinite(worldTarget.Y) ||
            !float.IsFinite(worldTarget.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(worldTarget));
        }

        _entities = entities.ToArray();
        Array.Sort(_entities);
        WorldTarget = worldTarget;
        Append = append; Patrol = patrol;
        // A patrol runs forever between its points, so it has no final place.
        Shape = patrol ? null : shape;
    }

    public ReadOnlySpan<EntityId> Entities => _entities;

    public Vector3 WorldTarget { get; }
    public bool Append { get; }
    public bool Patrol { get; }
    public MoveShape? Shape { get; }
}
