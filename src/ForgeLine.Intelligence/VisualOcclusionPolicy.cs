using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Intelligence;

public enum VisualTraceResult : byte { Clear, AreaOccluded, TerrainOccluded, BudgetExceeded, Invalid, SmokeOccluded, SolidOccluded }

/// <summary>Ground visual sensing only. Weapon line of fire and radar detection have separate owners.</summary>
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
    private static bool Finite(Vector3 position) =>
        float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z);
}
