using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Presentation.Vehicles;

namespace ForgeLine.Presentation;

/// <summary>The one place that describes how each unit looks, sounds and is named. docs/AddingUnits.md explains every line.</summary>
public static partial class UnitPresentationCatalog
{
    private static Dictionary<UnitId, UnitPresentationDefinition> CreateDefinitions() =>
        Describe().ToDictionary(static item => item.Unit);

    private static IEnumerable<UnitPresentationDefinition> Describe()
    {
        yield return Squad(UnitIds.RifleSquad, "rifle_squad", RtsUiIcon.UnitInfantry, "RIFLE") with { Symbol = RtsUiIcon.SymbolInfantry };
        yield return Squad(UnitIds.CombatEngineer, "combat_engineer", RtsUiIcon.UnitRepair, "ENGI") with { Symbol = RtsUiIcon.SymbolEngineer };
        yield return Squad(UnitIds.MachineGunTeam, "machine_gun_team", RtsUiIcon.UnitMachineGun, "MG") with { Symbol = RtsUiIcon.SymbolMachineGun, CrewWeapon = CrewWeapon.MachineGun };
        yield return Squad(UnitIds.AntiTankTeam, "anti_tank_team", RtsUiIcon.UnitAntiTank, "AT") with { Symbol = RtsUiIcon.SymbolAntiTank, CrewWeapon = CrewWeapon.GuidedMissile };
        yield return Squad(UnitIds.MortarTeam, "mortar_team", RtsUiIcon.UnitMortar, "MORTAR") with { Symbol = RtsUiIcon.SymbolMortar, CrewWeapon = CrewWeapon.Mortar };
        yield return Squad(UnitIds.FieldMedic, "field_medic", RtsUiIcon.UnitMedic, "MEDIC") with { Symbol = RtsUiIcon.SymbolMedic };
        yield return Squad(UnitIds.ReconTeam, "recon_team", RtsUiIcon.UnitObserver, "RECON") with { Symbol = RtsUiIcon.SymbolObserver };
        yield return Squad(UnitIds.MarksmanTeam, "marksman_team", RtsUiIcon.UnitMarksman, "SNIPER") with { Symbol = RtsUiIcon.SymbolMarksman };
        yield return Squad(UnitIds.AssaultSquad, "assault_squad", RtsUiIcon.UnitAssault, "STORM") with { Symbol = RtsUiIcon.SymbolAssault };
        yield return Squad(UnitIds.DroneTeam, "drone_team", RtsUiIcon.UnitStrikeDrone, "DRONES") with { Symbol = RtsUiIcon.SymbolDroneTeam, CrewWeapon = CrewWeapon.AttackDrones };
        yield return Squad(UnitIds.AirDefenceTeam, "air_defence_team", RtsUiIcon.UnitAirDefenceTeam, "MANPAD") with { Symbol = RtsUiIcon.SymbolAirDefenceTeam, CrewWeapon = CrewWeapon.SeekingMissile };
        yield return Vehicle(UnitIds.ScoutVehicle, "scout_vehicle", new Vector4(0.30f, 0.34f, 0.29f, 1.0f), 120, 340,
            ["weapon_muzzle", "sensor_origin"], turretPivot: new Vector3(0.0f, 0.2f, 0.22f))
            with
            {
                Icon = RtsUiIcon.UnitReconnaissance, Symbol = RtsUiIcon.SymbolReconnaissance, ShortName = "SCOUT", Group = UnitGroup.LightVehicle,
                ReadabilityScale = new Vector3(1.15f, 1.35f, 1.15f),
                IdleSound = WorldAudioCue.VehiclesScoutIdleLoop, MoveSound = WorldAudioCue.VehiclesScoutMoveLoop,
                Vehicle = new(1.70f, .34f, .0060f, .0060f, .085f, .006f, .16f, 1.2f)
            };
        yield return Vehicle(UnitIds.PatrolVehicle, "patrol_vehicle", new Vector4(0.31f, 0.34f, 0.28f, 1.0f), 110, 320,
            ["turret_pivot", "gun_pivot", "weapon_muzzle", "ramp"], turretPivot: new Vector3(0.0f, 0.4f, -0.01087f))
            with
            {
                Icon = RtsUiIcon.UnitPatrol, Symbol = RtsUiIcon.SymbolPatrolVehicle, ShortName = "PATROL", Group = UnitGroup.LightVehicle,
                ReadabilityScale = new Vector3(1.20f, 1.35f, 1.20f),
                IdleSound = WorldAudioCue.VehiclesScoutIdleLoop, MoveSound = WorldAudioCue.VehiclesScoutMoveLoop,
                Vehicle = new(1.90f, .32f, .0068f, .0070f, .095f, .004f, .18f, 1.0f)
            };
        yield return Vehicle(UnitIds.ArmouredCarrier, "armoured_carrier", new Vector4(0.30f, 0.33f, 0.27f, 1.0f), 130, 360,
            ["turret_pivot", "gun_pivot", "weapon_muzzle", "ramp"], turretPivot: new Vector3(0.0f, 0.33704f, 0.02027f))
            with
            {
                Icon = RtsUiIcon.UnitArmouredCarrier, Symbol = RtsUiIcon.SymbolTroopCarrier, ShortName = "APC", Group = UnitGroup.Transport,
                ReadabilityScale = new Vector3(1.12f, 1.15f, 1.15f),
                IdleSound = WorldAudioCue.VehiclesTruckIdleLoop, MoveSound = WorldAudioCue.VehiclesTruckMoveLoop,
                Vehicle = new(1.30f, .30f, .0065f, .0060f, .085f, .005f, .13f, 1.2f)
            };
        yield return Vehicle(UnitIds.MissileCarrier, "missile_carrier", new Vector4(0.30f, 0.34f, 0.28f, 1.0f), 120, 340,
            ["turret_pivot", "gun_pivot", "weapon_muzzle"], turretPivot: new Vector3(0.0f, 0.25455f, -0.18519f))
            with
            {
                Icon = RtsUiIcon.UnitMissileCarrier, Symbol = RtsUiIcon.SymbolMissileCarrier, ShortName = "ATGM", Group = UnitGroup.LightVehicle,
                ReadabilityScale = new Vector3(1.18f, 1.25f, 1.18f),
                IdleSound = WorldAudioCue.VehiclesScoutIdleLoop, MoveSound = WorldAudioCue.VehiclesScoutMoveLoop,
                Vehicle = new(1.60f, .32f, .0065f, .0065f, .090f, .010f, .16f, 1.1f)
            };
        yield return Vehicle(UnitIds.MainBattleTank, "main_battle_tank", new Vector4(0.27f, 0.30f, 0.26f, 1.0f), 140, 380,
            ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor"], turretPivot: new Vector3(0.0f, 0.10f, 0.02f))
            with
            {
                Icon = RtsUiIcon.UnitArmor, Symbol = RtsUiIcon.SymbolArmor, ShortName = "MBT", Group = UnitGroup.Tank,
                ReadabilityScale = new Vector3(1.15f, 1.20f, 1.35f),
                IdleSound = WorldAudioCue.VehiclesTankIdleLoop, MoveSound = WorldAudioCue.VehiclesTankMoveLoop,
                IsTracked = true, Vehicle = new(1.05f, .30f, .0075f, .0045f, .075f, .045f, .06f, 1.5f)
            };
        yield return Vehicle(UnitIds.AssaultTank, "assault_tank", new Vector4(0.26f, 0.29f, 0.25f, 1.0f), 160, 420,
            ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor"], turretPivot: new Vector3(0.0f, 0.11765f, -0.05f))
            with
            {
                Icon = RtsUiIcon.UnitAssaultTank, Symbol = RtsUiIcon.SymbolHeavyArmor, ShortName = "HVY", Group = UnitGroup.Tank,
                ReadabilityScale = new Vector3(1.10f, 1.15f, 1.25f),
                IdleSound = WorldAudioCue.VehiclesTankIdleLoop, MoveSound = WorldAudioCue.VehiclesTankMoveLoop,
                SecondMuzzle = new Vector3(.55f, 1.36f, .87f),
                IsTracked = true, Vehicle = new(.85f, .28f, .0055f, .0035f, .060f, .050f, .06f, 1.7f)
            };
        yield return Vehicle(UnitIds.LightTank, "light_tank", new Vector4(0.28f, 0.31f, 0.26f, 1.0f), 130, 360,
            ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor"], turretPivot: new Vector3(0.0f, 0.08f, -0.02586f))
            with
            {
                Icon = RtsUiIcon.UnitLightTank, Symbol = RtsUiIcon.SymbolLightArmor, ShortName = "LT", Group = UnitGroup.Tank,
                ReadabilityScale = new Vector3(1.15f, 1.20f, 1.30f),
                IdleSound = WorldAudioCue.VehiclesTankIdleLoop, MoveSound = WorldAudioCue.VehiclesTankMoveLoop,
                IsTracked = true, Vehicle = new(1.35f, .31f, .0072f, .0055f, .080f, .030f, .06f, 1.35f)
            };
        yield return Vehicle(UnitIds.MobileArtillery, "self_propelled_artillery", new Vector4(0.29f, 0.31f, 0.27f, 1.0f), 140, 380,
            ["gun_pivot", "weapon_muzzle", "recoil_anchor"], turretPivot: new Vector3(0.0f, 0.24f, -0.04f))
            with
            {
                Icon = RtsUiIcon.UnitArtillery, Symbol = RtsUiIcon.SymbolArtillery, ShortName = "ART", Group = UnitGroup.Tank,
                ReadabilityScale = new Vector3(1.15f, 1.20f, 1.45f),
                IdleSound = WorldAudioCue.VehiclesTankIdleLoop, MoveSound = WorldAudioCue.VehiclesTankMoveLoop,
                IsTracked = true, Vehicle = new(.90f, .28f, .0080f, .0050f, .075f, .075f, .06f, 1.4f, HasSpade: true)
            };
        yield return Vehicle(UnitIds.InfantryFightingVehicle, "infantry_fighting_vehicle", new Vector4(0.29f, 0.32f, 0.27f, 1.0f), 140, 380,
            ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor", "ramp"], turretPivot: new Vector3(0.0f, 0.19655f, 0.01471f))
            with
            {
                Icon = RtsUiIcon.UnitInfantryVehicle, Symbol = RtsUiIcon.SymbolInfantryCarrier, ShortName = "IFV", Group = UnitGroup.Transport,
                ReadabilityScale = new Vector3(1.15f, 1.20f, 1.25f),
                IdleSound = WorldAudioCue.VehiclesTankIdleLoop, MoveSound = WorldAudioCue.VehiclesTankMoveLoop,
                IsTracked = true, Vehicle = new(1.20f, .31f, .0072f, .0048f, .078f, .005f, .06f, 1.45f)
            };
        yield return Vehicle(UnitIds.FlakTank, "flak_tank", new Vector4(0.29f, 0.32f, 0.27f, 1.0f), 140, 380,
            ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor", "sensor_origin"], turretPivot: new Vector3(0.0f, 0.0125f, 0.0f))
            with
            {
                Icon = RtsUiIcon.UnitAirDefence, Symbol = RtsUiIcon.SymbolAirDefence, ShortName = "FLAK", Group = UnitGroup.AirDefence,
                ReadabilityScale = new Vector3(1.15f, 1.35f, 1.30f),
                IdleSound = WorldAudioCue.VehiclesTankIdleLoop, MoveSound = WorldAudioCue.VehiclesTankMoveLoop,
                IsTracked = true, Vehicle = new(1.20f, .30f, .0075f, .0050f, .075f, .004f, .06f, 1.45f),
                HighestGunRadians = MechanicalTransforms.MostFlakElevation
            };
        yield return Vehicle(UnitIds.AirDefenceLauncher, "air_defence_launcher", new Vector4(0.29f, 0.32f, 0.27f, 1.0f), 150, 400,
            ["turret_pivot", "gun_pivot", "weapon_muzzle", "sensor_origin"], turretPivot: new Vector3(0.0f, -0.0037f, -0.2973f))
            with
            {
                Icon = RtsUiIcon.UnitAirDefenceLauncher, Symbol = RtsUiIcon.SymbolAirDefenceLauncher, ShortName = "SAM", Group = UnitGroup.AirDefence,
                ReadabilityScale = new Vector3(1.15f, 1.20f, 1.20f),
                IdleSound = WorldAudioCue.VehiclesTruckIdleLoop, MoveSound = WorldAudioCue.VehiclesTruckMoveLoop,
                Vehicle = new(1.35f, .30f, .0060f, .0060f, .085f, .010f, .16f, 1.1f),
                HighestGunRadians = MechanicalTransforms.MostFlakElevation
            };
        yield return Vehicle(UnitIds.ReconDrone, "recon_drone", new Vector4(0.30f, 0.33f, 0.29f, 1.0f), 90, 240,
            ["sensor_origin"])
            with
            {
                Icon = RtsUiIcon.UnitDrone, Symbol = RtsUiIcon.SymbolDrone, ShortName = "DRONE", Group = UnitGroup.Drone,
                ReadabilityScale = new Vector3(2.0f, 3.0f, 2.0f),
                IdleSound = WorldAudioCue.VehiclesDroneLoop, MoveSound = WorldAudioCue.VehiclesDroneLoop,
                Aircraft = new(1.6f, .55f, .75f, .16f, .38f, .12f, .4f, .1f, .35f)
            };
        yield return Vehicle(UnitIds.AttackDrone, "attack_drone", new Vector4(0.30f, 0.33f, 0.29f, 1.0f), 90, 240,
            ["sensor_origin"])
            with
            {
                Icon = RtsUiIcon.UnitStrikeDrone, Symbol = RtsUiIcon.SymbolAttackDrone, ShortName = "STRIKE", Group = UnitGroup.Drone,
                ReadabilityScale = new Vector3(2.2f, 3.0f, 2.2f),
                IdleSound = WorldAudioCue.VehiclesDroneLoop, MoveSound = WorldAudioCue.VehiclesDroneLoop
            };
        yield return Vehicle(UnitIds.JammingVehicle, "jamming_vehicle", new Vector4(0.30f, 0.34f, 0.29f, 1.0f), 120, 340,
            ["sensor_origin"])
            with
            {
                Icon = RtsUiIcon.UnitJammer, Symbol = RtsUiIcon.SymbolJamming, ShortName = "JAMMER", Group = UnitGroup.LightVehicle,
                ReadabilityScale = new Vector3(1.15f, 1.25f, 1.15f),
                IdleSound = WorldAudioCue.VehiclesTruckIdleLoop, MoveSound = WorldAudioCue.VehiclesScoutMoveLoop,
                Vehicle = new(1.45f, .32f, .0065f, .0065f, .088f, 0, .16f, 1.15f)
            };
        yield return Vehicle(UnitIds.TransportHelicopter, "transport_helicopter", new Vector4(0.31f, 0.33f, 0.24f, 1.0f), 260, 700,
            ["sensor_origin", "weapon_muzzle"])
            with
            {
                Icon = RtsUiIcon.UnitTransportHelicopter, Symbol = RtsUiIcon.SymbolTransportHelicopter, ShortName = "LIFT", Group = UnitGroup.Helicopter,
                ReadabilityScale = new Vector3(1.05f, 1.1f, 1.05f),
                IdleSound = WorldAudioCue.VehiclesRotorIdleLoop, MoveSound = WorldAudioCue.VehiclesRotorLoop,
                Aircraft = new(.42f, .62f, .55f, .085f, .36f, .38f, 2.4f, 1.75f, 7.0f) { Discs = [new(new(0, 1.62f, 1), 7), new(new(.34f, 1.32f, -7.55f), .94f, Sideways: true)] }
            };
        yield return Vehicle(UnitIds.Gunship, "gunship", new Vector4(0.30f, 0.31f, 0.23f, 1.0f), 260, 700,
            ["sensor_origin", "weapon_muzzle"])
            with
            {
                Icon = RtsUiIcon.UnitGunship, Symbol = RtsUiIcon.SymbolGunship, ShortName = "GUNSHP", Group = UnitGroup.Helicopter,
                ReadabilityScale = new Vector3(1.05f, 1.1f, 1.05f),
                IdleSound = WorldAudioCue.VehiclesRotorIdleLoop, MoveSound = WorldAudioCue.VehiclesRotorLoop,
                Aircraft = new(.46f, .72f, .7f, .08f, .36f, .34f, 2.1f, 1.55f, 6.2f) { Discs = [new(new(0, 1.46f, .8f), 6.2f), new(new(.32f, 1.25f, -7), .78f, Sideways: true)] }
            };
        yield return Vehicle(UnitIds.GroundAttackAircraft, "ground_attack_aircraft", new Vector4(0.31f, 0.33f, 0.25f, 1.0f), 300, 800,
            ["sensor_origin", "weapon_muzzle"])
            with
            {
                Icon = RtsUiIcon.UnitGroundAttackAircraft, Symbol = RtsUiIcon.SymbolGroundAttackAircraft, ShortName = "STRKFTR", Group = UnitGroup.Aircraft,
                ReadabilityScale = new Vector3(1.0f, 1.05f, 1.0f),
                IdleSound = WorldAudioCue.VehiclesJetIdleLoop, MoveSound = WorldAudioCue.VehiclesJetLoop,
                Aircraft = new(.55f, .9f, .85f, 0, 1.0f, 0, 2.2f, 0, 0) { HasWings = true }
            };
        yield return Vehicle(UnitIds.Fighter, "fighter", new Vector4(0.27f, 0.31f, 0.30f, 1.0f), 300, 800,
            ["sensor_origin", "weapon_muzzle"])
            with
            {
                Icon = RtsUiIcon.UnitFighter, Symbol = RtsUiIcon.SymbolFighter, ShortName = "FIGHTR", Group = UnitGroup.Aircraft,
                ReadabilityScale = new Vector3(1.0f, 1.05f, 1.0f),
                IdleSound = WorldAudioCue.VehiclesJetIdleLoop, MoveSound = WorldAudioCue.VehiclesJetLoop,
                Aircraft = new(.75f, .9f, 1.0f, 0, 1.25f, 0, 2.2f, 0, 0) { HasWings = true }
            };
        yield return Vehicle(UnitIds.CargoTruck, "cargo_truck", new Vector4(0.33f, 0.35f, 0.30f, 1.0f), 130, 360,
            ["cargo_load"])
            with
            {
                Icon = RtsUiIcon.UnitLogistics, Symbol = RtsUiIcon.SymbolCargo, ShortName = "CARGO", Group = UnitGroup.Transport,
                ReadabilityScale = new Vector3(1.10f, 1.10f, 1.12f),
                IdleSound = WorldAudioCue.VehiclesTruckIdleLoop, MoveSound = WorldAudioCue.VehiclesTruckMoveLoop,
                Vehicle = new(1.25f, .30f, .0070f, .0065f, .090f, 0, .14f, 1.1f)
            };
        yield return Vehicle(UnitIds.SupplyTruck, "supply_truck", new Vector4(0.34f, 0.37f, 0.30f, 1.0f), 130, 360,
            ["cargo_load", "supply_transfer"])
            with
            {
                Icon = RtsUiIcon.UnitLogistics, Symbol = RtsUiIcon.SymbolSupply, ShortName = "SUPPLY", Group = UnitGroup.Transport,
                ReadabilityScale = new Vector3(1.10f, 1.15f, 1.12f),
                IdleSound = WorldAudioCue.VehiclesTruckIdleLoop, MoveSound = WorldAudioCue.VehiclesTruckMoveLoop,
                Vehicle = new(1.25f, .30f, .0070f, .0065f, .090f, 0, .14f, 1.1f)
            };
        yield return Vehicle(UnitIds.TroopTruck, "troop_truck", new Vector4(0.32f, 0.35f, 0.28f, 1.0f), 130, 360,
            ["ramp"])
            with
            {
                Icon = RtsUiIcon.UnitTroopTruck, Symbol = RtsUiIcon.SymbolTroopTruck, ShortName = "TROOPS", Group = UnitGroup.Transport,
                ReadabilityScale = new Vector3(1.10f, 1.10f, 1.12f),
                IdleSound = WorldAudioCue.VehiclesTruckIdleLoop, MoveSound = WorldAudioCue.VehiclesTruckMoveLoop,
                Vehicle = new(1.25f, .30f, .0070f, .0065f, .090f, 0, .14f, 1.1f)
            };
    }

    /// <summary>All squads share the material, the collision body and the map symbol of the rifle squad.</summary>
    private static UnitPresentationDefinition Squad(UnitId unit, string name, RtsUiIcon icon, string shortName) =>
        Create(unit, name, "rifle_squad", new Vector4(0.31f, 0.34f, 0.29f, 1.0f), 80, 220, ["weapon_muzzle"], null) with
        {
            Icon = icon, ShortName = shortName, Group = UnitGroup.Infantry, ReadabilityScale = new Vector3(1.15f, 1.10f, 1.15f)
        };

    /// <summary>The turret mesh has the name of the vehicle with ".turret" behind it. The pivot is in the space of the model.</summary>
    private static UnitPresentationDefinition Vehicle(UnitId unit, string name, Vector4 tint, float lod1Meters, float lod2Meters,
        IReadOnlyList<string> sockets, Vector3? turretPivot = null) => Create(unit, name, name, tint, lod1Meters, lod2Meters, sockets, turretPivot);

    // Whoever calls this fills in the required values that differ from unit to unit.
    private static UnitPresentationDefinition Create(UnitId unit, string name, string shared, Vector4 tint, float lod1Meters, float lod2Meters,
        IReadOnlyList<string> sockets, Vector3? turretPivot) =>
        new(unit, $"unit.directorate.{name}", $"unit.directorate.{name}.lod1", $"unit.directorate.{name}.lod2",
            $"material.directorate.unit.{shared}", $"unit.directorate.{shared}.collision", $"material.directorate.symbol.{shared}", tint,
            turretPivot is null ? null : $"unit.directorate.{name}.turret", turretPivot ?? Vector3.Zero, lod1Meters, lod2Meters, sockets)
        {
            Icon = RtsUiIcon.UnitInfantry, ShortName = "UNIT", Group = UnitGroup.LightVehicle, ReadabilityScale = Vector3.One
        };
}
