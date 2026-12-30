using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>A squad that rides in the selected vehicle.</summary>
public readonly record struct CrewPassenger(EntityId Entity, UnitId Unit, int Standing, int Soldiers);

/// <summary>The weapon of one own unit as its crew sees it.</summary>
/// <param name="ReloadSeconds">Time until the next shot, or 0 if the weapon is ready.</param>
/// <param name="ReloadShare">How much of the reload is done.</param>
/// <param name="SetupSeconds">Time until the crew has set the weapon up, or nothing if it needs no setup or is ready.</param>
public readonly record struct CrewWeaponReadout(int Shots, int MaximumShots, double ReloadSeconds, double ReloadShare, float MinimumRange, float MaximumRange, bool HasTarget)
{
    public bool IsArtillery { get; init; }
    public double? SetupSeconds { get; init; }
    public bool IsPacked { get; init; }
}

/// <summary>
/// What the crew display needs of a single selected own unit or building beyond the shared selection summary. Every value is
/// copied from the state that the simulation has anyway, and nothing tells more about enemies than the player knows.
/// </summary>
public sealed record CrewDetail(EntityId Entity, SimulationTick Tick)
{
    private static readonly ArmorCatalog Armors = DirectorateContent.CreateArmorCatalog();
    public double Health { get; init; }
    public double MaximumHealth { get; init; }
    /// <summary>Radians to the left by which the turret is turned away from the front of the vehicle.</summary>
    public float TurretYaw { get; init; }
    /// <summary>Direction of the front in degrees, clockwise from the upper edge of the map.</summary>
    public int Heading { get; init; }
    public ArmorProfileDefinition? Armor { get; init; }
    public CrewWeaponReadout? Weapon { get; init; }
    public bool UsesFuel { get; init; }
    public double? Load { get; init; }
    public double LoadCapacity { get; init; }
    public (int Left, int Maximum)? Smoke { get; init; }
    /// <summary>Soldiers of a squad who still stand, and how many it has. Nothing for vehicles and buildings.</summary>
    public (int Standing, int All)? Soldiers { get; init; }
    public IReadOnlyList<CrewPassenger> Passengers { get; init; } = [];
    public int PassengerPlaces { get; init; }
    public double PowerDemand { get; init; }
    public double PowerGeneration { get; init; }
    public double Stock { get; init; }
    public double StockCapacity { get; init; }

    internal static CrewDetail? Capture(SimulationContext context, PresentationExtractionContext extraction, IReadOnlyList<EntityId> selected, Func<EntityId, float> turretYaw)
    {
        if (selected.Count != 1) return null;
        EntityRegistry entities = context.Entities;
        EntityId entity = selected[0];
        if (!entities.IsAlive(entity) || !entities.TryGetComponent(entity, out ControllableEntity control) || control.Owner != extraction.Player) return null;
        MatchRuntime scenario = extraction.Scenario;
        InventoryStore inventories = scenario.Inventories;
        bool hasHealth = entities.TryGetComponent(entity, out HealthState health);
        var detail = new CrewDetail(entity, context.Tick) { Health = hasHealth ? health.Current : 0, MaximumHealth = hasHealth ? health.Maximum : 0 };
        if (entities.TryGetComponent(entity, out CompletedBuilding building) && scenario.Services.BuildingDefinitions.TryGet(building.BuildingId, out BuildingDefinition? definition))
        {
            bool stores = entities.TryGetComponent(entity, out InventoryStorage storage) && inventories.Contains(storage.InventoryId);
            return detail with
            {
                TurretYaw = turretYaw(entity),
                PowerDemand = definition.PowerDemand,
                PowerGeneration = definition.PowerGeneration,
                Stock = stores ? inventories.GetTotalQuantity(storage.InventoryId) : 0,
                StockCapacity = stores ? inventories.GetTotalCapacity(storage.InventoryId) : 0,
                Weapon = CaptureWeapon(entities, scenario, entity, context.Tick, context.TickDuration)
            };
        }
        if (!entities.TryGetComponent(entity, out UnitIdentity identity) || !scenario.Services.UnitDefinitions.TryGet(identity.UnitId, out UnitDefinition? unit)) return detail;
        bool foot = UnitRoles.IsInfantry(identity.UnitId);
        Vector3 forward = entities.TryGetComponent(entity, out WorldTransform pose) ? Vector3.Transform(Vector3.UnitZ, pose.Rotation) : Vector3.UnitZ;
        bool cargo = entities.TryGetComponent(entity, out CargoTransport transport) && inventories.Contains(transport.CargoInventory);
        return detail with
        {
            TurretYaw = foot ? 0 : turretYaw(entity),
            Heading = Degrees(forward),
            Armor = !foot && unit.ArmorProfileId.IsSpecified ? Armors.GetRequired(unit.ArmorProfileId) : null,
            Weapon = CaptureWeapon(entities, scenario, entity, context.Tick, context.TickDuration),
            UsesFuel = unit.FuelConsumptionPerMeter > 0,
            Load = cargo ? inventories.GetTotalQuantity(transport.CargoInventory) : null,
            LoadCapacity = cargo ? transport.Capacity : 0,
            Smoke = entities.TryGetComponent(entity, out SmokeLauncher smoke) ? (smoke.Charges, smoke.MaximumCharges) : null,
            Soldiers = foot && hasHealth ? (Standing(identity.UnitId, health), SoldiersOf(identity.UnitId)) : null,
            Passengers = unit.PassengerCapacity > 0 ? CapturePassengers(entities, entity) : [],
            PassengerPlaces = unit.PassengerCapacity
        };
    }

