using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Game;

public readonly record struct UnitIdentity(
    UnitId UnitId,
    FactionId ContentFaction)
{
    /// <summary>Copied from the definition, so that rules need no catalog to ask for it.</summary>
    public UnitRole Roles { get; init; } = UnitRoles.Of(UnitId);

    public byte Soldiers { get; init; } = UnitRoles.SoldiersOf(UnitId);
}

public sealed class UnitFactory
{
    private readonly EntityRegistry _entities;
    private readonly InventoryStore _inventories;
    private readonly CargoTransportSystem _cargoTransport;
    private readonly ITerrainQuery? _terrain;
    public SettlementBuildingState? SettlementBuildings { get; set; }

    public UnitFactory(
        EntityRegistry entities,
        InventoryStore inventories,
        CargoTransportSystem cargoTransport, ITerrainQuery? terrain = null)
    {
        _entities = entities ??
            throw new ArgumentNullException(nameof(entities));
        _inventories = inventories ??
            throw new ArgumentNullException(nameof(inventories));
        _terrain = terrain;
        _cargoTransport = cargoTransport ??
            throw new ArgumentNullException(nameof(cargoTransport));
    }

    public EntityId Create(
        UnitDefinition definition,
        Vector3 position,
        PlayerId owner)
    {
        ArgumentNullException.ThrowIfNull(definition);
        definition.Validate();

        if (!owner.IsSpecified)
        {
            throw new ArgumentException(
                "Units require a valid owner.",
                nameof(owner));
        }

        if (!IsFinite(position))
        {
            throw new ArgumentOutOfRangeException(nameof(position));
        }

        // Ground spawned units at their authored suspension offset before movement captures its start.
        if (_terrain is not null)
        {
            if (!_terrain.TrySampleHeight(position.X, position.Z, out float height) || !float.IsFinite(height))
                throw new ArgumentOutOfRangeException(nameof(position), "Unit spawn requires terrain.");
            position.Y = height + (definition.Flight?.LowHeightMeters ?? definition.Movement.HeightOffset);
        }

        EntityId entity =
            definition.IsCargoTransport
                ? CreateCargoEntity(definition, position, owner)
                : CreateStandardEntity(definition, position, owner);

        AttachCommonGameplay(
            entity,
            definition,
            owner);

        return entity;
    }

    internal bool TryGroundProductionPosition(UnitDefinition definition, Vector3 position, out Vector3 grounded)
    {
        grounded = position;
        if (!IsFinite(position)) return false;
        if (SettlementBuildings is { } civil)
        {
            Vector3 half = definition.VisualScale * .5f + new Vector3(.5f, 0, .5f);
            ObstacleIndex walls = civil.Walls;
            foreach (int number in walls.Near(position.X - half.X, position.Z - half.Z, position.X + half.X, position.Z + half.Z))
            {
                ref readonly AxisAlignedBounds obstacle = ref walls.Boxes[number];
                if (position.X + half.X >= obstacle.Minimum.X && position.X - half.X <= obstacle.Maximum.X &&
                    position.Z + half.Z >= obstacle.Minimum.Z && position.Z - half.Z <= obstacle.Maximum.Z) return false;
            }
        }
        if (_terrain is null) return true;
        if (!_terrain.TrySampleHeight(position.X, position.Z, out float height) || !float.IsFinite(height)) return false;
        grounded.Y = height + definition.Movement.HeightOffset;
        return IsFinite(grounded);
    }

