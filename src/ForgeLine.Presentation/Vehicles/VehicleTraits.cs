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
        if (unit == UnitIds.MainBattleTank) traits = new(1.05f, .30f, .0075f, .0045f, .075f, .045f, .06f, 1.5f);
        else if (unit == UnitIds.MobileArtillery) traits = new(.90f, .28f, .0080f, .0050f, .075f, .075f, .06f, 1.4f, HasSpade: true);
        else if (unit == UnitIds.InfantryFightingVehicle) traits = new(1.20f, .31f, .0072f, .0048f, .078f, .005f, .06f, 1.45f);
        else if (unit == UnitIds.FlakTank) traits = new(1.20f, .30f, .0075f, .0050f, .075f, .004f, .06f, 1.45f);
        else if (unit == UnitIds.ScoutVehicle) traits = new(1.70f, .34f, .0060f, .0060f, .085f, .006f, .16f, 1.2f);
        else if (unit == UnitIds.CargoTruck || unit == UnitIds.SupplyTruck) traits = new(1.25f, .30f, .0070f, .0065f, .090f, 0, .14f, 1.1f);
        else { traits = default; return false; }
        return true;
    }
}
