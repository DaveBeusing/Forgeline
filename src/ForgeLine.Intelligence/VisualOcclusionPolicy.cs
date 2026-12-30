using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Intelligence;

public enum VisualTraceResult : byte { Clear, AreaOccluded, TerrainOccluded, BudgetExceeded, Invalid, SmokeOccluded, SolidOccluded }

/// <summary>
/// Visual sensing between units on the ground, and every line to or from a unit in the air. Weapon line of fire has a
/// separate owner. Radar only asks for the terrain, and only about targets in the air.
/// </summary>
public sealed class VisualOcclusionPolicy
{
    private readonly ITerrainQuery _terrain;
    private readonly TacticalAreaSet _areas;
    private readonly SmokeScreenSet? _smoke;
    private readonly SolidObstacleSet? _solid;
    public VisualOcclusionPolicy(ITerrainQuery terrain, TacticalAreaSet areas, SmokeScreenSet? smoke = null,
        SolidObstacleSet? solid = null)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _areas = areas ?? throw new ArgumentNullException(nameof(areas));
        _smoke = smoke;
        _solid = solid;
    }
    public const int MaximumTerrainSamples = 64;
    public const float SampleSpacingMeters = 8;

    /// <param name="sourceLowered">How far the observer ducks. It only matters at houses, buildings and walls.</param>
    /// <param name="targetLowered">How far the observed unit ducks.</param>
    public VisualTraceResult Evaluate(Vector3 source, Vector3 target, float sourceLowered = 0, float targetLowered = 0)
    {
        if (!Finite(source) || !Finite(target)) return VisualTraceResult.Invalid;
        if (_areas.BlocksVisual(source, target)) return VisualTraceResult.AreaOccluded;
        if (_smoke is not null && _smoke.BlocksVisual(source, target)) return VisualTraceResult.SmokeOccluded;
        Vector3 start = source + Vector3.UnitY * 2, end = target + Vector3.UnitY * 1.5f;
        if (_solid is not null && _solid.Blocks(start - Vector3.UnitY * sourceLowered, end - Vector3.UnitY * targetLowered,
            sourceLowered + targetLowered > 0)) return VisualTraceResult.SolidOccluded;
        Vector3 delta = end - start;
        float distance = MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        double steps = Math.Ceiling(distance / SampleSpacingMeters);
        if (steps > MaximumTerrainSamples + 1) return VisualTraceResult.BudgetExceeded;
        int count = Math.Max(1, (int)steps);
        for (int index = 1; index < count; index++)
        {
            Vector3 point = Vector3.Lerp(start, end, index / (float)count);
            if (!_terrain.TrySampleHeight(point.X, point.Z, out float height)) return VisualTraceResult.Invalid;
            if (height + .1f >= point.Y) return VisualTraceResult.TerrainOccluded;
        }
        return VisualTraceResult.Clear;
    }

    /// <summary>Woods end here above the ground. Lines higher up pass over them.</summary>
    public const float CanopyMeters = 22;
    /// <summary>Smoke ends here above the ground.</summary>
    public const float SmokeTopMeters = 16;

    /// <summary>
    /// A line with at least one end in the air. Woods and smoke only block it where it runs through them, not where it
    /// passes above. Houses and buildings have their real height anyway. Long lines keep the same number of samples and spread them wider.
    /// </summary>
    public VisualTraceResult EvaluateInAir(Vector3 source, Vector3 target, float sourceLowered = 0, float targetLowered = 0)
    {
        if (!Finite(source) || !Finite(target)) return VisualTraceResult.Invalid;
        bool woods = _areas.BlocksVisual(source, target);
        bool smoke = _smoke is not null && _smoke.BlocksVisual(source, target);
        Vector3 start = source + Vector3.UnitY * 2, end = target + Vector3.UnitY * 1.5f;
        if (_solid is not null && _solid.Blocks(start - Vector3.UnitY * sourceLowered, end - Vector3.UnitY * targetLowered,
            sourceLowered + targetLowered > 0)) return VisualTraceResult.SolidOccluded;
        int count = LineSteps(start, end);
        for (int index = 0; index <= count; index++)
        {
            Vector3 point = Vector3.Lerp(start, end, index / (float)count);
            if (!_terrain.TrySampleHeight(point.X, point.Z, out float height)) return VisualTraceResult.Invalid;
            float above = point.Y - height;
            if (above <= .1f && index > 0 && index < count) return VisualTraceResult.TerrainOccluded;
            if (woods && above < CanopyMeters && _areas.VisualScreenAt(point).Length > 0) return VisualTraceResult.AreaOccluded;
            if (smoke && above < SmokeTopMeters && _smoke!.Contains(point)) return VisualTraceResult.SmokeOccluded;
        }
        return VisualTraceResult.Clear;
    }

    /// <summary>Whether only the terrain leaves the line free. Radar passes through woods and smoke.</summary>
    public bool IsTerrainClear(Vector3 start, Vector3 end)
    {
        if (!Finite(start) || !Finite(end)) return false;
        int count = LineSteps(start, end);
        for (int index = 1; index < count; index++)
        {
            Vector3 point = Vector3.Lerp(start, end, index / (float)count);
            if (!_terrain.TrySampleHeight(point.X, point.Z, out float height) || height >= point.Y) return false;
        }
        return true;
    }

    /// <summary>Zero outside the map.</summary>
    public float HeightAboveGround(Vector3 position) =>
        _terrain.TrySampleHeight(position.X, position.Z, out float height) ? position.Y - height : 0;

    private static int LineSteps(Vector3 start, Vector3 end)
    {
        float x = end.X - start.X, z = end.Z - start.Z;
        return Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(x * x + z * z) / SampleSpacingMeters), 1, MaximumTerrainSamples);
    }

    private static bool Finite(Vector3 position) =>
        float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z);
}
