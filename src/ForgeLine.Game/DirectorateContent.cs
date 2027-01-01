using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Navigation;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public static class DirectorateContent
{
    public static readonly FactionId FactionId = new(1);

    public static class WeaponIds
    {
        public static readonly WeaponId Rifle = new(20_001);
        public static readonly WeaponId EngineerCarbine = new(20_002);
        public static readonly WeaponId ScoutAutocannon = new(20_003);
        public static readonly WeaponId MainBattleCannon = new(20_004);
        public static readonly WeaponId MachineGun = new(20_005);
        public static readonly WeaponId AntiTankMissile = new(20_006);
        public static readonly WeaponId InfantryAutocannon = new(20_007);
        public static readonly WeaponId TwinFlak = new(20_020);
        public static readonly WeaponId ReconCarbine = new(20_021);
        public static readonly WeaponId MarksmanRifle = new(20_022);
        public static readonly WeaponId PatrolMachineGun = new(20_023);
        public static readonly WeaponId SubmachineGun = new(20_024);
        public static readonly WeaponId HeavyMachineGun = new(20_025);
        public static readonly WeaponId VehicleMissile = new(20_026);
        public static readonly WeaponId LightCannon = new(20_027);
        public static readonly WeaponId HeavyCannon = new(20_028);
        public static readonly WeaponId TurretMachineGun = new(20_029);
        public static readonly WeaponId PositionFlak = new(20_030);
        public static readonly WeaponId ShoulderMissile = new(20_031);
        public static readonly WeaponId LauncherMissile = new(20_032);
        public static readonly WeaponId AttackDrone = new(20_060);
        public static readonly WeaponId DoorGuns = new(20_061);
        public static readonly WeaponId AirMissile = new(20_062);
        public static readonly WeaponId Rockets = new(20_063);
        public static readonly WeaponId NoseGun = new(20_064);
        public static readonly WeaponId AircraftCannon = new(20_065);
        public static readonly WeaponId FighterMissile = new(20_066);
        public static readonly WeaponId FighterGun = new(20_067);
        public static readonly WeaponId MobileArtillery = new(21_001);
        public static readonly WeaponId Mortar = new(21_002);
        public static readonly WeaponId HandGrenade = new(21_020);
        public static readonly WeaponId Bomb = new(21_030);
        public static readonly WeaponId SmallBomb = new(21_031);
        public static readonly WeaponId AircraftRocket = new(21_032);
        /// <summary>Not a weapon that fires. It names what a unit that falls from the sky destroys.</summary>
        public static readonly WeaponId FallingWreck = new(29_001);

        /// <summary>Two barrels that fire in turn, with shells that burst next to aircraft.</summary>
        public static bool IsFlak(WeaponId weapon) => weapon == TwinFlak || weapon == PositionFlak;
    }

    public static class ArmorIds
    {
        public static readonly ArmorProfileId Infantry = new(20_001);
        public static readonly ArmorProfileId LightVehicle = new(20_002);
        public static readonly ArmorProfileId MainBattleTank = new(20_003);
        public static readonly ArmorProfileId MobileArtillery = new(20_004);
        public static readonly ArmorProfileId LogisticsVehicle = new(20_005);
        public static readonly ArmorProfileId InfantryFightingVehicle = new(20_006);
        public static readonly ArmorProfileId Bunker = new(20_007);
        public static readonly ArmorProfileId FlakTank = new(20_020);
        public static readonly ArmorProfileId ArmouredCarrier = new(20_021);
        public static readonly ArmorProfileId LightTank = new(20_022);
        public static readonly ArmorProfileId AssaultTank = new(20_023);
        public static readonly ArmorProfileId Drone = new(20_040);
        public static readonly ArmorProfileId TransportHelicopter = new(20_041);
        public static readonly ArmorProfileId Gunship = new(20_042);
        public static readonly ArmorProfileId GroundAttackAircraft = new(20_043);
        public static readonly ArmorProfileId Fighter = new(20_044);
    }

    public static FactionContentDefinition CreateFactionDefinition() =>
        new()
        {
            Id = FactionId,
            Key = "faction.directorate",
            ContentNamespace = "directorate",
            DisplayName = "Directorate",
            Buildings =
            [
                new(BuildingIds.CommandCore, ContentAvailabilityTier.Bootstrap),
                new(BuildingIds.PowerPlant, ContentAvailabilityTier.Bootstrap),
                new(BuildingIds.Extractor, ContentAvailabilityTier.Bootstrap),
                new(BuildingIds.StorageDepot, ContentAvailabilityTier.Bootstrap),
                new(BuildingIds.Smelter, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.Refinery, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.ElectronicsPlant, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.LogisticsHub, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.Barracks, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.VehicleFactory, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.AmmunitionPlant, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.SupplyDepot, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.Radar, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.Trench, ContentAvailabilityTier.Bootstrap),
                new(BuildingIds.BarrierWall, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.WeaponPosition, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.AidStation, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.BarbedWire, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.TankTraps, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.Minefield, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.Bunker, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.Helipad, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.FieldHelipad, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.AirDefencePosition, ContentAvailabilityTier.IndustrialFoundation),
                new(BuildingIds.Airfield, ContentAvailabilityTier.MechanizedWarfare)
            ],
            Units =
            [
                new(UnitIds.RifleSquad, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.CombatEngineer, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.MachineGunTeam, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.ScoutVehicle, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.CargoTruck, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.SupplyTruck, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.MainBattleTank, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.MobileArtillery, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.AntiTankTeam, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.MortarTeam, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.InfantryFightingVehicle, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.FieldMedic, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.FlakTank, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.ReconTeam, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.MarksmanTeam, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.PatrolVehicle, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.AssaultSquad, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.TroopTruck, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.ArmouredCarrier, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.MissileCarrier, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.ReconDrone, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.DroneTeam, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.AttackDrone, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.JammingVehicle, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.TransportHelicopter, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.Gunship, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.GroundAttackAircraft, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.Fighter, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.LightTank, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.AssaultTank, ContentAvailabilityTier.MechanizedWarfare),
                new(UnitIds.AirDefenceTeam, ContentAvailabilityTier.IndustrialFoundation),
                new(UnitIds.AirDefenceLauncher, ContentAvailabilityTier.MechanizedWarfare)
            ]
        };

    public static BuildingDefinitionCatalog CreateBuildingCatalog() =>
        InitialBuildingDefinitions.CreateCatalog();

    public static UnitDefinitionCatalog CreateUnitCatalog() =>
        new(
        [
            CreateRifleSquad(),
            CreateCombatEngineer(),
            CreateScoutVehicle(),
            CreateMainBattleTank(),
            CreateMobileArtillery(),
            CreateCargoTruck(),
            CreateSupplyTruck(),
            CreateMachineGunTeam(),
            CreateAntiTankTeam(),
            CreateMortarTeam(),
            CreateInfantryFightingVehicle(),
            CreateFieldMedic(),
            CreateFlakTank(),
            CreateReconTeam(),
            CreateMarksmanTeam(),
            CreatePatrolVehicle(),
            CreateAssaultSquad(),
            CreateTroopTruck(),
            CreateArmouredCarrier(),
            CreateMissileCarrier(),
            CreateReconDrone(),
            CreateDroneTeam(),
            CreateAttackDrone(),
            CreateJammingVehicle(),
            CreateTransportHelicopter(),
            CreateGunship(),
            CreateGroundAttackAircraft(),
            CreateFighter(),
            CreateLightTank(),
            CreateAssaultTank(),
            CreateAirDefenceTeam(),
            CreateAirDefenceLauncher()
        ]);

    public static WeaponCatalog CreateWeaponCatalog()
    {
        var catalog = new WeaponCatalog();

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.Rifle,
                rangeMeters: 115.0f,
                fireIntervalTicks: 5,
                ammunitionPerShot: 1.0,
                new DamagePayload(8.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 8,
                reloadTicks: 18,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle |
                        TargetClassMask.Drone |
                        TargetClassMask.Helicopter,
                        penetration: 20.0),
                suppression: new WeaponSuppression(perShot: 0.18, radiusMeters: 8.0f))
            {
                AirAccuracy = new AirAccuracy(hitChance: 0.1f, trackingRadiansPerSecond: 0.2f, droneFraction: 0.6f)
            });

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.MachineGun,
                rangeMeters: 220.0f,
                fireIntervalTicks: 3,
                ammunitionPerShot: 1.0,
                new DamagePayload(4.5),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 40,
                reloadTicks: 60,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle |
                        TargetClassMask.Drone |
                        TargetClassMask.Helicopter,
                        penetration: 22.0),
                suppression: new WeaponSuppression(perShot: 0.12, radiusMeters: 12.0f))
            {
                AirAccuracy = new AirAccuracy(hitChance: 0.2f, trackingRadiansPerSecond: 0.3f, droneFraction: 0.5f)
            });

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.SubmachineGun,
                rangeMeters: 90.0f,
                fireIntervalTicks: 2,
                ammunitionPerShot: 0.5,
                new DamagePayload(5.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 24,
                reloadTicks: 32,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle,
                        penetration: 14.0),
                suppression: new WeaponSuppression(perShot: 0.08, radiusMeters: 6.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.PatrolMachineGun,
                rangeMeters: 180.0f,
                fireIntervalTicks: 3,
                ammunitionPerShot: 0.25,
                new DamagePayload(4.5),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 30,
                reloadTicks: 50,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle,
                        penetration: 22.0),
                suppression: new WeaponSuppression(perShot: 0.1, radiusMeters: 9.0f)));

        catalog.Add(
            // Two machine guns, one in each door.
            new WeaponDefinition(
                WeaponIds.DoorGuns,
                rangeMeters: 170.0f,
                fireIntervalTicks: 2,
                ammunitionPerShot: 0.25,
                new DamagePayload(4.5),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 40,
                reloadTicks: 60,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle,
                        penetration: 22.0),
                suppression: new WeaponSuppression(perShot: 0.08, radiusMeters: 9.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.HeavyMachineGun,
                rangeMeters: 200.0f,
                fireIntervalTicks: 4,
                ammunitionPerShot: 0.5,
                new DamagePayload(7.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 24,
                reloadTicks: 50,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle,
                        penetration: 32.0),
                suppression: new WeaponSuppression(perShot: 0.14, radiusMeters: 9.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.ReconCarbine,
                rangeMeters: 100.0f,
                fireIntervalTicks: 7,
                ammunitionPerShot: 1.0,
                new DamagePayload(5.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 6,
                reloadTicks: 30,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle,
                        penetration: 16.0),
                suppression: new WeaponSuppression(perShot: 0.08, radiusMeters: 5.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.MarksmanRifle,
                rangeMeters: 320.0f,
                fireIntervalTicks: 80,
                ammunitionPerShot: 1.0,
                new DamagePayload(30.0),
                WeaponDeliveryModel.Hitscan,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry,
                        penetration: 40.0),
                suppression: new WeaponSuppression(perShot: 0.6, radiusMeters: 5.0f))
            {
                PreferredTargets = [UnitRole.SupportWeapon, UnitRole.Engineer | UnitRole.Medic | UnitRole.Scout],
                HeardMeters = 220.0f
            });

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.EngineerCarbine,
                rangeMeters: 95.0f,
                fireIntervalTicks: 6,
                ammunitionPerShot: 1.0,
                new DamagePayload(7.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 7,
                reloadTicks: 18,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle,
                        penetration: 18.0),
                suppression: new WeaponSuppression(perShot: 0.14, radiusMeters: 8.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.ScoutAutocannon,
                rangeMeters: 180.0f,
                fireIntervalTicks: 4,
                ammunitionPerShot: 1.0,
                new DamagePayload(13.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 12,
                reloadTicks: 20,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle,
                        penetration: 48.0),
                suppression: new WeaponSuppression(perShot: 0.16, radiusMeters: 8.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.MainBattleCannon,
                rangeMeters: 260.0f,
                fireIntervalTicks: 28,
                ammunitionPerShot: 1.0,
                new DamagePayload(115.0),
                WeaponDeliveryModel.PhysicalProjectile,
                magazineSize: 1,
                reloadTicks: 20,
                projectileSpeedMetersPerSecond: 190.0f,
                projectileRadiusMeters: 0.2f,
                projectileLifetimeTicks: 80,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle |
                        TargetClassMask.Structure,
                        penetration: 185.0),
                suppression: new WeaponSuppression(perShot: 0.4, radiusMeters: 12.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.AntiTankMissile,
                rangeMeters: 300.0f,
                fireIntervalTicks: 20,
                ammunitionPerShot: 10.0,
                new DamagePayload(290.0),
                WeaponDeliveryModel.GuidedMissile,
                magazineSize: 1,
                reloadTicks: 180,
                projectileSpeedMetersPerSecond: 120.0f,
                projectileRadiusMeters: 0.2f,
                projectileLifetimeTicks: 80,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle,
                        penetration: 150.0),
                minimumRangeMeters: 40.0f));

        // Two hits through the roof destroy a battle tank, from behind it takes three.
        catalog.Add(
            new WeaponDefinition(
                WeaponIds.AttackDrone,
                rangeMeters: 900.0f,
                fireIntervalTicks: 200,
                ammunitionPerShot: 12.0,
                new DamagePayload(290.0),
                WeaponDeliveryModel.AttackDrone,
                projectileSpeedMetersPerSecond: 26.0f,
                projectileRadiusMeters: 0.5f,
                projectileLifetimeTicks: 1000,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle,
                        penetration: 50.0),
                minimumRangeMeters: 60.0f));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.VehicleMissile,
                rangeMeters: 380.0f,
                fireIntervalTicks: 50,
                ammunitionPerShot: 10.0,
                new DamagePayload(290.0),
                WeaponDeliveryModel.GuidedMissile,
                magazineSize: 4,
                projectileSpeedMetersPerSecond: 120.0f,
                projectileRadiusMeters: 0.2f,
                projectileLifetimeTicks: 90,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle,
                        penetration: 180.0),
                minimumRangeMeters: 60.0f)
            {
                RoundReloadTicks = 240,
                TraverseRadiansPerSecond = 1.6f,
                HeardMeters = 300.0f
            });

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.LightCannon,
                rangeMeters: 230.0f,
                fireIntervalTicks: 16,
                ammunitionPerShot: 0.5,
                new DamagePayload(56.0),
                WeaponDeliveryModel.PhysicalProjectile,
                magazineSize: 1,
                projectileSpeedMetersPerSecond: 210.0f,
                projectileRadiusMeters: 0.2f,
                projectileLifetimeTicks: 60,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle |
                        TargetClassMask.Structure,
                        penetration: 105.0),
                suppression: new WeaponSuppression(perShot: 0.25, radiusMeters: 9.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.HeavyCannon,
                rangeMeters: 260.0f,
                fireIntervalTicks: 20,
                ammunitionPerShot: 2.0,
                new DamagePayload(420.0),
                WeaponDeliveryModel.PhysicalProjectile,
                magazineSize: 1,
                reloadTicks: 180,
                projectileSpeedMetersPerSecond: 170.0f,
                projectileRadiusMeters: 0.25f,
                projectileLifetimeTicks: 80,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle |
                        TargetClassMask.Structure,
                        penetration: 210.0),
                suppression: new WeaponSuppression(perShot: 0.7, radiusMeters: 18.0f))
            {
                GroundBurst = new AirBurst(radiusMeters: 9.0f, edgeFraction: 0.25f),
                TraverseRadiansPerSecond = 0.6f
            });

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.TurretMachineGun,
                rangeMeters: 160.0f,
                fireIntervalTicks: 4,
                ammunitionPerShot: 0.05,
                new DamagePayload(4.5),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 25,
                reloadTicks: 50,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry,
                        penetration: 25.0),
                suppression: new WeaponSuppression(perShot: 0.12, radiusMeters: 8.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.InfantryAutocannon,
                rangeMeters: 200.0f,
                fireIntervalTicks: 5,
                ammunitionPerShot: 1.0,
                new DamagePayload(18.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 15,
                reloadTicks: 40,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle,
                        penetration: 72.0),
                suppression: new WeaponSuppression(perShot: 0.16, radiusMeters: 9.0f)));

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.TwinFlak,
                rangeMeters: 350.0f,
                fireIntervalTicks: 1,
                ammunitionPerShot: 0.5,
                new DamagePayload(2.5),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 28,
                reloadTicks: 18,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle |
                        TargetClassMask.Air,
                        penetration: 42.0),
                suppression: new WeaponSuppression(perShot: 0.05, radiusMeters: 8.0f))
            {
                GroundRangeMeters = 200.0f,
                TraverseRadiansPerSecond = 1.5f,
                AirAccuracy = new AirAccuracy(hitChance: 0.7f, trackingRadiansPerSecond: 0.5f, droneFraction: 0.21f),
                AirBurst = new AirBurst(radiusMeters: 7.0f, edgeFraction: 0.35f)
            });

        // The gun of the flak tank on a fixed mount: larger magazines and a slower turn, but a shorter reach.
        catalog.Add(
            new WeaponDefinition(
                WeaponIds.PositionFlak,
                rangeMeters: 320.0f,
                fireIntervalTicks: 1,
                ammunitionPerShot: 0.5,
                new DamagePayload(2.5),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 40,
                reloadTicks: 30,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle |
                        TargetClassMask.Air,
                        penetration: 42.0),
                suppression: new WeaponSuppression(perShot: 0.05, radiusMeters: 8.0f))
            {
                GroundRangeMeters = 180.0f,
                TraverseRadiansPerSecond = 1.2f,
                AirAccuracy = new AirAccuracy(hitChance: 0.7f, trackingRadiansPerSecond: 0.5f, droneFraction: 0.21f),
                AirBurst = new AirBurst(radiusMeters: 7.0f, edgeFraction: 0.35f)
            });

        // The team has four of these. Two hits bring down a helicopter or make it turn back.
        catalog.Add(
            new WeaponDefinition(
                WeaponIds.ShoulderMissile,
                rangeMeters: 450.0f,
                fireIntervalTicks: 20,
                ammunitionPerShot: 10.0,
                new DamagePayload(110.0),
                WeaponDeliveryModel.SeekingMissile,
                magazineSize: 1,
                reloadTicks: 160,
                projectileSpeedMetersPerSecond: 180.0f,
                projectileRadiusMeters: 2.0f,
                projectileLifetimeTicks: 90,
                effectiveness: new WeaponEffectiveness(TargetClassMask.Air, penetration: 50.0),
                minimumRangeMeters: 30.0f)
            {
                Seeker = new MissileSeeker(LockTicks: 40, TurnRadiansPerSecond: 1.6f, CeilingMeters: 160.0f),
                HeardMeters = 450.0f
            });

        // The three weapons of the gunship. It carries all rounds and gets new ones only on a pad.
        catalog.Add(
            new WeaponDefinition(
                WeaponIds.AirMissile,
                rangeMeters: 420.0f,
                fireIntervalTicks: 40,
                ammunitionPerShot: 12.0,
                new DamagePayload(290.0),
                WeaponDeliveryModel.GuidedMissile,
                magazineSize: 8,
                projectileSpeedMetersPerSecond: 150.0f,
                projectileRadiusMeters: 0.2f,
                projectileLifetimeTicks: 80,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.LightVehicle |
                        TargetClassMask.ArmoredVehicle |
                        TargetClassMask.Structure,
                        penetration: 150.0),
                minimumRangeMeters: 60.0f)
            {
                LoadedOnGround = true,
                FiresAhead = true
            });

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.Rockets,
                rangeMeters: 240.0f,
                fireIntervalTicks: 5,
                ammunitionPerShot: 2.0,
                new DamagePayload(45.0),
                WeaponDeliveryModel.PhysicalProjectile,
                magazineSize: 24,
                projectileSpeedMetersPerSecond: 160.0f,
                projectileRadiusMeters: 0.2f,
                projectileLifetimeTicks: 40,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Ground,
                        penetration: 55.0),
                suppression: new WeaponSuppression(perShot: 0.35, radiusMeters: 14.0f),
                minimumRangeMeters: 50.0f)
            {
                GroundBurst = new AirBurst(radiusMeters: 9.0f, edgeFraction: 0.3f),
                LoadedOnGround = true,
                FiresAhead = true
            });

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.NoseGun,
                rangeMeters: 200.0f,
                fireIntervalTicks: 3,
                ammunitionPerShot: 0.1,
                new DamagePayload(9.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 300,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle |
                        TargetClassMask.Helicopter |
                        TargetClassMask.Drone,
                        penetration: 48.0),
                suppression: new WeaponSuppression(perShot: 0.12, radiusMeters: 8.0f))
            {
                AirAccuracy = new AirAccuracy(hitChance: 0.5f, trackingRadiansPerSecond: 0.4f, droneFraction: 0.15f),
                LoadedOnGround = true
            });

        // Fixed in the nose of the ground-attack aircraft, which gets new rounds on the airfield.
        catalog.Add(
            new WeaponDefinition(
                WeaponIds.AircraftCannon,
                rangeMeters: 380.0f,
                fireIntervalTicks: 2,
                ammunitionPerShot: 0.1,
                new DamagePayload(13.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 300,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Ground,
                        penetration: 70.0),
                suppression: new WeaponSuppression(perShot: 0.12, radiusMeters: 10.0f),
                minimumRangeMeters: 70.0f)
            {
                LoadedOnGround = true,
                FiresAhead = true
            });

        // Finds aircraft at every height. The fighter carries six of them.
        catalog.Add(
            new WeaponDefinition(
                WeaponIds.FighterMissile,
                rangeMeters: 700.0f,
                fireIntervalTicks: 50,
                ammunitionPerShot: 15.0,
                new DamagePayload(170.0),
                WeaponDeliveryModel.SeekingMissile,
                magazineSize: 6,
                projectileSpeedMetersPerSecond: 320.0f,
                projectileRadiusMeters: 3.0f,
                projectileLifetimeTicks: 70,
                effectiveness: new WeaponEffectiveness(TargetClassMask.Aircraft | TargetClassMask.Helicopter, penetration: 80.0),
                minimumRangeMeters: 120.0f)
            {
                Seeker = new MissileSeeker(LockTicks: 16, TurnRadiansPerSecond: 1.1f, CeilingMeters: 2_000.0f),
                LoadedOnGround = true,
            });

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.FighterGun,
                rangeMeters: 260.0f,
                fireIntervalTicks: 2,
                ammunitionPerShot: 0.1,
                new DamagePayload(14.0),
                WeaponDeliveryModel.Hitscan,
                magazineSize: 200,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Air,
                        penetration: 60.0))
            {
                AirAccuracy = new AirAccuracy(hitChance: 0.45f, trackingRadiansPerSecond: 0.35f, droneFraction: 0.3f),
                LoadedOnGround = true,
                FiresAhead = true
            });

        catalog.Add(
            new WeaponDefinition(
                WeaponIds.LauncherMissile,
                rangeMeters: 900.0f,
                fireIntervalTicks: 40,
                ammunitionPerShot: 20.0,
                new DamagePayload(240.0),
                WeaponDeliveryModel.SeekingMissile,
                magazineSize: 6,
                reloadTicks: 200,
                projectileSpeedMetersPerSecond: 300.0f,
                projectileRadiusMeters: 3.0f,
                projectileLifetimeTicks: 90,
                effectiveness: new WeaponEffectiveness(TargetClassMask.Air, penetration: 80.0),
                minimumRangeMeters: 100.0f)
            {
                Seeker = new MissileSeeker(LockTicks: 20, TurnRadiansPerSecond: 1.2f, CeilingMeters: 2_000.0f),
                SharesTargets = true,
                TraverseRadiansPerSecond = 0.9f,
                HeardMeters = 700.0f
            });

        return catalog;
    }

    public static ArtilleryWeaponCatalog CreateArtilleryWeaponCatalog()
    {
        var catalog = new ArtilleryWeaponCatalog();

        catalog.Add(
            new ArtilleryWeaponDefinition(
                WeaponIds.MobileArtillery,
                minimumRangeMeters: 90.0f,
                maximumRangeMeters: 700.0f,
                fireIntervalTicks: 42,
                acquisitionTicks: 12,
                ammunitionPerShot: 1.0,
                new DamagePayload(125.0),
                areaRadiusMeters: 28.0f,
                minimumDamageFraction: 0.25,
                projectileSpeedMetersPerSecond: 155.0f,
                apexHeightMeters: 90.0f,
                dispersionRadiusMeters: 8.0f,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Ground,
                        penetration: 125.0),
                smokeRadiusMeters: 16.0f));

        catalog.Add(
            new ArtilleryWeaponDefinition(
                WeaponIds.Mortar,
                minimumRangeMeters: 60.0f,
                maximumRangeMeters: 350.0f,
                fireIntervalTicks: 100,
                acquisitionTicks: 20,
                ammunitionPerShot: 2.0,
                new DamagePayload(45.0),
                areaRadiusMeters: 9.0f,
                minimumDamageFraction: 0.25,
                projectileSpeedMetersPerSecond: 75.0f,
                apexHeightMeters: 70.0f,
                dispersionRadiusMeters: 12.0f,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle |
                        TargetClassMask.Structure,
                        penetration: 18.0),
                smokeRadiusMeters: 10.0f,
                observedDispersionRadiusMeters: 6.0f,
                suppression: new WeaponSuppression(perShot: 1.0, radiusMeters: 24.0f),
                entrenchedDamageMultiplier: 0.15));

        // Thrown by hand. The interval is the pause of one squad between two grenades.
        catalog.Add(
            new ArtilleryWeaponDefinition(
                WeaponIds.HandGrenade,
                minimumRangeMeters: 10.0f,
                maximumRangeMeters: 30.0f,
                fireIntervalTicks: 200,
                acquisitionTicks: 0,
                ammunitionPerShot: 4.0,
                new DamagePayload(40.0),
                areaRadiusMeters: 5.0f,
                minimumDamageFraction: 0.4,
                projectileSpeedMetersPerSecond: 24.0f,
                apexHeightMeters: 5.0f,
                dispersionRadiusMeters: 1.5f,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry,
                        penetration: 18.0),
                suppression: new WeaponSuppression(perShot: 0.6, radiusMeters: 9.0f)) { ReachesBehindCover = true });

        // The loads of the ground-attack aircraft. It releases them itself, so their range and interval only count for rockets.
        catalog.Add(
            new ArtilleryWeaponDefinition(
                WeaponIds.Bomb,
                minimumRangeMeters: 0.0f,
                maximumRangeMeters: 600.0f,
                fireIntervalTicks: 1,
                acquisitionTicks: 0,
                ammunitionPerShot: 25.0,
                new DamagePayload(420.0),
                areaRadiusMeters: 26.0f,
                minimumDamageFraction: 0.25,
                projectileSpeedMetersPerSecond: 85.0f,
                apexHeightMeters: 12.0f,
                dispersionRadiusMeters: 4.0f,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Ground,
                        penetration: 190.0),
                suppression: new WeaponSuppression(perShot: 1.0, radiusMeters: 32.0f)));

        catalog.Add(
            new ArtilleryWeaponDefinition(
                WeaponIds.SmallBomb,
                minimumRangeMeters: 0.0f,
                maximumRangeMeters: 600.0f,
                fireIntervalTicks: 1,
                acquisitionTicks: 0,
                ammunitionPerShot: 5.0,
                new DamagePayload(110.0),
                areaRadiusMeters: 11.0f,
                minimumDamageFraction: 0.3,
                projectileSpeedMetersPerSecond: 85.0f,
                apexHeightMeters: 12.0f,
                dispersionRadiusMeters: 3.0f,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Infantry |
                        TargetClassMask.LightVehicle,
                        penetration: 30.0),
                suppression: new WeaponSuppression(perShot: 0.5, radiusMeters: 16.0f)) { LeavesNoHole = true });

        catalog.Add(
            new ArtilleryWeaponDefinition(
                WeaponIds.AircraftRocket,
                minimumRangeMeters: 110.0f,
                maximumRangeMeters: 340.0f,
                fireIntervalTicks: 2,
                acquisitionTicks: 0,
                ammunitionPerShot: 12.5,
                new DamagePayload(250.0),
                areaRadiusMeters: 8.0f,
                minimumDamageFraction: 0.3,
                projectileSpeedMetersPerSecond: 240.0f,
                apexHeightMeters: 0.5f,
                dispersionRadiusMeters: 4.0f,
                effectiveness:
                    new WeaponEffectiveness(
                        TargetClassMask.Ground,
                        penetration: 130.0),
                suppression: new WeaponSuppression(perShot: 0.5, radiusMeters: 18.0f)) { LeavesNoHole = true });

        return catalog;
    }

    public static ArmorCatalog CreateArmorCatalog()
    {
        var catalog = new ArmorCatalog();

        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.Infantry,
                front: 12.0,
                side: 10.0,
                rear: 8.0,
                top: 5.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.LightVehicle,
                front: 45.0,
                side: 30.0,
                rear: 20.0,
                top: 15.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.MainBattleTank,
                front: 175.0,
                side: 105.0,
                rear: 70.0,
                top: 45.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.MobileArtillery,
                front: 65.0,
                side: 45.0,
                rear: 30.0,
                top: 22.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.LogisticsVehicle,
                front: 28.0,
                side: 20.0,
                rear: 16.0,
                top: 12.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.InfantryFightingVehicle,
                front: 95.0,
                side: 58.0,
                rear: 38.0,
                top: 28.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.Bunker,
                front: 130.0,
                side: 120.0,
                rear: 40.0,
                top: 60.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.FlakTank,
                front: 60.0,
                side: 42.0,
                rear: 28.0,
                top: 20.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.ArmouredCarrier,
                front: 70.0,
                side: 46.0,
                rear: 32.0,
                top: 24.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.LightTank,
                front: 80.0,
                side: 45.0,
                rear: 32.0,
                top: 24.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.AssaultTank,
                front: 380.0,
                side: 140.0,
                rear: 90.0,
                top: 70.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.Drone,
                front: 2.0,
                side: 2.0,
                rear: 2.0,
                top: 2.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.TransportHelicopter,
                front: 12.0,
                side: 12.0,
                rear: 10.0,
                top: 8.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.Gunship,
                front: 34.0,
                side: 30.0,
                rear: 26.0,
                top: 26.0));
        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.GroundAttackAircraft,
                front: 52.0,
                side: 50.0,
                rear: 46.0,
                top: 40.0));

        catalog.Add(
            new ArmorProfileDefinition(
                ArmorIds.Fighter,
                front: 14.0,
                side: 12.0,
                rear: 10.0,
                top: 10.0));

        return catalog;
    }

    private static UnitDefinition CreateRifleSquad() =>
        new()
        {
            Id = UnitIds.RifleSquad,
            Faction = FactionId,
            Key = "directorate.unit.rifle_squad",
            DisplayName = "Rifle Squad",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 90,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 24.0),
                new UnitResourceCost(ResourceIds.Electronics, 6.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0),
                new UnitResourceCost(ResourceIds.Ammunition, 30.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 7.2f,
                    acceleration: 8.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.5f,
                    radius: 0.9f,
                    stopRadius: 0.6f,
                    separationRadius: 2.4f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 201,
            Roles = UnitRole.Infantry | UnitRole.LineInfantry,
            Soldiers = 4,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 95.0,
            ArmorProfileId = ArmorIds.Infantry,
            WeaponId = WeaponIds.Rifle,
            VisualSensorRangeMeters = 150.0f,
            FuelCapacity = 10.0,
            AmmunitionCapacity = 60.0,
            FuelConsumptionPerMeter = 0.00125,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 40
        };

    private static UnitDefinition CreateCombatEngineer() =>
        new()
        {
            Id = UnitIds.CombatEngineer,
            Faction = FactionId,
            Key = "directorate.unit.combat_engineer",
            DisplayName = "Combat Engineer",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            RequiredTechnologyCapability =
                TechnologyCapabilityIds.FieldEngineering,
            ProductionTicks = 100,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 28.0),
                new UnitResourceCost(ResourceIds.Electronics, 12.0),
                new UnitResourceCost(ResourceIds.Fuel, 4.0),
                new UnitResourceCost(ResourceIds.Ammunition, 20.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 6.8f,
                    acceleration: 7.5f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.5f,
                    radius: 0.9f,
                    stopRadius: 0.6f,
                    separationRadius: 2.4f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 202,
            Roles = UnitRole.Infantry | UnitRole.Engineer,
            Soldiers = 4,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 90.0,
            ArmorProfileId = ArmorIds.Infantry,
            WeaponId = WeaponIds.EngineerCarbine,
            VisualSensorRangeMeters = 165.0f,
            FuelCapacity = 8.0,
            AmmunitionCapacity = 40.0,
            FuelConsumptionPerMeter = 0.001,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 35
        };

    private static UnitDefinition CreateMachineGunTeam() =>
        new()
        {
            Id = UnitIds.MachineGunTeam,
            Faction = FactionId,
            Key = "directorate.unit.machine_gun_team",
            DisplayName = "Machine Gun Team",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 115,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 32.0),
                new UnitResourceCost(ResourceIds.Electronics, 8.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0),
                new UnitResourceCost(ResourceIds.Ammunition, 120.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 6.0f,
                    acceleration: 7.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.5f,
                    radius: 0.9f,
                    stopRadius: 0.6f,
                    separationRadius: 2.4f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 208,
            Roles = UnitRole.Infantry | UnitRole.SupportWeapon,
            Soldiers = 3,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 80.0,
            ArmorProfileId = ArmorIds.Infantry,
            WeaponId = WeaponIds.MachineGun,
            Setup = new WeaponSetup(ticks: 60, arcDegrees: 90.0f),
            VisualSensorRangeMeters = 165.0f,
            FuelCapacity = 8.0,
            AmmunitionCapacity = 240.0,
            FuelConsumptionPerMeter = 0.001,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 45
        };

    private static UnitDefinition CreateAntiTankTeam() =>
        new()
        {
            Id = UnitIds.AntiTankTeam,
            RequiredTechnologyCapability = TechnologyCapabilityIds.MechanizedSystems,
            Faction = FactionId,
            Key = "directorate.unit.anti_tank_team",
            DisplayName = "Anti-Tank Team",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 130,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 40.0),
                new UnitResourceCost(ResourceIds.Electronics, 24.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0),
                new UnitResourceCost(ResourceIds.Ammunition, 40.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 6.4f,
                    acceleration: 7.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.5f,
                    radius: 0.9f,
                    stopRadius: 0.6f,
                    separationRadius: 2.4f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 209,
            Roles = UnitRole.Infantry | UnitRole.SupportWeapon,
            Soldiers = 2,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 60.0,
            ArmorProfileId = ArmorIds.Infantry,
            WeaponId = WeaponIds.AntiTankMissile,
            Setup = new WeaponSetup(ticks: 40, arcDegrees: 120.0f),
            SteersMissiles = true,
            // The sight of the launcher reaches as far as the missile.
            VisualSensorRangeMeters = 300.0f,
            FuelCapacity = 8.0,
            AmmunitionCapacity = 40.0,
            FuelConsumptionPerMeter = 0.001,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 1.0,
            TargetPriority = 50
        };

    private static UnitDefinition CreateAirDefenceTeam() =>
        new()
        {
            Id = UnitIds.AirDefenceTeam,
            RequiredTechnologyCapability = TechnologyCapabilityIds.FieldEngineering,
            Faction = FactionId,
            Key = "directorate.unit.air_defence_team",
            DisplayName = "Air-Defence Team",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 130,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 40.0),
                new UnitResourceCost(ResourceIds.Electronics, 24.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0),
                new UnitResourceCost(ResourceIds.Ammunition, 40.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 6.6f,
                    acceleration: 7.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.5f,
                    radius: 0.9f,
                    stopRadius: 0.6f,
                    separationRadius: 2.4f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 230,
            Roles = UnitRole.Infantry | UnitRole.SupportWeapon | UnitRole.AirDefence,
            Soldiers = 2,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 50.0,
            ArmorProfileId = ArmorIds.Infantry,
            WeaponId = WeaponIds.ShoulderMissile,
            HasSeeker = true,
            VisualSensorRangeMeters = 200.0f,
            FuelCapacity = 8.0,
            AmmunitionCapacity = 40.0,
            FuelConsumptionPerMeter = 0.001,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 1.0,
            TargetPriority = 50
        };

    private static UnitDefinition CreateAirDefenceLauncher() =>
        new()
        {
            Id = UnitIds.AirDefenceLauncher,
            RequiredTechnologyCapability = TechnologyCapabilityIds.SensorFusion,
            Faction = FactionId,
            Key = "directorate.unit.air_defence_launcher",
            DisplayName = "Air-Defence Launcher",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            ProductionTicks = 230,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 165.0),
                new UnitResourceCost(ResourceIds.Electronics, 125.0),
                new UnitResourceCost(ResourceIds.Fuel, 95.0),
                new UnitResourceCost(ResourceIds.Ammunition, 120.0)
            ],
            MovementClass = NavigationMovementClass.Wheeled,
            Movement =
                new GroundMovement(
                    maximumSpeed: 11.5f,
                    acceleration: 5.0f,
                    deceleration: 9.0f,
                    turnRateRadiansPerSecond: 1.7f,
                    radius: 2.3f,
                    stopRadius: 1.1f,
                    separationRadius: 6.5f,
                    obstacleLookAhead: 11.0f,
                    maximumSlopeDegrees: 24.0f,
                    heightOffset: 1.35f),
            VisualScale = new Vector3(3.1f, 2.7f, 7.4f),
            VisualId = 231,
            Roles = UnitRole.AirDefence,
            TargetClass = TargetClass.LightVehicle,
            MaximumHealth = 150.0,
            ArmorProfileId = ArmorIds.LightVehicle,
            WeaponId = WeaponIds.LauncherMissile,
            HasSeeker = true,
            HasGunMount = true,
            Setup = new WeaponSetup(ticks: 5 * FixedTickClock.DefaultTicksPerSecond, arcDegrees: 360.0f),
            LauncherRadar = new LauncherRadarSetup(LocatedFromMeters: 1_400.0f, LinkMeters: 400.0f, LinkFactor: 1.5f),
            VisualSensorRangeMeters = 160.0f,
            RadarDetectionRangeMeters = 1_000.0f,
            RadarIdentificationRangeMeters = 900.0f,
            RadarUpdateIntervalTicks = 1,
            RadarSeesOnlyAir = true,
            FuelCapacity = 120.0,
            AmmunitionCapacity = 120.0,
            FuelConsumptionPerMeter = 0.02,
            InitialFuelFraction = 0.6,
            InitialAmmunitionFraction = 1.0,
            SupplyPriority = BattlefieldSupplyPriority.High,
            TargetPriority = 75
        };

    private static UnitDefinition CreateMortarTeam() =>
        new()
        {
            Id = UnitIds.MortarTeam,
            RequiredTechnologyCapability = TechnologyCapabilityIds.FieldEngineering,
            Faction = FactionId,
            Key = "directorate.unit.mortar_team",
            DisplayName = "Mortar Team",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 130,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 38.0),
                new UnitResourceCost(ResourceIds.Electronics, 14.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0),
                new UnitResourceCost(ResourceIds.Ammunition, 48.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 5.6f,
                    acceleration: 7.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.5f,
                    radius: 0.9f,
                    stopRadius: 0.6f,
                    separationRadius: 2.4f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 210,
            Roles = UnitRole.Infantry | UnitRole.SupportWeapon,
            Soldiers = 3,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 70.0,
            ArmorProfileId = ArmorIds.Infantry,
            ArtilleryWeaponId = WeaponIds.Mortar,
            Setup = new WeaponSetup(ticks: 60, arcDegrees: 90.0f),
            VisualSensorRangeMeters = 150.0f,
            FuelCapacity = 8.0,
            AmmunitionCapacity = 48.0,
            FuelConsumptionPerMeter = 0.001,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 1.0,
            TargetPriority = 50
        };

    private static UnitDefinition CreateFieldMedic() =>
        new()
        {
            Id = UnitIds.FieldMedic,
            RequiredTechnologyCapability = TechnologyCapabilityIds.FieldEngineering,
            Faction = FactionId,
            Key = "directorate.unit.field_medic",
            DisplayName = "Field Medic",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 80,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 10.0),
                new UnitResourceCost(ResourceIds.Electronics, 12.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 7.2f,
                    acceleration: 9.0f,
                    deceleration: 11.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.6f,
                    radius: 0.8f,
                    stopRadius: 0.6f,
                    separationRadius: 2.0f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.4f, 1.8f, 1.4f),
            VisualId = 212,
            Roles = UnitRole.Infantry | UnitRole.Medic,
            Soldiers = 1,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 40.0,
            ArmorProfileId = ArmorIds.Infantry,
            VisualSensorRangeMeters = 100.0f,
            FuelCapacity = 8.0,
            AmmunitionCapacity = 1.0,
            FuelConsumptionPerMeter = 0.001,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.0,
            TargetPriority = 0
        };

    private static UnitDefinition CreateReconTeam() =>
        new()
        {
            Id = UnitIds.ReconTeam,
            Faction = FactionId,
            Key = "directorate.unit.recon_team",
            DisplayName = "Recon Team",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 110,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 28.0),
                new UnitResourceCost(ResourceIds.Electronics, 38.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0),
                new UnitResourceCost(ResourceIds.Ammunition, 27.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 7.6f,
                    acceleration: 9.0f,
                    deceleration: 11.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.6f,
                    radius: 0.8f,
                    stopRadius: 0.6f,
                    separationRadius: 2.2f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 221,
            Roles = UnitRole.Infantry | UnitRole.Scout | UnitRole.Observer,
            Soldiers = 2,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 50.0,
            ArmorProfileId = ArmorIds.Infantry,
            WeaponId = WeaponIds.ReconCarbine,
            VisualSensorRangeMeters = 220.0f,
            StillDetectionFactor = 0.5f,
            Observation = new ObservationSetup(Ticks: 80, ArcDegrees: 120.0f, RangeMeters: 360.0f),
            LaunchedDrone = UnitIds.ReconDrone,
            FuelCapacity = 10.0,
            AmmunitionCapacity = 36.0,
            FuelConsumptionPerMeter = 0.001,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.75,
            TargetPriority = 45
        };

    private static UnitDefinition CreateMarksmanTeam() =>
        new()
        {
            Id = UnitIds.MarksmanTeam,
            RequiredTechnologyCapability = TechnologyCapabilityIds.FieldEngineering,
            Faction = FactionId,
            Key = "directorate.unit.marksman_team",
            DisplayName = "Marksman Team",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 140,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 50.0),
                new UnitResourceCost(ResourceIds.Electronics, 37.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0),
                new UnitResourceCost(ResourceIds.Ammunition, 18.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 6.8f,
                    acceleration: 9.0f,
                    deceleration: 11.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.6f,
                    radius: 0.8f,
                    stopRadius: 0.6f,
                    separationRadius: 2.2f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 222,
            Roles = UnitRole.Infantry | UnitRole.Marksman,
            Soldiers = 2,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 45.0,
            ArmorProfileId = ArmorIds.Infantry,
            WeaponId = WeaponIds.MarksmanRifle,
            Setup = new WeaponSetup(ticks: 40, arcDegrees: 90.0f),
            VisualSensorRangeMeters = 165.0f,
            StillDetectionFactor = 0.6f,
            Observation = new ObservationSetup(Ticks: 40, ArcDegrees: 90.0f, RangeMeters: 330.0f, MarksTargets: false),
            FuelCapacity = 10.0,
            AmmunitionCapacity = 24.0,
            FuelConsumptionPerMeter = 0.001,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.75,
            TargetPriority = 45
        };

    private static UnitDefinition CreateAssaultSquad() =>
        new()
        {
            Id = UnitIds.AssaultSquad,
            RequiredTechnologyCapability = TechnologyCapabilityIds.MechanizedSystems,
            Faction = FactionId,
            Key = "directorate.unit.assault_squad",
            DisplayName = "Assault Squad",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 130,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 42.0),
                new UnitResourceCost(ResourceIds.Electronics, 9.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0),
                new UnitResourceCost(ResourceIds.Ammunition, 48.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 7.5f,
                    acceleration: 8.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.5f,
                    radius: 0.9f,
                    stopRadius: 0.6f,
                    separationRadius: 2.4f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 224,
            Roles = UnitRole.Infantry | UnitRole.LineInfantry | UnitRole.CloseAssault,
            Soldiers = 4,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 130.0,
            ArmorProfileId = ArmorIds.Infantry,
            WeaponId = WeaponIds.SubmachineGun,
            Assault = new AssaultKit(WeaponIds.HandGrenade, Skill: 1.75, StormDamage: 30, ChargeTicks: 100, ChargeDamage: 900, ChargeAmmunition: 10),
            VisualSensorRangeMeters = 150.0f,
            FuelCapacity = 10.0,
            AmmunitionCapacity = 96.0,
            FuelConsumptionPerMeter = 0.00125,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 45
        };

    private static UnitDefinition CreateReconDrone() =>
        new()
        {
            Id = UnitIds.ReconDrone,
            Faction = FactionId,
            Key = "directorate.unit.recon_drone",
            DisplayName = "Recon Drone",
            RequiredProductionCapability = UnitProductionCapability.Field,
            ProductionTicks = (uint)DroneLauncher.ReplacementTicks,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 6.0),
                new UnitResourceCost(ResourceIds.Electronics, 14.0)
            ],
            Link = new DroneLinkSetup(RangeMeters: 700.0f, FlightTicks: 90 * FixedTickClock.DefaultTicksPerSecond, MarksTargets: true),
            MovementClass = NavigationMovementClass.Infantry,
            // It never moves on the ground. The size still counts for clicks and hits.
            Movement =
                new GroundMovement(
                    maximumSpeed: 1.0f,
                    acceleration: 1.0f,
                    deceleration: 1.0f,
                    turnRateRadiansPerSecond: MathF.PI,
                    radius: 0.7f,
                    stopRadius: 0.5f,
                    separationRadius: 1.4f,
                    obstacleLookAhead: 1.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.4f),
            Flight =
                new AirMovement(
                    maximumSpeed: 18.0f,
                    minimumSpeed: 0.0f,
                    acceleration: 8.0f,
                    turnRateRadiansPerSecond: 2.6f,
                    climbRate: 9.0f,
                    radius: 0.7f,
                    separationMeters: 5.0f,
                    lowHeightMeters: 60.0f,
                    highHeightMeters: 110.0f,
                    fuelPerSecond: 0.0)
                { SightingRangeMeters = 120.0f },
            VisualScale = new Vector3(1.6f, 0.6f, 1.6f),
            VisualId = 240,
            Roles = UnitRole.Drone | UnitRole.Scout,
            TargetClass = TargetClass.Drone,
            MaximumHealth = 8.0,
            ArmorProfileId = ArmorIds.Drone,
            VisualSensorRangeMeters = 200.0f,
            TargetPriority = 15
        };

    private static UnitDefinition CreateDroneTeam() =>
        new()
        {
            Id = UnitIds.DroneTeam,
            RequiredTechnologyCapability = TechnologyCapabilityIds.UnmannedSystems,
            Faction = FactionId,
            Key = "directorate.unit.drone_team",
            DisplayName = "Drone Team",
            RequiredProductionCapability = UnitProductionCapability.Infantry,
            ProductionTicks = 150,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 34.0),
                new UnitResourceCost(ResourceIds.Electronics, 58.0),
                new UnitResourceCost(ResourceIds.Fuel, 5.0),
                new UnitResourceCost(ResourceIds.Ammunition, 48.0)
            ],
            MovementClass = NavigationMovementClass.Infantry,
            Movement =
                new GroundMovement(
                    maximumSpeed: 6.6f,
                    acceleration: 7.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: MathF.PI * 1.5f,
                    radius: 0.9f,
                    stopRadius: 0.6f,
                    separationRadius: 2.4f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.9f),
            VisualScale = new Vector3(1.8f, 1.8f, 1.8f),
            VisualId = 241,
            Roles = UnitRole.Infantry | UnitRole.SupportWeapon,
            Soldiers = 3,
            TargetClass = TargetClass.Infantry,
            MaximumHealth = 65.0,
            ArmorProfileId = ArmorIds.Infantry,
            WeaponId = WeaponIds.AttackDrone,
            LaunchedDrone = UnitIds.AttackDrone,
            AttackDrones = 4,
            VisualSensorRangeMeters = 180.0f,
            FuelCapacity = 9.0,
            AmmunitionCapacity = 48.0,
            FuelConsumptionPerMeter = 0.001,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 1.0,
            TargetPriority = 60
        };

    private static UnitDefinition CreateAttackDrone() =>
        new()
        {
            Id = UnitIds.AttackDrone,
            Faction = FactionId,
            Key = "directorate.unit.attack_drone",
            DisplayName = "Attack Drone",
            RequiredProductionCapability = UnitProductionCapability.Field,
            ProductionTicks = (uint)DroneLauncher.ReplacementTicks,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 4.0),
                new UnitResourceCost(ResourceIds.Electronics, 12.0)
            ],
            Link = new DroneLinkSetup(RangeMeters: 900.0f, FlightTicks: 60 * FixedTickClock.DefaultTicksPerSecond, MarksTargets: false),
            MovementClass = NavigationMovementClass.Infantry,
            // It never moves on the ground. The size still counts for clicks and hits.
            Movement =
                new GroundMovement(
                    maximumSpeed: 1.0f,
                    acceleration: 1.0f,
                    deceleration: 1.0f,
                    turnRateRadiansPerSecond: MathF.PI,
                    radius: 0.6f,
                    stopRadius: 0.5f,
                    separationRadius: 1.2f,
                    obstacleLookAhead: 1.0f,
                    maximumSlopeDegrees: 45.0f,
                    heightOffset: 0.4f),
            Flight =
                new AirMovement(
                    maximumSpeed: 26.0f,
                    minimumSpeed: 0.0f,
                    acceleration: 12.0f,
                    turnRateRadiansPerSecond: 3.0f,
                    climbRate: 10.0f,
                    radius: 0.6f,
                    separationMeters: 5.0f,
                    lowHeightMeters: 40.0f,
                    highHeightMeters: 80.0f,
                    fuelPerSecond: 0.0)
                { SightingRangeMeters = 130.0f, NoiseRangeMeters = StrikeDroneSystem.NoticeMeters },
            VisualScale = new Vector3(1.5f, 0.5f, 1.5f),
            VisualId = 242,
            Roles = UnitRole.Drone,
            TargetClass = TargetClass.Drone,
            MaximumHealth = 5.0,
            ArmorProfileId = ArmorIds.Drone,
            VisualSensorRangeMeters = 120.0f,
            TargetPriority = 55
        };

    private static UnitDefinition CreateTransportHelicopter() =>
        new()
        {
            Id = UnitIds.TransportHelicopter,
            RequiredTechnologyCapability = TechnologyCapabilityIds.RotorFlight,
            Faction = FactionId,
            Key = "directorate.unit.transport_helicopter",
            DisplayName = "Transport Helicopter",
            RequiredProductionCapability = UnitProductionCapability.Air,
            ProductionTicks = 280,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 220.0),
                new UnitResourceCost(ResourceIds.Electronics, 135.0),
                new UnitResourceCost(ResourceIds.Fuel, 160.0),
                new UnitResourceCost(ResourceIds.Ammunition, 50.0)
            ],
            MovementClass = NavigationMovementClass.Tracked,
            // It never moves on the ground. The size still counts for clicks and hits.
            Movement =
                new GroundMovement(
                    maximumSpeed: 1.0f,
                    acceleration: 1.0f,
                    deceleration: 1.0f,
                    turnRateRadiansPerSecond: MathF.PI,
                    radius: 3.0f,
                    stopRadius: 1.0f,
                    separationRadius: 7.0f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 20.0f,
                    heightOffset: 2.4f),
            Flight =
                new AirMovement(
                    maximumSpeed: 32.0f,
                    minimumSpeed: 0.0f,
                    acceleration: 7.0f,
                    turnRateRadiansPerSecond: 1.4f,
                    climbRate: 12.0f,
                    radius: 6.0f,
                    separationMeters: 20.0f,
                    lowHeightMeters: 45.0f,
                    highHeightMeters: 110.0f,
                    fuelPerSecond: 0.5)
                { NoiseRangeMeters = 420.0f },
            VisualScale = new Vector3(14.6f, 4.8f, 17.0f),
            VisualId = 244,
            Roles = UnitRole.Helicopter,
            TargetClass = TargetClass.Helicopter,
            MaximumHealth = 300.0,
            ArmorProfileId = ArmorIds.TransportHelicopter,
            WeaponId = WeaponIds.DoorGuns,
            PassengerCapacity = 4,
            Flares = 6,
            VisualSensorRangeMeters = 200.0f,
            FuelCapacity = 220.0,
            AmmunitionCapacity = 90.0,
            FuelConsumptionPerMeter = 0.0,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 80
        };

    private static UnitDefinition CreateFighter() =>
        new()
        {
            Id = UnitIds.Fighter,
            RequiredTechnologyCapability = TechnologyCapabilityIds.JetPower,
            Faction = FactionId,
            Key = "directorate.unit.fighter",
            DisplayName = "Fighter",
            RequiredProductionCapability = UnitProductionCapability.Runway,
            ProductionTicks = 460,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 385.0),
                new UnitResourceCost(ResourceIds.Electronics, 310.0),
                new UnitResourceCost(ResourceIds.Fuel, 160.0),
                new UnitResourceCost(ResourceIds.Ammunition, 115.0)
            ],
            MovementClass = NavigationMovementClass.Tracked,
            // It never drives across the map. The size still counts for clicks and hits.
            Movement =
                new GroundMovement(
                    maximumSpeed: 1.0f,
                    acceleration: 1.0f,
                    deceleration: 1.0f,
                    turnRateRadiansPerSecond: MathF.PI,
                    radius: 3.0f,
                    stopRadius: 1.0f,
                    separationRadius: 8.0f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 20.0f,
                    heightOffset: 2.2f),
            Flight =
                new AirMovement(
                    maximumSpeed: 120.0f,
                    minimumSpeed: 62.0f,
                    acceleration: 20.0f,
                    turnRateRadiansPerSecond: 0.75f,
                    climbRate: 40.0f,
                    radius: 7.0f,
                    separationMeters: 24.0f,
                    lowHeightMeters: 70.0f,
                    highHeightMeters: 190.0f,
                    fuelPerSecond: 1.0)
                { NoiseRangeMeters = 700.0f },
            VisualScale = new Vector3(10.4f, 4.4f, 15.8f),
            VisualId = 247,
            HasSeeker = true,
            Roles = UnitRole.Aircraft,
            TargetClass = TargetClass.Aircraft,
            MaximumHealth = 260.0,
            ArmorProfileId = ArmorIds.Fighter,
            WeaponId = WeaponIds.FighterMissile,
            Fighter = new FighterArms(WeaponIds.FighterMissile, WeaponIds.FighterGun),
            Flares = 1,
            ServiceSeconds = 45.0,
            VisualSensorRangeMeters = 450.0f,
            // Six minutes in the air.
            FuelCapacity = 360.0,
            // Six missiles and 200 rounds.
            AmmunitionCapacity = 110.0,
            FuelConsumptionPerMeter = 0.0,
            InitialFuelFraction = 0.4,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 100
        };

    private static UnitDefinition CreateGroundAttackAircraft() =>
        new()
        {
            Id = UnitIds.GroundAttackAircraft,
            RequiredTechnologyCapability = TechnologyCapabilityIds.JetPower,
            Faction = FactionId,
            Key = "directorate.unit.ground_attack_aircraft",
            DisplayName = "Ground-Attack Aircraft",
            RequiredProductionCapability = UnitProductionCapability.Runway,
            ProductionTicks = 520,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 480.0),
                new UnitResourceCost(ResourceIds.Electronics, 320.0),
                new UnitResourceCost(ResourceIds.Fuel, 190.0),
                new UnitResourceCost(ResourceIds.Ammunition, 140.0)
            ],
            MovementClass = NavigationMovementClass.Tracked,
            // It never drives across the map. The size still counts for clicks and hits.
            Movement =
                new GroundMovement(
                    maximumSpeed: 1.0f,
                    acceleration: 1.0f,
                    deceleration: 1.0f,
                    turnRateRadiansPerSecond: MathF.PI,
                    radius: 3.0f,
                    stopRadius: 1.0f,
                    separationRadius: 8.0f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 20.0f,
                    heightOffset: 2.2f),
            Flight =
                new AirMovement(
                    maximumSpeed: 85.0f,
                    minimumSpeed: 45.0f,
                    acceleration: 12.0f,
                    turnRateRadiansPerSecond: 0.6f,
                    climbRate: 24.0f,
                    radius: 7.0f,
                    separationMeters: 24.0f,
                    lowHeightMeters: 50.0f,
                    highHeightMeters: 130.0f,
                    fuelPerSecond: 1.0)
                { NoiseRangeMeters = 620.0f },
            VisualScale = new Vector3(15.6f, 4.4f, 15.2f),
            VisualId = 246,
            Roles = UnitRole.Aircraft,
            TargetClass = TargetClass.Aircraft,
            MaximumHealth = 420.0,
            ArmorProfileId = ArmorIds.GroundAttackAircraft,
            WeaponId = WeaponIds.AircraftCannon,
            Loads = new AircraftLoads(WeaponIds.Bomb, WeaponIds.SmallBomb, WeaponIds.AircraftRocket),
            ServiceSeconds = 70.0,
            VisualSensorRangeMeters = 300.0f,
            FuelCapacity = 260.0,
            // One load below the wings and 300 rounds.
            AmmunitionCapacity = 130.0,
            FuelConsumptionPerMeter = 0.0,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 95
        };

    private static UnitDefinition CreateGunship() =>
        new()
        {
            Id = UnitIds.Gunship,
            RequiredTechnologyCapability = TechnologyCapabilityIds.AirAssault,
            Faction = FactionId,
            Key = "directorate.unit.gunship",
            DisplayName = "Gunship",
            RequiredProductionCapability = UnitProductionCapability.Air,
            ProductionTicks = 420,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 380.0),
                new UnitResourceCost(ResourceIds.Electronics, 250.0),
                new UnitResourceCost(ResourceIds.Fuel, 130.0),
                new UnitResourceCost(ResourceIds.Ammunition, 130.0)
            ],
            MovementClass = NavigationMovementClass.Tracked,
            // It never moves on the ground. The size still counts for clicks and hits.
            Movement =
                new GroundMovement(
                    maximumSpeed: 1.0f,
                    acceleration: 1.0f,
                    deceleration: 1.0f,
                    turnRateRadiansPerSecond: MathF.PI,
                    radius: 2.6f,
                    stopRadius: 1.0f,
                    separationRadius: 7.0f,
                    obstacleLookAhead: 4.0f,
                    maximumSlopeDegrees: 20.0f,
                    heightOffset: 2.1f),
            Flight =
                new AirMovement(
                    maximumSpeed: 38.0f,
                    minimumSpeed: 0.0f,
                    acceleration: 9.0f,
                    turnRateRadiansPerSecond: 1.6f,
                    climbRate: 14.0f,
                    radius: 6.0f,
                    separationMeters: 20.0f,
                    lowHeightMeters: 45.0f,
                    highHeightMeters: 110.0f,
                    fuelPerSecond: 0.55)
                { NoiseRangeMeters = 420.0f },
            VisualScale = new Vector3(12.8f, 4.2f, 15.6f),
            VisualId = 245,
            Roles = UnitRole.Helicopter,
            TargetClass = TargetClass.Helicopter,
            MaximumHealth = 340.0,
            ArmorProfileId = ArmorIds.Gunship,
            WeaponId = WeaponIds.AirMissile,
            Arms = new GunshipArms(WeaponIds.AirMissile, WeaponIds.Rockets, WeaponIds.NoseGun),
            SteersMissiles = true,
            Flares = 6,
            VisualSensorRangeMeters = 260.0f,
            FuelCapacity = 220.0,
            // Eight missiles, 24 rockets and 300 rounds.
            AmmunitionCapacity = 174.0,
            FuelConsumptionPerMeter = 0.0,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 90
        };

    private static UnitDefinition CreateJammingVehicle() =>
        new()
        {
            Id = UnitIds.JammingVehicle,
            RequiredTechnologyCapability = TechnologyCapabilityIds.UnmannedSystems,
            Faction = FactionId,
            Key = "directorate.unit.jamming_vehicle",
            DisplayName = "Jamming Vehicle",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            ProductionTicks = 160,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 60.0),
                new UnitResourceCost(ResourceIds.Electronics, 70.0),
                new UnitResourceCost(ResourceIds.Fuel, 60.0),
                new UnitResourceCost(ResourceIds.Ammunition, 8.0)
            ],
            Jammer = new JammerSetup(RadiusMeters: 220.0f, SwitchTicks: 2 * FixedTickClock.DefaultTicksPerSecond, LocatedFromMeters: 600.0f, FuelPerSecond: 0.15),
            MovementClass = NavigationMovementClass.Wheeled,
            Movement =
                new GroundMovement(
                    maximumSpeed: 14.0f,
                    acceleration: 7.0f,
                    deceleration: 11.0f,
                    turnRateRadiansPerSecond: 2.4f,
                    radius: 1.8f,
                    stopRadius: 0.9f,
                    separationRadius: 5.0f,
                    obstacleLookAhead: 9.0f,
                    maximumSlopeDegrees: 24.0f,
                    heightOffset: 1.2f),
            VisualScale = new Vector3(3.0f, 2.4f, 5.2f),
            VisualId = 243,
            Roles = UnitRole.Jammer,
            TargetClass = TargetClass.LightVehicle,
            MaximumHealth = 140.0,
            ArmorProfileId = ArmorIds.LightVehicle,
            VisualSensorRangeMeters = 200.0f,
            FuelCapacity = 100.0,
            // Only for the smoke.
            AmmunitionCapacity = 8.0,
            SmokeCharges = 1,
            FuelConsumptionPerMeter = 0.01875,
            InitialFuelFraction = 0.6,
            SupplyPriority = BattlefieldSupplyPriority.High,
            TargetPriority = 60
        };

    private static UnitDefinition CreateScoutVehicle() =>
        new()
        {
            Id = UnitIds.ScoutVehicle,
            Faction = FactionId,
            Key = "directorate.unit.scout_vehicle",
            DisplayName = "Scout Vehicle",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            ProductionTicks = 120,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 70.0),
                new UnitResourceCost(ResourceIds.Electronics, 24.0),
                new UnitResourceCost(ResourceIds.Fuel, 60.0),
                new UnitResourceCost(ResourceIds.Ammunition, 40.0)
            ],
            MovementClass = NavigationMovementClass.Wheeled,
            Movement =
                new GroundMovement(
                    maximumSpeed: 18.0f,
                    acceleration: 9.0f,
                    deceleration: 12.0f,
                    turnRateRadiansPerSecond: 2.8f,
                    radius: 1.7f,
                    stopRadius: 0.9f,
                    separationRadius: 5.0f,
                    obstacleLookAhead: 9.0f,
                    maximumSlopeDegrees: 24.0f,
                    heightOffset: 1.2f),
            VisualScale = new Vector3(3.0f, 2.4f, 5.2f),
            VisualId = 203,
            Roles = UnitRole.Scout,
            TargetClass = TargetClass.LightVehicle,
            MaximumHealth = 160.0,
            ArmorProfileId = ArmorIds.LightVehicle,
            WeaponId = WeaponIds.ScoutAutocannon,
            VisualSensorRangeMeters = 320.0f,
            RadarDetectionRangeMeters = 380.0f,
            RadarIdentificationRangeMeters = 130.0f,
            RadarUpdateIntervalTicks = 2,
            FuelCapacity = 100.0,
            AmmunitionCapacity = 80.0,
            SmokeCharges = 2,
            FuelConsumptionPerMeter = 0.01875,
            InitialFuelFraction = 0.6,
            InitialAmmunitionFraction = 0.5,
            SupplyPriority = BattlefieldSupplyPriority.High,
            TargetPriority = 55
        };

    private static UnitDefinition CreatePatrolVehicle() =>
        new()
        {
            Id = UnitIds.PatrolVehicle,
            Faction = FactionId,
            Key = "directorate.unit.patrol_vehicle",
            DisplayName = "Patrol Vehicle",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            ProductionTicks = 90,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 50.0),
                new UnitResourceCost(ResourceIds.Electronics, 16.0),
                new UnitResourceCost(ResourceIds.Fuel, 42.0),
                new UnitResourceCost(ResourceIds.Ammunition, 28.0)
            ],
            MovementClass = NavigationMovementClass.Wheeled,
            Movement =
                new GroundMovement(
                    maximumSpeed: 21.0f,
                    acceleration: 10.0f,
                    deceleration: 13.0f,
                    turnRateRadiansPerSecond: 3.0f,
                    radius: 1.5f,
                    stopRadius: 0.9f,
                    separationRadius: 4.6f,
                    obstacleLookAhead: 9.0f,
                    maximumSlopeDegrees: 24.0f,
                    heightOffset: 1.0f),
            VisualScale = new Vector3(2.4f, 2.0f, 4.6f),
            VisualId = 223,
            Roles = UnitRole.TroopCarrier | UnitRole.Raider,
            TargetClass = TargetClass.LightVehicle,
            // One hit of a tank gun is more than it survives.
            MaximumHealth = 110.0,
            ArmorProfileId = ArmorIds.LightVehicle,
            WeaponId = WeaponIds.PatrolMachineGun,
            PassengerCapacity = 1,
            PassengerFire = 0.5f,
            VisualSensorRangeMeters = 220.0f,
            FuelCapacity = 84.0,
            AmmunitionCapacity = 56.0,
            FuelConsumptionPerMeter = 0.0125,
            InitialFuelFraction = 0.5,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 50
        };

    private static UnitDefinition CreateTroopTruck() =>
        new()
        {
            Id = UnitIds.TroopTruck,
            Faction = FactionId,
            Key = "directorate.unit.troop_truck",
            DisplayName = "Troop Truck",
            RequiredProductionCapability = UnitProductionCapability.Logistics,
            ProductionTicks = 90,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 50.0),
                new UnitResourceCost(ResourceIds.Electronics, 10.0),
                new UnitResourceCost(ResourceIds.Fuel, 110.0)
            ],
            MovementClass = NavigationMovementClass.Wheeled,
            Movement =
                new GroundMovement(
                    maximumSpeed: 20.0f,
                    acceleration: 7.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: 2.5f,
                    radius: 1.9f,
                    stopRadius: 1.0f,
                    separationRadius: 5.5f,
                    obstacleLookAhead: 8.0f,
                    maximumSlopeDegrees: 24.0f,
                    heightOffset: 1.1f),
            OffRoadSlowdown = 0.35f,
            VisualScale = new Vector3(3.2f, 2.4f, 6.4f),
            VisualId = 225,
            Roles = UnitRole.TroopCarrier | UnitRole.TroopTruck,
            TargetClass = TargetClass.LightVehicle,
            MaximumHealth = 140.0,
            ArmorProfileId = ArmorIds.LogisticsVehicle,
            PassengerCapacity = 4,
            VisualSensorRangeMeters = 170.0f,
            FuelCapacity = 120.0,
            AmmunitionCapacity = 1.0,
            FuelConsumptionPerMeter = 0.0025,
            InitialFuelFraction = 0.9,
            InitialAmmunitionFraction = 0.0,
            TargetPriority = 45
        };

    private static UnitDefinition CreateArmouredCarrier() =>
        new()
        {
            Id = UnitIds.ArmouredCarrier,
            Faction = FactionId,
            Key = "directorate.unit.armoured_carrier",
            DisplayName = "Armoured Carrier",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            RequiredTechnologyCapability = TechnologyCapabilityIds.FieldEngineering,
            ProductionTicks = 130,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 96.0),
                new UnitResourceCost(ResourceIds.Electronics, 18.0),
                new UnitResourceCost(ResourceIds.Fuel, 55.0),
                new UnitResourceCost(ResourceIds.Ammunition, 40.0)
            ],
            MovementClass = NavigationMovementClass.Wheeled,
            Movement =
                new GroundMovement(
                    maximumSpeed: 15.0f,
                    acceleration: 6.5f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: 2.1f,
                    radius: 2.1f,
                    stopRadius: 1.0f,
                    separationRadius: 5.8f,
                    obstacleLookAhead: 10.0f,
                    maximumSlopeDegrees: 28.0f,
                    heightOffset: 1.35f),
            OffRoadSlowdown = 0.15f,
            VisualScale = new Vector3(3.2f, 2.7f, 7.4f),
            VisualId = 226,
            Roles = UnitRole.TroopCarrier,
            TargetClass = TargetClass.ArmoredVehicle,
            // One hit of an anti-tank missile is more than it survives.
            MaximumHealth = 260.0,
            ArmorProfileId = ArmorIds.ArmouredCarrier,
            WeaponId = WeaponIds.HeavyMachineGun,
            PassengerCapacity = 3,
            SideDoors = true,
            VisualSensorRangeMeters = 220.0f,
            FuelCapacity = 120.0,
            AmmunitionCapacity = 80.0,
            SmokeCharges = 1,
            FuelConsumptionPerMeter = 0.015,
            InitialFuelFraction = 0.45,
            InitialAmmunitionFraction = 0.5,
            TargetPriority = 60
        };

    private static UnitDefinition CreateMissileCarrier() =>
        new()
        {
            Id = UnitIds.MissileCarrier,
            Faction = FactionId,
            Key = "directorate.unit.missile_carrier",
            DisplayName = "Missile Carrier",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            RequiredTechnologyCapability = TechnologyCapabilityIds.MechanizedSystems,
            ProductionTicks = 140,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 62.0),
                new UnitResourceCost(ResourceIds.Electronics, 44.0),
                new UnitResourceCost(ResourceIds.Fuel, 30.0),
                new UnitResourceCost(ResourceIds.Ammunition, 80.0)
            ],
            MovementClass = NavigationMovementClass.Wheeled,
            Movement =
                new GroundMovement(
                    maximumSpeed: 15.0f,
                    acceleration: 7.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: 2.3f,
                    radius: 1.7f,
                    stopRadius: 1.0f,
                    separationRadius: 5.0f,
                    obstacleLookAhead: 9.0f,
                    maximumSlopeDegrees: 30.0f,
                    heightOffset: 1.1f),
            VisualScale = new Vector3(2.6f, 2.2f, 5.4f),
            VisualId = 227,
            Roles = UnitRole.TankHunter,
            TargetClass = TargetClass.LightVehicle,
            MaximumHealth = 190.0,
            ArmorProfileId = ArmorIds.LightVehicle,
            WeaponId = WeaponIds.VehicleMissile,
            // It stands, but its launcher turns to every side.
            Setup = new WeaponSetup(ticks: 15, arcDegrees: 360.0f),
            HasGunMount = true,
            SteersMissiles = true,
            ChangesPosition = true,
            // Its mast sees a battle tank before the tank sees it.
            VisualSensorRangeMeters = 310.0f,
            FuelCapacity = 100.0,
            AmmunitionCapacity = 80.0,
            FuelConsumptionPerMeter = 0.0125,
            InitialFuelFraction = 0.3,
            InitialAmmunitionFraction = 1.0,
            TargetPriority = 65
        };

    private static UnitDefinition CreateInfantryFightingVehicle() =>
        new()
        {
            Id = UnitIds.InfantryFightingVehicle,
            Faction = FactionId,
            Key = "directorate.unit.infantry_fighting_vehicle",
            DisplayName = "Infantry Fighting Vehicle",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            ProductionTicks = 180,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 190.0),
                new UnitResourceCost(ResourceIds.Electronics, 46.0),
                new UnitResourceCost(ResourceIds.Fuel, 90.0),
                new UnitResourceCost(ResourceIds.Ammunition, 90.0)
            ],
            MovementClass = NavigationMovementClass.Tracked,
            Movement =
                new GroundMovement(
                    maximumSpeed: 13.5f,
                    acceleration: 6.0f,
                    deceleration: 9.0f,
                    turnRateRadiansPerSecond: 1.9f,
                    radius: 2.2f,
                    stopRadius: 1.1f,
                    separationRadius: 6.0f,
                    obstacleLookAhead: 10.0f,
                    maximumSlopeDegrees: 35.0f,
                    heightOffset: 1.45f),
            VisualScale = new Vector3(3.6f, 2.9f, 6.8f),
            VisualId = 211,
            Roles = UnitRole.TroopCarrier,
            TargetClass = TargetClass.ArmoredVehicle,
            // One hit by an anti-tank missile destroys it.
            MaximumHealth = 245.0,
            ArmorProfileId = ArmorIds.InfantryFightingVehicle,
            WeaponId = WeaponIds.InfantryAutocannon,
            VisualSensorRangeMeters = 230.0f,
            FuelCapacity = 140.0,
            AmmunitionCapacity = 180.0,
            SmokeCharges = 2,
            PassengerCapacity = 2,
            ReplacementStock = [new UnitResourceCost(ResourceIds.Steel, 24.0), new UnitResourceCost(ResourceIds.Electronics, 6.0)],
            FuelConsumptionPerMeter = 0.01875,
            InitialFuelFraction = 0.6,
            InitialAmmunitionFraction = 0.5,
            SupplyPriority = BattlefieldSupplyPriority.High,
            TargetPriority = 70
        };

    private static UnitDefinition CreateFlakTank() =>
        new()
        {
            Id = UnitIds.FlakTank,
            Faction = FactionId,
            Key = "directorate.unit.flak_tank",
            DisplayName = "Flak Tank",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            RequiredTechnologyCapability = TechnologyCapabilityIds.FieldEngineering,
            ProductionTicks = 170,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 132.0),
                new UnitResourceCost(ResourceIds.Electronics, 48.0),
                new UnitResourceCost(ResourceIds.Fuel, 84.0),
                new UnitResourceCost(ResourceIds.Ammunition, 80.0)
            ],
            MovementClass = NavigationMovementClass.Tracked,
            Movement =
                new GroundMovement(
                    maximumSpeed: 12.5f,
                    acceleration: 5.5f,
                    deceleration: 8.5f,
                    turnRateRadiansPerSecond: 1.8f,
                    radius: 2.3f,
                    stopRadius: 1.1f,
                    separationRadius: 6.0f,
                    obstacleLookAhead: 10.0f,
                    maximumSlopeDegrees: 34.0f,
                    heightOffset: 1.45f),
            VisualScale = new Vector3(3.6f, 3.2f, 6.8f),
            VisualId = 220,
            Roles = UnitRole.AirDefence,
            TargetClass = TargetClass.ArmoredVehicle,
            MaximumHealth = 280.0,
            ArmorProfileId = ArmorIds.FlakTank,
            WeaponId = WeaponIds.TwinFlak,
            HasGunMount = true,
            VisualSensorRangeMeters = 220.0f,
            RadarDetectionRangeMeters = 500.0f,
            RadarIdentificationRangeMeters = 400.0f,
            RadarUpdateIntervalTicks = 1,
            RadarSeesOnlyAir = true,
            FuelCapacity = 140.0,
            AmmunitionCapacity = 240.0,
            SmokeCharges = 2,
            FuelConsumptionPerMeter = 0.02,
            InitialFuelFraction = 0.6,
            InitialAmmunitionFraction = 1.0 / 3.0,
            SupplyPriority = BattlefieldSupplyPriority.High,
            TargetPriority = 75
        };

    private static UnitDefinition CreateMainBattleTank() =>
        new()
        {
            Id = UnitIds.MainBattleTank,
            Faction = FactionId,
            Key = "directorate.unit.main_battle_tank",
            DisplayName = "Main Battle Tank",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            ProductionTicks = 220,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 210.0),
                new UnitResourceCost(ResourceIds.Electronics, 65.0),
                new UnitResourceCost(ResourceIds.Fuel, 108.0),
                new UnitResourceCost(ResourceIds.Ammunition, 20.0)
            ],
            MovementClass = NavigationMovementClass.Tracked,
            Movement =
                new GroundMovement(
                    maximumSpeed: 10.5f,
                    acceleration: 5.0f,
                    deceleration: 8.0f,
                    turnRateRadiansPerSecond: 1.65f,
                    radius: 2.4f,
                    stopRadius: 1.2f,
                    separationRadius: 6.5f,
                    obstacleLookAhead: 10.0f,
                    maximumSlopeDegrees: 35.0f,
                    heightOffset: 1.5f),
            VisualScale = new Vector3(4.0f, 3.0f, 7.2f),
            VisualId = 204,
            Roles = UnitRole.BattleTank,
            TargetClass = TargetClass.ArmoredVehicle,
            MaximumHealth = 560.0,
            ArmorProfileId = ArmorIds.MainBattleTank,
            WeaponId = WeaponIds.MainBattleCannon,
            VisualSensorRangeMeters = 250.0f,
            FuelCapacity = 180.0,
            AmmunitionCapacity = 40.0,
            SmokeCharges = 2,
            FuelConsumptionPerMeter = 0.045,
            InitialFuelFraction = 0.6,
            InitialAmmunitionFraction = 0.5,
            SupplyPriority = BattlefieldSupplyPriority.High,
            TargetPriority = 75
        };

    private static UnitDefinition CreateLightTank() =>
        new()
        {
            Id = UnitIds.LightTank,
            Faction = FactionId,
            Key = "directorate.unit.light_tank",
            DisplayName = "Light Tank",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            RequiredTechnologyCapability = TechnologyCapabilityIds.FieldEngineering,
            ProductionTicks = 150,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 124.0),
                new UnitResourceCost(ResourceIds.Electronics, 36.0),
                new UnitResourceCost(ResourceIds.Fuel, 64.0),
                new UnitResourceCost(ResourceIds.Ammunition, 19.0)
            ],
            MovementClass = NavigationMovementClass.Tracked,
            Movement =
                new GroundMovement(
                    maximumSpeed: 15.0f,
                    acceleration: 7.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: 2.2f,
                    radius: 2.0f,
                    stopRadius: 1.1f,
                    separationRadius: 5.6f,
                    obstacleLookAhead: 10.0f,
                    maximumSlopeDegrees: 35.0f,
                    heightOffset: 1.3f),
            VisualScale = new Vector3(3.0f, 2.5f, 5.8f),
            VisualId = 228,
            Roles = UnitRole.BattleTank | UnitRole.Raider,
            TargetClass = TargetClass.ArmoredVehicle,
            MaximumHealth = 320.0,
            ArmorProfileId = ArmorIds.LightTank,
            WeaponId = WeaponIds.LightCannon,
            // It aims while it drives and loses little time by it.
            DrivingFire = 0.85f,
            VisualSensorRangeMeters = 260.0f,
            FuelCapacity = 140.0,
            AmmunitionCapacity = 38.0,
            SmokeCharges = 2,
            FuelConsumptionPerMeter = 0.0275,
            InitialFuelFraction = 0.45,
            InitialAmmunitionFraction = 0.5,
            SupplyPriority = BattlefieldSupplyPriority.High,
            TargetPriority = 65
        };

    private static UnitDefinition CreateAssaultTank() =>
        new()
        {
            Id = UnitIds.AssaultTank,
            Faction = FactionId,
            Key = "directorate.unit.assault_tank",
            DisplayName = "Assault Tank",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            RequiredTechnologyCapability = TechnologyCapabilityIds.HeavyArmour,
            ProductionTicks = 560,
            // 2.6 times the price of a Main Battle Tank.
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 546.0),
                new UnitResourceCost(ResourceIds.Electronics, 169.0),
                new UnitResourceCost(ResourceIds.Fuel, 281.0),
                new UnitResourceCost(ResourceIds.Ammunition, 52.0)
            ],
            MovementClass = NavigationMovementClass.Heavy,
            Movement =
                new GroundMovement(
                    maximumSpeed: 7.0f,
                    acceleration: 2.5f,
                    deceleration: 6.0f,
                    turnRateRadiansPerSecond: 0.7f,
                    radius: 3.0f,
                    stopRadius: 1.6f,
                    separationRadius: 8.0f,
                    obstacleLookAhead: 12.0f,
                    maximumSlopeDegrees: 30.0f,
                    heightOffset: 1.7f),
            VisualScale = new Vector3(4.6f, 3.4f, 9.0f),
            VisualId = 229,
            Roles = UnitRole.BattleTank | UnitRole.Breacher,
            TargetClass = TargetClass.ArmoredVehicle,
            MaximumHealth = 1100.0,
            ArmorProfileId = ArmorIds.AssaultTank,
            WeaponId = WeaponIds.HeavyCannon,
            HasGunMount = true,
            SecondWeaponId = WeaponIds.TurretMachineGun,
            HasMineRoller = true,
            RepairFactor = 2.0f,
            VisualSensorRangeMeters = 230.0f,
            FuelCapacity = 260.0,
            AmmunitionCapacity = 60.0,
            SmokeCharges = 2,
            FuelConsumptionPerMeter = 0.1125,
            InitialFuelFraction = 0.6,
            InitialAmmunitionFraction = 0.5,
            SupplyPriority = BattlefieldSupplyPriority.High,
            TargetPriority = 90
        };

    private static UnitDefinition CreateMobileArtillery() =>
        new()
        {
            Id = UnitIds.MobileArtillery,
            RequiredTechnologyCapability = TechnologyCapabilityIds.MechanizedSystems,
            Faction = FactionId,
            Key = "directorate.unit.mobile_artillery",
            DisplayName = "Mobile Artillery",
            RequiredProductionCapability = UnitProductionCapability.Vehicle,
            ProductionTicks = 200,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 150.0),
                new UnitResourceCost(ResourceIds.Electronics, 55.0),
                new UnitResourceCost(ResourceIds.Fuel, 90.0),
                new UnitResourceCost(ResourceIds.Ammunition, 18.0)
            ],
            MovementClass = NavigationMovementClass.Tracked,
            Movement =
                new GroundMovement(
                    maximumSpeed: 9.0f,
                    acceleration: 4.5f,
                    deceleration: 7.0f,
                    turnRateRadiansPerSecond: 1.55f,
                    radius: 2.2f,
                    stopRadius: 1.2f,
                    separationRadius: 6.0f,
                    obstacleLookAhead: 9.0f,
                    maximumSlopeDegrees: 32.0f,
                    heightOffset: 1.4f),
            VisualScale = new Vector3(3.8f, 3.2f, 7.5f),
            VisualId = 205,
            Roles = UnitRole.Artillery,
            TargetClass = TargetClass.ArmoredVehicle,
            MaximumHealth = 310.0,
            ArmorProfileId = ArmorIds.MobileArtillery,
            ArtilleryWeaponId = WeaponIds.MobileArtillery,
            VisualSensorRangeMeters = 210.0f,
            FuelCapacity = 150.0,
            AmmunitionCapacity = 36.0,
            FuelConsumptionPerMeter = 0.0375,
            InitialFuelFraction = 0.6,
            InitialAmmunitionFraction = 0.5,
            SupplyPriority = BattlefieldSupplyPriority.High,
            TargetPriority = 80
        };

    private static UnitDefinition CreateCargoTruck() =>
        new()
        {
            Id = UnitIds.CargoTruck,
            Faction = FactionId,
            Key = "directorate.unit.cargo_truck",
            DisplayName = "Cargo Truck",
            RequiredProductionCapability = UnitProductionCapability.Logistics,
            ProductionTicks = 100,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 55.0),
                new UnitResourceCost(ResourceIds.Electronics, 12.0),
                new UnitResourceCost(ResourceIds.Fuel, 120.0)
            ],
            MovementClass = NavigationMovementClass.Wheeled,
            Movement =
                new GroundMovement(
                    maximumSpeed: 14.5f,
                    acceleration: 7.0f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: 2.5f,
                    radius: 1.9f,
                    stopRadius: 1.0f,
                    separationRadius: 5.5f,
                    obstacleLookAhead: 8.0f,
                    maximumSlopeDegrees: 24.0f,
                    heightOffset: 1.1f),
            VisualScale = new Vector3(3.2f, 2.4f, 6.4f),
            VisualId = 206,
            Roles = UnitRole.CargoTruck,
            TargetClass = TargetClass.LightVehicle,
            MaximumHealth = 145.0,
            ArmorProfileId = ArmorIds.LogisticsVehicle,
            VisualSensorRangeMeters = 170.0f,
            FuelCapacity = 120.0,
            AmmunitionCapacity = 1.0,
            FuelConsumptionPerMeter = 0.005,
            InitialFuelFraction = 1.0,
            InitialAmmunitionFraction = 0.0,
            CargoCapacity = 220.0,
            AutomaticResupply = true,
            SupplyPriority = BattlefieldSupplyPriority.Critical,
            TargetPriority = 30
        };

    private static UnitDefinition CreateSupplyTruck() =>
        new()
        {
            Id = UnitIds.SupplyTruck,
            Faction = FactionId,
            Key = "directorate.unit.supply_truck",
            DisplayName = "Supply Truck",
            RequiredProductionCapability = UnitProductionCapability.Logistics,
            ProductionTicks = 115,
            Costs =
            [
                new UnitResourceCost(ResourceIds.Steel, 65.0),
                new UnitResourceCost(ResourceIds.Electronics, 18.0),
                new UnitResourceCost(ResourceIds.Fuel, 120.0)
            ],
            MovementClass = NavigationMovementClass.Wheeled,
            Movement =
                new GroundMovement(
                    maximumSpeed: 13.0f,
                    acceleration: 6.5f,
                    deceleration: 10.0f,
                    turnRateRadiansPerSecond: 2.35f,
                    radius: 2.0f,
                    stopRadius: 1.0f,
                    separationRadius: 5.8f,
                    obstacleLookAhead: 8.0f,
                    maximumSlopeDegrees: 24.0f,
                    heightOffset: 1.1f),
            VisualScale = new Vector3(3.4f, 2.5f, 6.8f),
            VisualId = 207,
            Roles = UnitRole.SupplyTruck,
            TargetClass = TargetClass.LightVehicle,
            MaximumHealth = 155.0,
            ArmorProfileId = ArmorIds.LogisticsVehicle,
            VisualSensorRangeMeters = 180.0f,
            FuelCapacity = 120.0,
            AmmunitionCapacity = 1.0,
            FuelConsumptionPerMeter = 0.0055,
            InitialFuelFraction = 1.0,
            InitialAmmunitionFraction = 0.0,
            CargoCapacity = 240.0,
            IsSupplyTruck = true,
            SupplyFuelTarget = 110.0,
            SupplyAmmunitionTarget = 120.0,
            SupplyLoadRangeMeters = 12.0f,
            SupplyRangeMeters = 18.0f,
            AutomaticResupply = false,
            SupplyPriority = BattlefieldSupplyPriority.Critical,
            TargetPriority = 35
        };
}