    private EntityId CreateStandardEntity(
        UnitDefinition definition,
        Vector3 position,
        PlayerId owner)
    {
        EntityId entity = _entities.CreateEntity();

        _entities.AddComponent(
            entity,
            new WorldTransform(
                position,
                Quaternion.Identity,
                definition.VisualScale));
        _entities.AddComponent(
            entity,
            new VisualIdentity(definition.VisualId));
        _entities.AddComponent(
            entity,
            new ControllableEntity(
                owner,
                ControllableEntityCategory.Unit));
        if (definition.Flight is { } flight)
        {
            _entities.AddComponent(entity, flight);
            _entities.AddComponent(entity, AirMovementState.At(position));
            if (definition.Link is null) _entities.AddComponent(entity, new AirHome(position));
            if (definition.IsHelicopter) _entities.AddComponent(entity, default(Helicopter));
            if (definition.IsAircraft) _entities.AddComponent(entity, default(Aircraft));
        }
        else
        {
            _entities.AddComponent(entity, definition.Movement);
            _entities.AddComponent(entity, GroundMovementState.Stationary());
            _entities.AddComponent(entity, new NavigationAgent(definition.MovementClass));
        }

        _entities.AddComponent(
            entity,
            PresenceOf(definition, owner));

        return entity;
    }

    private EntityId CreateCargoEntity(
        UnitDefinition definition,
        Vector3 position,
        PlayerId owner)
    {
        var transportDefinition =
            new CargoTruckDefinition(
                definition.Key,
                definition.CargoCapacity,
                definition.Movement,
                definition.VisualScale,
                definition.VisualId);

        EntityId entity =
            CargoTruckFactory.Create(
                _entities,
                _inventories,
                position,
                owner,
                _cargoTransport,
                transportDefinition);
        ResearchEffects.Enlarge(_entities, _inventories, entity, definition);

        if (definition.IsSupplyTruck)
        {
            CargoTransport transport =
                _entities.GetComponent<CargoTransport>(entity);

            _entities.AddComponent(
                entity,
                new SupplyTruck(
                    transport.CargoInventory,
                    owner,
                    definition.SupplyLoadRangeMeters,
                    definition.SupplyRangeMeters,
                    definition.SupplyFuelTarget,
                    definition.SupplyAmmunitionTarget));
            _entities.AddComponent(
                entity,
                new SupplyProvider(
                    transport.CargoInventory,
                    owner,
                    definition.SupplyRangeMeters));
        }

        return entity;
    }

    /// <summary>What a unit needs to be seen, hit and fight.</summary>
    private static void AttachCombatPresence(EntityRegistry entities, EntityId entity, UnitDefinition definition, FactionId ownerFaction)
    {
        entities.AddComponent(
            entity,
            new Targetable(definition.TargetClass));
        entities.AddComponent(
            entity,
            new CombatHitbox(
                definition.VisualScale * 0.5f));

        entities.AddComponent(
            entity,
            new IntelligenceSignature(
                ownerFaction,
                definition.Id.Value));

        if (definition.HasDirectWeapon)
        {
            entities.AddComponent(
                entity,
                new WeaponState(
                    definition.WeaponId,
                    EntityId.Invalid));
            if (definition.HasGunMount) entities.AddComponent(entity, new GunMount(0));
            // A squad that was inside a vehicle keeps the policy of the player. A scout that can hide does not give itself away.
            if (!entities.HasComponent<FirePolicyState>(entity)) entities.AddComponent(entity, definition.StillDetectionFactor > 0 && definition.Roles.Has(UnitRole.Scout) ? new FirePolicyState(FirePolicy.ReturnFire) : FirePolicyState.FireAtWill);
            entities.AddComponent(
                entity,
                AutoTargetState.EnabledByDefault);
        }

        if (definition.HasArtilleryWeapon)
        {
            entities.AddComponent(
                entity,
                new ArtilleryCapability(
                    definition.ArtilleryWeaponId));
        }

        if (definition.VisualSensorRangeMeters > 0.0f)
        {
            entities.AddComponent(
                entity,
                new VisualSensorState(
                    ownerFaction,
                    definition.VisualSensorRangeMeters,
                    definition.VisualSensorUpdateIntervalTicks));
        }
    }

    /// <summary>Puts a squad back into the world after it was inside a vehicle.</summary>
    internal static void AttachPresence(EntityRegistry entities, EntityId entity, UnitDefinition definition, PlayerId owner)
    {
        entities.AddComponent(entity, definition.Movement);
        entities.AddComponent(entity, new NavigationAgent(definition.MovementClass));
        entities.AddComponent(entity, PresenceOf(definition, owner));
        AttachCombatPresence(entities, entity, definition, ToFactionId(owner));
    }

