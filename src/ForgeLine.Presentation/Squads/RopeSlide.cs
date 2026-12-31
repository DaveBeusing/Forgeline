using System.Numerics;

namespace ForgeLine.Presentation.Squads;

/// <summary>
/// A squad on its way down from a hovering helicopter. The simulation puts the squad on the ground at once, and this shows
/// how its soldiers get there: one after the other, on a rope at each side.
/// </summary>
/// <param name="Middle">Below the helicopter, on the ground plan.</param>
/// <param name="Yaw">Where the helicopter looks.</param>
/// <param name="Meters">From the ground to the doors.</param>
/// <param name="Seconds">Since the squad has left the helicopter.</param>
internal readonly record struct RopeSlide(Vector2 Middle, float Yaw, float Meters, float Seconds)
{
    /// <summary>From the middle of the helicopter to each rope, to the side and ahead.</summary>
    internal const float SideMeters = 1.55f, AheadMeters = .7f;
    /// <summary>The ropes hang from here, seen from the middle of the model.</summary>
    internal const float DoorMeters = .35f;
    private const float Speed = 8, Interval = .55f;
    internal const float LongestSeconds = 8;

    /// <summary>How high the soldier still is, or nothing once he stands on the ground. Before his turn he is at the door.</summary>
    internal float? HeightOf(int soldier)
    {
        float height = Meters - MathF.Max(0, Seconds - soldier * Interval) * Speed;
        return height > 0 ? height : null;
    }

    internal Vector2 PlaceOf(int soldier) => Place(Middle, Yaw, soldier % 2 == 0);

    private static Vector2 Place(Vector2 middle, float yaw, bool left) => middle + SquadMovement.Turned(new(left ? SideMeters : -SideMeters, AheadMeters), yaw);
}
