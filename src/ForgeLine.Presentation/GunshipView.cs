using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Simulation;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>The selected gunships, counted by their settings.</summary>
public readonly record struct GunshipSelection(int All, int Crew, int Missiles, int Rockets, int Gun, int Hover, int Run)
{
    internal GunshipSelection With(in Gunship gunship) => new(All + 1,
        Crew + (gunship.Weapon == GunshipWeapon.Crew ? 1 : 0), Missiles + (gunship.Weapon == GunshipWeapon.Missiles ? 1 : 0),
        Rockets + (gunship.Weapon == GunshipWeapon.Rockets ? 1 : 0), Gun + (gunship.Weapon == GunshipWeapon.Gun ? 1 : 0),
        Hover + (gunship.Attack == GunshipAttack.Hover ? 1 : 0), Run + (gunship.Attack == GunshipAttack.Run ? 1 : 0));

    /// <summary>How many a setting would change. The settings have the order of the ring: four for the weapon, two for the attack.</summary>
    public int NotSetTo(int setting) => All - setting switch { 0 => Crew, 1 => Missiles, 2 => Rockets, 3 => Gun, 4 => Hover, 5 => Run, _ => All };
}

public static class GunshipText
{
    /// <summary>What a selected gunship does on its own and what it has left, or nothing for other units.</summary>
    internal static string StatusOf(EntityRegistry entities, EntityId unit)
    {
        if (!entities.TryGetComponent(unit, out Gunship gunship)) return string.Empty;
        string step = gunship.Step switch
        {
            GunshipStep.Risen => "RISES FOR THE SHOT",
            GunshipStep.Covered => "BEHIND COVER",
            GunshipStep.Run or GunshipStep.Passed => "FLIES A RUN",
            GunshipStep.Avoiding => "LEAVES AIR DEFENCE",
            GunshipStep.Waiting => "AIR DEFENCE IN THE WAY",
            _ => string.Empty
        };
        string rounds = string.Create(CultureInfo.InvariantCulture, $"{gunship.Missiles} MISSILES / {gunship.Rockets} ROCKETS / {gunship.Rounds} ROUNDS");
        return step.Length == 0 ? rounds : $"{step} / {rounds}";
    }
}

internal static class GunshipView
{
    /// <summary>Where a missile or a rocket leaves the wing, from the middle of the helicopter. The sides take turns.</summary>
    public static Vector3 WingMuzzle(WeaponId weapon, SimulationTick tick)
    {
        bool missile = weapon == DirectorateContent.WeaponIds.AirMissile;
        float side = tick.Value / (missile ? 40UL : 5UL) % 2 == 0 ? 1 : -1;
        return missile ? new(side * 2.26f, -1.1f, 1.2f) : new(side * 1.62f, -1.06f, 1.35f);
    }
}