    /// <summary>Puts an aircraft back into the world after it was outside the map.</summary>
    internal static void AttachAirPresence(EntityRegistry entities, EntityId entity, UnitDefinition definition, PlayerId owner)
    {
        entities.AddComponent(entity, PresenceOf(definition, owner));
        AttachCombatPresence(entities, entity, definition, ToFactionId(owner));
    }

    private static SpatialPresence PresenceOf(UnitDefinition definition, PlayerId owner) =>
        new(definition.VisualScale * 0.5f, new SpatialEntryMetadata(owner.Value, (ulong)ControllableEntityCategory.Unit,
            definition.Flight is null ? SpatialMobility.Mobile : SpatialMobility.Airborne));

    private void AttachCommonGameplay(
        EntityId entity,
        UnitDefinition definition,
        PlayerId owner)
    {
        FactionId ownerFaction = ToFactionId(owner);

        _entities.AddComponent(
            entity,
            new UnitIdentity(
                definition.Id,
                definition.Faction)
            {
                Roles = definition.Roles,
                Soldiers = definition.Soldiers
            });
        _entities.AddComponent(
            entity,
            new Combatant(ownerFaction));
        _entities.AddComponent(
            entity,
            new TargetPriority(definition.TargetPriority));
        _entities.AddComponent(
            entity,
            HealthState.Full(definition.MaximumHealth));
        if (definition.Link is null) _entities.AddComponent(entity, new UnitExperience(definition.RankBonus, 0, 0, 0, 0, 0, default));
        else if (definition.Link.MarksTargets) _entities.AddComponent(entity, default(TargetMarker));
        if (definition.AttackDrones > 0)
            _entities.AddComponent(entity, new StrikeLauncher(definition.LaunchedDrone, definition.AttackDrones, definition.AttackDrones, 0, StrikeHold.None, EntityId.Invalid));
        else if (definition.LaunchedDrone.IsSpecified) _entities.AddComponent(entity, new DroneLauncher(definition.LaunchedDrone, EntityId.Invalid, 1.0, default, default, default, default));
        if (definition.TargetClass == TargetClass.Infantry)
        {
            _entities.AddComponent(
                entity,
                SuppressionProfile.InfantryDefault);
            _entities.AddComponent(
                entity,
                SuppressionState.Clear);
        }

        if (definition.ArmorProfileId.IsSpecified)
        {
            _entities.AddComponent(
                entity,
                new ArmorState(
                    definition.ArmorProfileId));
        }

        if (definition.Flares > 0) _entities.AddComponent(entity, new FlareLauncher(definition.Flares, definition.Flares, default));
        if (definition.Arms is { } arms)
        {
            _entities.AddComponent(entity, arms);
            _entities.AddComponent(entity, new Gunship(GunshipWeapon.Crew, GunshipAttack.Hover, GunshipWeapon.Missiles, GunshipStep.Free, EntityId.Invalid, default, default, 0, false, false, 0, 0, 0));
        }

        if (definition.Loads is { } loads)
        {
            _entities.AddComponent(entity, loads);
            _entities.AddComponent(entity, default(AircraftPayload));
        }

        if (definition.SmokeCharges > 0)
            _entities.AddComponent(entity, new SmokeLauncher(definition.SmokeCharges, definition.SmokeCharges, default));

        if (definition.Setup is { } setup)
            _entities.AddComponent(entity, new WeaponSetupState(setup, WeaponSetupStatus.Packed, Vector3.UnitZ, default, default));

        if (definition.Assault is { } assault)
            _entities.AddComponent(entity, new AssaultKitState(assault));

        if (definition.StillDetectionFactor > 0)
            _entities.AddComponent(entity, new Concealment(definition.StillDetectionFactor, default));

        if (definition.Observation is { } post)
        {
            _entities.AddComponent(entity, new ObservationPost(post.Ticks, post.ArcDegrees, post.RangeMeters, Vector3.UnitZ, false, default));
            if (post.MarksTargets) _entities.AddComponent(entity, default(TargetMarker));
        }

        if (definition.Fighter is { } fighter)
        {
            _entities.AddComponent(entity, fighter);
            _entities.AddComponent(entity, default(AirFighter));
        }

        if (definition.LauncherRadar is { } launcherRadar) _entities.AddComponent(entity, new LauncherRadar(launcherRadar, true, false));
        if (definition.Jammer is { } jammer) _entities.AddComponent(entity, new Jammer(jammer, false, JammerStatus.Off, default));
        if (definition.SteersMissiles)
            _entities.AddComponent(entity, default(MissileReport));

        if (definition.HasSeeker)
            _entities.AddComponent(entity, default(SeekerLock));

        if (definition.ChangesPosition)
            _entities.AddComponent(entity, default(MissileRack));

        if (definition.DrivingFire > 0)
            _entities.AddComponent(entity, new DrivingGun(definition.DrivingFire));

        if (definition.SecondWeaponId.IsSpecified)
            _entities.AddComponent(entity, new SecondGun(definition.SecondWeaponId, EntityId.Invalid, default, 0));

        if (definition.HasMineRoller)
            _entities.AddComponent(entity, default(MineRoller));

        if (definition.RepairFactor > 1)
            _entities.AddComponent(entity, new HeavyRepair(definition.RepairFactor));

        if (definition.HasRadar)
        {
            _entities.AddComponent(
                entity,
                new RadarSensorState(
                    ownerFaction,
                    definition.RadarDetectionRangeMeters,
                    definition.RadarIdentificationRangeMeters,
                    definition.RadarUpdateIntervalTicks) { AirOnly = definition.RadarSeesOnlyAir });
        }

        AttachCombatPresence(_entities, entity, definition, ownerFaction);
        if (definition.PassengerCapacity > 0)
            _entities.AddComponent(entity, new TroopCarrier(definition.PassengerCapacity, false, default, default, definition.PassengerFire, definition.SideDoors));
        if (definition.IsHelicopter && definition.PassengerCapacity > 0) _entities.AddComponent(entity, default(AirLifter));
        if (definition.OffRoadSlowdown > 0) _entities.AddComponent(entity, new RoadVehicle(1 - definition.OffRoadSlowdown));
        if (definition.ReplacementStock.Count > 0)
        {
            InventoryId stock = _inventories.CreateInventory(new InventorySpecification(definition.ReplacementStock.Sum(static item => item.Quantity),
                definition.ReplacementStock.Select(static item => item.ResourceId)));
            foreach (UnitResourceCost item in definition.ReplacementStock) _inventories.Add(stock, item.ResourceId, item.Quantity);
            _entities.AddComponent(entity, new ReinforcementProvider(stock, owner, FieldMedicineRules.VehicleRangeMeters));
        }
        if (definition.Roles.Has(UnitRole.Medic)) _entities.AddComponent(entity, default(MedicState));

        if (definition.Link is not null) return;
        BattlefieldSupplyFactory.AttachUnitSupply(
            _entities,
            _inventories,
            entity,
            definition.FuelCapacity,
            definition.AmmunitionCapacity,
            definition.FuelConsumptionPerMeter,
            initialFuel:
                definition.FuelCapacity *
                definition.InitialFuelFraction,
            initialAmmunition:
                definition.AmmunitionCapacity *
                definition.InitialAmmunitionFraction,
            definition.SupplyPriority);

        // Flying units return on their own. Trucks and depots reach them only on the ground.
        if (definition.AutomaticResupply && definition.Flight is null)
        {
            _entities.AddComponent(
                entity,
                new AutomaticResupplyPolicy(
                    ammunitionThreshold: 0.2,
                    fuelThreshold: 0.2,
                    enabled: true));
        }
    }

    internal static FactionId ToFactionId(PlayerId owner)
    {
        if (owner.Value > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(owner),
                "Player identifiers used by combat/intelligence must fit in FactionId.");
        }

        return new FactionId((uint)owner.Value);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z);
}