    /// <summary>Clockwise from the upper edge of the minimap, which is the side with the smallest Z.</summary>
    internal static int Degrees(Vector3 forward) => ((int)MathF.Round(MathF.Atan2(forward.X, -forward.Z) * 180 / MathF.PI) + 360) % 360;

    internal static int SoldiersOf(UnitId unit) => Squads.SquadSoldiers.CrewOf(unit) is > 0 and var crew ? crew : Squads.SquadSoldiers.Count;

    private static int Standing(UnitId unit, HealthState health) => Squads.SquadSoldiers.Strength(health.Current, health.Maximum, SoldiersOf(unit));

    private static List<CrewPassenger> CapturePassengers(EntityRegistry entities, EntityId vehicle)
    {
        var inside = new List<(int Place, CrewPassenger Squad)>();
        foreach (EntityId squad in entities.Query<Passenger>())
        {
            Passenger place = entities.GetComponent<Passenger>(squad);
            if (place.Vehicle == vehicle && entities.TryGetComponent(squad, out UnitIdentity unit) && entities.TryGetComponent(squad, out HealthState health))
                inside.Add((place.Place, new(squad, unit.UnitId, Standing(unit.UnitId, health), SoldiersOf(unit.UnitId))));
        }
        return [.. inside.OrderBy(static item => item.Place).Select(static item => item.Squad)];
    }

    private static CrewWeaponReadout? CaptureWeapon(EntityRegistry entities, MatchRuntime scenario, EntityId unit, SimulationTick now, TimeSpan tick)
    {
        double Seconds(SimulationTick until) => until > now ? (until.Value - now.Value) * tick.TotalSeconds : 0;
        int Shots(double quantity, double perShot) => (int)Math.Floor(quantity / perShot + 1e-6);
        bool supplied = entities.TryGetComponent(unit, out AmmunitionState ammunition) && scenario.Inventories.Contains(ammunition.InventoryId);
        double left = supplied ? scenario.Inventories.GetQuantity(ammunition.InventoryId, ResourceIds.Ammunition) : 0;
        CrewWeaponReadout result;
        if (entities.TryGetComponent(unit, out WeaponState weapon) && scenario.Services.Weapons.TryGet(weapon.WeaponId, out WeaponDefinition? direct))
        {
            bool magazine = weapon.ReloadUntilTick > now;
            double wait = Math.Max(Seconds(weapon.ReloadUntilTick), Seconds(weapon.NextFireTick));
            double whole = (magazine ? direct!.ReloadTicks : direct!.FireIntervalTicks) * tick.TotalSeconds;
            result = new(Shots(left, direct.AmmunitionPerShot), Shots(ammunition.Capacity, direct.AmmunitionPerShot), wait, whole > 0 ? Math.Clamp(1 - wait / whole, 0, 1) : 1,
                direct.MinimumRangeMeters, direct.RangeMeters, weapon.Target.IsValid);
        }
        else if (entities.TryGetComponent(unit, out ArtilleryCapability capability) && scenario.Services.ArtilleryWeapons.TryGet(capability.WeaponId, out ArtilleryWeaponDefinition? gun))
        {
            bool ordered = entities.TryGetComponent(unit, out FireMissionState mission) && mission.Status is not (FireMissionStatus.Complete or FireMissionStatus.Cancelled);
            double wait = Seconds(mission.NextFireTick), whole = gun!.FireIntervalTicks * tick.TotalSeconds;
            result = new(Shots(left, gun.AmmunitionPerShot), Shots(ammunition.Capacity, gun.AmmunitionPerShot), wait, Math.Clamp(1 - wait / whole, 0, 1), gun.MinimumRangeMeters, gun.MaximumRangeMeters, ordered) { IsArtillery = true };
        }
        else return null;
        if (!entities.TryGetComponent(unit, out WeaponSetupState setup) || setup.Status == WeaponSetupStatus.Ready) return result;
        return result with { IsPacked = setup.Status == WeaponSetupStatus.Packed, SetupSeconds = setup.Status == WeaponSetupStatus.SettingUp ? Seconds(setup.ReadyAt) : null };
    }
}
