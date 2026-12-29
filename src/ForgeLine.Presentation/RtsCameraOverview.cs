using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Extends the gameplay zoom up to a view of the whole map. Distances from
/// <see cref="CloseRangeDistance"/> to <see cref="StartDistance"/> behave exactly as without it.
/// </summary>
public sealed record RtsCameraOverview
{
    /// <summary>The overview range lies above this distance.</summary>
    public float StartDistance { get; init; } = RtsVisualReference.StrategicDistance;

    /// <summary>Below this distance the view flattens toward <see cref="ClosePitchRadians"/>.</summary>
    public float CloseRangeDistance { get; init; } = RtsVisualReference.CloseDistance;

    /// <summary>Pitch at the minimum distance.</summary>
    public float ClosePitchRadians { get; init; } = -40.0f * MathF.PI / 180.0f;

    /// <summary>Pitch at the maximum distance.</summary>
    public float PitchRadians { get; init; } = -80.0f * MathF.PI / 180.0f;

    /// <summary>Larger wheel steps above the start distance.</summary>
    public float ZoomFactorPerStep { get; init; } = 0.8f;

    /// <summary>
    /// Near plane distance per metre above the start distance. Nothing stands that close to a
    /// high camera, and the depth buffer would otherwise not separate surfaces at this range.
    /// </summary>
    public float NearPlaneShare { get; init; } = 0.1f;

    /// <summary>
    /// Near plane distance per metre up to the start distance. A fixed near plane of a few
    /// decimetres left steps of several centimetres in the depth buffer, so roads flickered.
    /// </summary>
    public float TacticalNearPlaneShare { get; init; } = RtsVisualReference.NearPlaneShare;

    /// <summary>Longest way across the map. The far plane always lies at least this far behind the target.</summary>
    public float MapReach { get; init; }

    /// <summary>
    /// The camera distance that shows the complete map from its centre, for every yaw and for
    /// all screens at least as wide as high.
    /// </summary>
    public float CalculateFittingDistance(AxisAlignedBounds map, float verticalFieldOfViewRadians)
    {
        // Room for the HUD along the screen edges.
        const float ScreenMargin = 1.08f;
        Vector3 size = map.Maximum - map.Minimum;
        float radius = new Vector2(size.X, size.Z).Length() * 0.5f;
        float height = MathF.Max(MathF.Abs(map.Minimum.Y), MathF.Abs(map.Maximum.Y));
        float steepness = MathF.Abs(PitchRadians);
        return ScreenMargin * (radius * MathF.Cos(steepness) + height +
            radius * MathF.Sin(steepness) / MathF.Tan(verticalFieldOfViewRadians * 0.5f));
    }

    public void Validate()
    {
        if (!float.IsFinite(CloseRangeDistance) || CloseRangeDistance <= 0.0f ||
            !float.IsFinite(StartDistance) || StartDistance < CloseRangeDistance)
        {
            throw new ArgumentOutOfRangeException(nameof(StartDistance));
        }

        if (!float.IsFinite(ClosePitchRadians))
        {
            throw new ArgumentOutOfRangeException(nameof(ClosePitchRadians));
        }

        if (!float.IsFinite(PitchRadians))
        {
            throw new ArgumentOutOfRangeException(nameof(PitchRadians));
        }

        if (!float.IsFinite(ZoomFactorPerStep) || ZoomFactorPerStep is <= 0.0f or >= 1.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(ZoomFactorPerStep));
        }

        if (!float.IsFinite(MapReach) || MapReach < 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(MapReach));
        }

        if (!float.IsFinite(NearPlaneShare) || NearPlaneShare is < 0.0f or > 0.25f)
        {
            throw new ArgumentOutOfRangeException(nameof(NearPlaneShare));
        }

        if (!float.IsFinite(TacticalNearPlaneShare) || TacticalNearPlaneShare is < 0.0f or > 0.1f)
        {
            throw new ArgumentOutOfRangeException(nameof(TacticalNearPlaneShare));
        }
    }
}

/// <summary>Fades detail that is too small to read once the camera rises above the tactical range.</summary>
public static class RtsOverviewDetail
{
    private const float FadeStart = 1200.0f;
    private const float SceneryEnd = 3000.0f;
    private const float ShadowEnd = 2400.0f;
    private const float RankFade = 0.2f;
    private const float SymbolFade = 300.0f;
    private const float UnitFade = 500.0f;

    /// <summary>
    /// Share of vegetation and scattered rocks that stays. It falls with the square of the
    /// distance, so the number on screen never exceeds the number at the start of the fade.
    /// </summary>
    public static float SceneryShare(RtsCamera camera) =>
        camera.Settings.Overview is null ? 1.0f : SceneryShare(camera.Distance);

    internal static float SceneryShare(float distance) => FadeShare(distance, FadeStart, SceneryEnd);

    internal static float FadeShare(float distance, float start, float end)
    {
        float ratio = start / MathF.Max(distance, start);
        float last = start / end * (start / end);
        return Math.Clamp((ratio * ratio - last) / (1.0f - last), 0.0f, 1.0f);
    }

    /// <summary>Size of one item from its stable rank in [0, 1): items shrink away one after another.</summary>
    internal static float SceneryScale(float share, double rank) =>
        share >= 1.0f ? 1.0f : share <= 0.0f ? 0.0f :
        (float)Math.Clamp((share * (1.0f + RankFade) - rank) / RankFade, 0.0, 1.0);

    /// <summary>Opacity of the overview symbols, and of the muted terrain behind them.</summary>
    internal static float SymbolStrength(RtsCamera camera) => camera.Settings.Overview is { } overview
        ? Math.Clamp((camera.Distance - overview.StartDistance) / SymbolFade, 0.0f, 1.0f)
        : 0.0f;

    /// <summary>Whether symbols replace the 3D models for pointer input and selection marks.</summary>
    public static bool ShowsSymbols(RtsCamera camera) => SymbolStrength(camera) >= 0.5f;

    /// <summary>Opacity of the unit models. They fade into their symbols once those are complete. Buildings stay as landmarks.</summary>
    internal static float UnitShare(RtsCamera camera) => camera.Settings.Overview is { } overview
        ? 1.0f - Math.Clamp((camera.Distance - overview.StartDistance - SymbolFade) / UnitFade, 0.0f, 1.0f)
        : 1.0f;

    /// <summary>The shadow map covers only a small part of the overview, where its edge would show.</summary>
    internal static float ShadowStrength(float distance)
    {
        float t = Math.Clamp((distance - FadeStart) / (ShadowEnd - FadeStart), 0.0f, 1.0f);
        return 1.0f - t * t * (3.0f - 2.0f * t);
    }
}
