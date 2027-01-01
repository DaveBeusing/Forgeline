using System.Numerics;
using ForgeLine.Presentation;
using ForgeLine.World;

namespace ForgeLine.Client;

/// <summary>
/// The camera of the large battle. In 60 seconds it visits every front from close by, rises between two fronts,
/// shows the whole map once and ends where it began.
/// </summary>
internal static class BattleTheatreTour
{
    internal const double Seconds = 60;

    internal static RtsCameraSettings CreateCameraSettings(Vector3 target, AxisAlignedBounds map, RtsReferenceZoom zoom, bool wholeMap)
    {
        RtsCameraSettings settings = RtsVisualReference.CreateCameraSettings(target, zoom).WithOverviewOf(map);
        return wholeMap
            ? settings with
            {
                InitialTarget = (map.Minimum + map.Maximum) / 2, InitialDistance = settings.MaximumDistance,
                InitialPitchRadians = settings.GetPitchAt(settings.MaximumDistance)
            }
            : settings;
    }

    internal static RtsCameraState PoseAt(IReadOnlyList<Vector3> stops, RtsCameraSettings settings, RtsCameraState start, double seconds,
        double round = Seconds)
    {
        ArgumentNullException.ThrowIfNull(stops);
        if (stops.Count == 0) throw new ArgumentException("The camera needs at least one front.", nameof(stops));
        double legs = seconds / round * stops.Count;
        int leg = (int)Math.Floor(legs);
        float share = (float)(legs - leg);
        Vector3 from = stops[leg % stops.Count], to = stops[(leg + 1) % stops.Count];
        float height = (leg + 1) % stops.Count == 0 ? settings.MaximumDistance : RtsVisualReference.StrategicDistance;
        float rise = MathF.Sin(share * MathF.PI);
        float distance = RtsVisualReference.CloseDistance * MathF.Pow(height / RtsVisualReference.CloseDistance, rise * rise);
        return start with
        {
            Target = Vector3.Lerp(from, to, share * share * (3 - 2 * share)), Distance = distance, PitchRadians = settings.GetPitchAt(distance)
        };
    }
}
