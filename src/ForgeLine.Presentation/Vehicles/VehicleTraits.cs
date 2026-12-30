using ForgeLine.Game;

namespace ForgeLine.Presentation.Vehicles;

/// <summary>How heavy a vehicle looks. None of this reaches the simulation.</summary>
/// <param name="Frequency">Swings of the hull per second when nothing holds it.</param>
/// <param name="Damping">1 stops without swinging back. Smaller values rock longer.</param>
/// <param name="Dive">Radians per m/s² by which the bow drops when braking.</param>
/// <param name="Sway">Radians per m/s² by which the hull leans out of a turn.</param>
/// <param name="Most">The largest lean, in radians, that driving alone can cause.</param>
/// <param name="Recoil">Radians by which a shot rocks the hull at its peak.</param>
/// <param name="WheelPlay">Metres that a wheel can leave the ground board. Wheels inside a track have little room.</param>
/// <param name="Lift">Metres between the ground and the middle of the instance. The simulation keeps this distance.</param>
internal readonly record struct VehicleTraits(float Frequency, float Damping, float Dive, float Sway, float Most, float Recoil, float WheelPlay, float Lift, bool HasSpade = false)
{
    internal static bool TryGet(UnitId unit, out VehicleTraits traits)
    {
        VehicleTraits? known = UnitPresentationCatalog.TryGet(unit, out UnitPresentationDefinition? definition) ? definition.Vehicle : null;
        traits = known.GetValueOrDefault();
        return known.HasValue;
    }
}
