using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Direct weapons need a line that neither terrain nor something solid blocks.</summary>
public sealed class TerrainLineOfFirePolicy : ILineOfFirePolicy
{
    private readonly ITerrainQuery _terrain;
    private readonly float _sampleSpacingMeters;
    private readonly float _clearanceMeters;
    private readonly SolidObstacleSet? _solid;
    private readonly EntityRegistry? _entities;

    public TerrainLineOfFirePolicy(
        ITerrainQuery terrain,
        float sampleSpacingMeters = 8.0f,
        float clearanceMeters = 0.35f,
        SolidObstacleSet? solid = null,
        EntityRegistry? entities = null)
    {
        _terrain =
            terrain ??
            throw new ArgumentNullException(nameof(terrain));

        if (!float.IsFinite(sampleSpacingMeters) ||
            sampleSpacingMeters <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleSpacingMeters));
        }

        if (!float.IsFinite(clearanceMeters) ||
            clearanceMeters < 0.0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(clearanceMeters));
        }

        _sampleSpacingMeters = sampleSpacingMeters;
        _clearanceMeters = clearanceMeters;
        _solid = solid;
        _entities = entities;
    }

    /// <summary>Clouds that hide a target from whoever has to steer a missile to it.</summary>
    public SmokeScreenSet? Smoke { get; init; }

    public bool HasLineOfFire(
        EntityId source,
        EntityId target,
        Vector3 sourcePosition,
        Vector3 targetPosition)
    {
        if (!source.IsValid ||
            !target.IsValid)
        {
            return false;
        }

        if (Smoke is not null && _entities?.HasComponent<MissileReport>(source) == true && Smoke.BlocksVisual(sourcePosition, targetPosition))
        {
            return false;
        }

        // Suppressive fire names the shooter as its target and already aims above the ground.
        bool area = source == target;
        return HasLineOfFire(
            sourcePosition,
            targetPosition,
            _entities is null ? 0.0f : InfantryEyes.Lowered(_entities, source),
            _entities is null || area ? 0.0f : InfantryEyes.Lowered(_entities, target),
            area ? 0.0f : SolidObstacleSet.AimHeightMeters);
    }

    /// <param name="sourceLowered">How far the shooter ducks. It only matters at houses, buildings and walls.</param>
    /// <param name="targetLowered">How far the target ducks.</param>
    /// <param name="aimHeightMeters">Height above the target position that the shooter aims at.</param>
    public bool HasLineOfFire(
        Vector3 sourcePosition,
        Vector3 targetPosition,
        float sourceLowered = 0.0f,
        float targetLowered = 0.0f,
        float aimHeightMeters = SolidObstacleSet.AimHeightMeters)
    {
        if (!IsFinite(sourcePosition) ||
            !IsFinite(targetPosition))
        {
            return false;
        }

        // Both ends use the same height, so the line is the same for both sides.
        if (_solid is { IsEmpty: false } &&
            _solid.Blocks(
                sourcePosition + Vector3.UnitY * (SolidObstacleSet.AimHeightMeters - sourceLowered),
                targetPosition + Vector3.UnitY * (aimHeightMeters - targetLowered),
                sourceLowered + targetLowered > 0.0f))
        {
            return false;
        }

        Vector3 delta =
            targetPosition -
            sourcePosition;
        float horizontalDistance =
            MathF.Sqrt(
                delta.X * delta.X +
                delta.Z * delta.Z);

        if (horizontalDistance <=
            _sampleSpacingMeters)
        {
            return true;
        }

        int sampleCount =
            Math.Max(
                1,
                (int)MathF.Ceiling(
                    horizontalDistance /
                    _sampleSpacingMeters));

        for (int sample = 1;
             sample < sampleCount;
             sample++)
        {
            float t =
                (float)sample /
                sampleCount;
            float x =
                sourcePosition.X +
                (targetPosition.X - sourcePosition.X) *
                t;
            float z =
                sourcePosition.Z +
                (targetPosition.Z - sourcePosition.Z) *
                t;

            if (!_terrain.TrySampleHeight(
                    x,
                    z,
                    out float terrainHeight))
            {
                return false;
            }

            float rayHeight =
                sourcePosition.Y +
                (targetPosition.Y - sourcePosition.Y) *
                t;

            if (terrainHeight +
                    _clearanceMeters >=
                rayHeight)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsFinite(
        Vector3 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z);
}
