using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;

namespace ForgeLine.Game;

public sealed class GameContentValidationException : InvalidOperationException
{
    public GameContentValidationException(
        IReadOnlyList<string> errors)
        : base(
            "Game content validation failed:" +
            Environment.NewLine +
            string.Join(
                Environment.NewLine,
                errors.Select(static error => "- " + error)))
    {
        Errors = errors ??
            throw new ArgumentNullException(nameof(errors));
    }

    public IReadOnlyList<string> Errors { get; }
}

public static class GameContentValidator
{
    private static readonly BuildingId[] RequiredDirectorateBuildings =
    [
        BuildingIds.CommandCore,
        BuildingIds.PowerPlant,
        BuildingIds.Extractor,
        BuildingIds.StorageDepot,
        BuildingIds.Smelter,
        BuildingIds.Refinery,
        BuildingIds.ElectronicsPlant,
        BuildingIds.LogisticsHub,
        BuildingIds.Barracks,
        BuildingIds.VehicleFactory,
        BuildingIds.AmmunitionPlant,
        BuildingIds.SupplyDepot,
        BuildingIds.Radar,
        BuildingIds.Trench,
        BuildingIds.BarrierWall,
        BuildingIds.WeaponPosition,
        BuildingIds.AidStation,
        BuildingIds.BarbedWire,
        BuildingIds.TankTraps,
        BuildingIds.Minefield,
        BuildingIds.Bunker,
        BuildingIds.Helipad,
        BuildingIds.FieldHelipad,
        BuildingIds.Airfield,
        BuildingIds.AirDefencePosition
    ];

    public static void ValidateDirectorate(
        FactionContentDefinition faction,
        ResourceCatalog resources,
        BuildingDefinitionCatalog buildings,
        UnitDefinitionCatalog units,
        ProductionRecipeCatalog recipes,
        WeaponCatalog weapons,
        ArmorCatalog armor,
        ArtilleryWeaponCatalog artillery)
    {
        ArgumentNullException.ThrowIfNull(faction);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(buildings);
        ArgumentNullException.ThrowIfNull(units);
        ArgumentNullException.ThrowIfNull(recipes);
        ArgumentNullException.ThrowIfNull(weapons);
        ArgumentNullException.ThrowIfNull(armor);
        ArgumentNullException.ThrowIfNull(artillery);

        var errors = new List<string>();

        TryValidate(
            faction.Validate,
            "Faction definition",
            errors);

        if (faction.Id != DirectorateContent.FactionId)
        {
            errors.Add(
                $"Directorate faction ID must resolve to '{DirectorateContent.FactionId}', got '{faction.Id}'.");
        }

        if (!string.Equals(
                faction.ContentNamespace,
                "directorate",
                StringComparison.Ordinal))
        {
            errors.Add(
                $"Directorate content namespace must be 'directorate', got '{faction.ContentNamespace}'.");
        }

        ValidateRequiredBuildings(
            faction,
            buildings,
            resources,
            recipes,
            armor,
            errors);
        ValidateRequiredUnits(
            faction,
            buildings,
            units,
            resources,
            weapons,
            armor,
            artillery,
            errors);
        ValidateRecipes(
            resources,
            recipes,
            errors);
        ValidateProductionMenus(
            faction,
            buildings,
            units,
            errors);

        if (errors.Count != 0)
        {
            throw new GameContentValidationException(errors);
        }
    }

    private static void ValidateRequiredBuildings(
        FactionContentDefinition faction,
        BuildingDefinitionCatalog buildings,
        ResourceCatalog resources,
        ProductionRecipeCatalog recipes,
        ArmorCatalog armor,
        List<string> errors)
    {
        var factionIds =
            faction.Buildings
                .Select(static entry => entry.BuildingId)
                .ToHashSet();

        foreach (BuildingId required in RequiredDirectorateBuildings)
        {
            if (!factionIds.Contains(required))
            {
                errors.Add(
                    $"Directorate faction is missing required building ID '{required}'.");
                continue;
            }

            if (!buildings.TryGet(
                    required,
                    out BuildingDefinition? definition))
            {
                errors.Add(
                    $"Directorate building ID '{required}' does not resolve.");
                continue;
            }

            ValidateBuildingResources(
                definition,
                resources,
                errors);
            ValidateBuildingProcessing(
                definition,
                recipes,
                errors);
            if (definition.ArmorProfileId.IsSpecified &&
                !armor.TryGet(definition.ArmorProfileId, out _))
            {
                errors.Add(
                    $"Building '{definition.Key}' references unknown armor profile '{definition.ArmorProfileId}'.");
            }
        }

        foreach (BuildingAvailability entry in faction.Buildings)
        {
            if (!buildings.TryGet(entry.BuildingId, out _))
            {
                errors.Add(
                    $"Faction availability references unknown building ID '{entry.BuildingId}'.");
            }
        }
    }

    private static void ValidateBuildingResources(
        BuildingDefinition definition,
        ResourceCatalog resources,
        List<string> errors)
    {
        for (int index = 0; index < definition.Costs.Count; index++)
        {
            BuildingResourceCost cost = definition.Costs[index];

            if (!resources.TryGet(cost.ResourceId, out _))
            {
                errors.Add(
                    $"Building '{definition.Key}' references unknown construction resource '{cost.ResourceId}'.");
            }
        }
    }

    private static void ValidateBuildingProcessing(
        BuildingDefinition definition,
        ProductionRecipeCatalog recipes,
        List<string> errors)
    {
        if (!definition.Capabilities.HasFlag(
                BuildingCapability.Processing))
        {
            return;
        }

        bool hasRecipe =
            recipes.Definitions.Any(
                recipe =>
                    (definition.ProductionCapabilities &
                     recipe.RequiredCapability) ==
                    recipe.RequiredCapability);

        if (!hasRecipe)
        {
            errors.Add(
                $"Processing building '{definition.Key}' has no compatible production recipe.");
        }
    }

    private static void ValidateRequiredUnits(
        FactionContentDefinition faction,
        BuildingDefinitionCatalog buildings,
        UnitDefinitionCatalog units,
        ResourceCatalog resources,
        WeaponCatalog weapons,
        ArmorCatalog armor,
        ArtilleryWeaponCatalog artillery,
        List<string> errors)
    {
        var factionUnits =
            faction.Units
                .Select(static entry => entry.UnitId)
                .ToHashSet();

        // Every defined unit has a place in the faction, and every place has a unit.
        foreach (UnitId required in units.Definitions.Select(static unit => unit.Id).Union(factionUnits).Order())
        {
            if (!factionUnits.Contains(required))
            {
                errors.Add(
                    $"Directorate faction is missing required unit ID '{required}'.");
                continue;
            }

            if (!units.TryGet(
                    required,
                    out UnitDefinition? definition))
            {
                errors.Add(
                    $"Directorate unit ID '{required}' does not resolve.");
                continue;
            }

            if (definition.Faction != faction.Id)
            {
                errors.Add(
                    $"Unit '{definition.Key}' belongs to faction '{definition.Faction}', expected '{faction.Id}'.");
            }

            if (!definition.Key.StartsWith(
                    faction.ContentNamespace + ".",
                    StringComparison.Ordinal))
            {
                errors.Add(
                    $"Unit '{definition.Key}' is outside the stable namespace '{faction.ContentNamespace}'.");
            }

            ValidateUnitResources(
                definition,
                resources,
                errors);
            ValidateUnitCombatReferences(
                definition,
                weapons,
                armor,
                artillery,
                errors);
            ValidateInitialSupplyConservation(
                definition,
                errors);
            ValidateUnitProductionCoverage(
                faction,
                buildings,
                definition,
                errors);
        }

        foreach (UnitDefinition unit in units.Definitions)
        {
            if (unit.LaunchedDrone.IsSpecified && (!units.TryGet(unit.LaunchedDrone, out UnitDefinition? drone) || drone.Link is null))
                errors.Add($"Unit '{unit.Key}' starts unit ID '{unit.LaunchedDrone}', which is no drone.");
            else if (unit.Link is not null && !units.Definitions.Any(team => team.LaunchedDrone == unit.Id))
                errors.Add($"No unit starts the drone '{unit.Key}'.");
        }

        foreach (UnitAvailability entry in faction.Units)
        {
            if (!units.TryGet(entry.UnitId, out _))
            {
                errors.Add(
                    $"Faction availability references unknown unit ID '{entry.UnitId}'.");
            }
        }
    }

    private static void ValidateUnitResources(
        UnitDefinition definition,
        ResourceCatalog resources,
        List<string> errors)
    {
        for (int index = 0; index < definition.Costs.Count; index++)
        {
            UnitResourceCost cost = definition.Costs[index];

            if (!resources.TryGet(cost.ResourceId, out _))
            {
                errors.Add(
                    $"Unit '{definition.Key}' references unknown production resource '{cost.ResourceId}'.");
            }
        }
    }

    private static void ValidateUnitCombatReferences(
        UnitDefinition definition,
        WeaponCatalog weapons,
        ArmorCatalog armor,
        ArtilleryWeaponCatalog artillery,
        List<string> errors)
    {
        if (definition.WeaponId.IsSpecified &&
            !weapons.TryGet(
                definition.WeaponId,
                out _))
        {
            errors.Add(
                $"Unit '{definition.Key}' references unknown weapon '{definition.WeaponId}'.");
        }

        bool guided = weapons.TryGet(definition.WeaponId, out WeaponDefinition? weapon) && weapon!.DeliveryModel == WeaponDeliveryModel.GuidedMissile;
        if (definition.AttackDrones > 0 != (weapon?.DeliveryModel == WeaponDeliveryModel.AttackDrone) || definition.AttackDrones > 0 && !definition.LaunchedDrone.IsSpecified)
        {
            errors.Add(
                $"Unit '{definition.Key}' must carry attack drones exactly if they are its weapon.");
        }

        if (definition.Jammer is { IsValid: false } || definition.Jammer is not null != definition.Roles.Has(UnitRole.Jammer))
        {
            errors.Add(
                $"Unit '{definition.Key}' needs a valid jammer exactly if that is its role.");
        }

        if (definition.LauncherRadar is { IsValid: false } || definition.LauncherRadar is not null && !(definition.HasRadar && definition.RadarSeesOnlyAir) ||
            definition.LauncherRadar is not null != (weapon?.SharesTargets == true))
        {
            errors.Add(
                $"Unit '{definition.Key}' needs a radar for the air exactly if its weapon shares targets.");
        }

        if (definition.HasGunMount != (weapon?.TraverseRadiansPerSecond is not null))
        {
            errors.Add(
                $"Unit '{definition.Key}' needs a gun mount exactly if its weapon takes time to turn.");
        }

        if (definition.HasSeeker != (weapon?.Seeker is not null) || (weapon?.Seeker is not null) != (weapon?.DeliveryModel == WeaponDeliveryModel.SeekingMissile) || weapon?.Seeker is { IsValid: false })
        {
            errors.Add(
                $"Unit '{definition.Key}' needs a valid seeker exactly if its missiles find the target by themselves.");
        }

        if (definition.Arms is { } arms && (arms.Missiles != definition.WeaponId || definition.Flight is not { Hovers: true } ||
                !new[] { arms.Missiles, arms.Rockets, arms.Gun }.All(id => weapons.TryGet(id, out WeaponDefinition? part) && part!.LoadedOnGround)))
        {
            errors.Add(
                $"Unit '{definition.Key}' needs three weapons that are loaded on the ground, and it has to hover.");
        }

        if (definition.Fighter is { } fighter && (!definition.IsAircraft || definition.AmmunitionCapacity <= 0 || definition.WeaponId != fighter.Missiles || !weapons.TryGet(fighter.Missiles, out WeaponDefinition? seeking) || seeking!.Seeker is null ||
            !weapons.TryGet(fighter.Gun, out WeaponDefinition? nose) || !nose!.LoadedOnGround || !seeking.LoadedOnGround))
        {
            errors.Add(
                $"Unit '{definition.Key}' can only be a fighter if it is an aircraft with seeking missiles and a gun that are loaded on the ground.");
        }

        if (definition.Loads is not null && (!definition.IsAircraft || definition.AmmunitionCapacity <= 0 || !weapons.TryGet(definition.WeaponId, out WeaponDefinition? cannon) || !cannon!.LoadedOnGround))
        {
            errors.Add(
                $"Unit '{definition.Key}' can only carry loads if it is an aircraft with a gun that is loaded on the ground.");
        }

        if (definition.SteersMissiles != guided)
        {
            errors.Add(
                $"Unit '{definition.Key}' must steer missiles exactly if its weapon fires them.");
        }

        if (definition.ChangesPosition != (weapon?.RoundReloadTicks is not null))
        {
            errors.Add(
                $"Unit '{definition.Key}' must have a rack exactly if its weapon is loaded round by round.");
        }

        if (definition.ArtilleryWeaponId.IsSpecified &&
            !artillery.TryGet(
                definition.ArtilleryWeaponId,
                out _))
        {
            errors.Add(
                $"Unit '{definition.Key}' references unknown artillery weapon '{definition.ArtilleryWeaponId}'.");
        }

        if (definition.ArmorProfileId.IsSpecified &&
            !armor.TryGet(
                definition.ArmorProfileId,
                out _))
        {
            errors.Add(
                $"Unit '{definition.Key}' references unknown armor profile '{definition.ArmorProfileId}'.");
        }
    }

    private static void ValidateInitialSupplyConservation(
        UnitDefinition definition,
        List<string> errors)
    {
        double fuelCost =
            GetCost(
                definition,
                ResourceIds.Fuel);
        double ammunitionCost =
            GetCost(
                definition,
                ResourceIds.Ammunition);

        double initialFuel =
            definition.FuelCapacity *
            definition.InitialFuelFraction;
        double initialAmmunition =
            definition.AmmunitionCapacity *
            definition.InitialAmmunitionFraction;

        if (fuelCost + 1e-9 < initialFuel)
        {
            errors.Add(
                $"Unit '{definition.Key}' spawns with {initialFuel:F3} Fuel but production only consumes {fuelCost:F3} Fuel.");
        }

        if (ammunitionCost + 1e-9 < initialAmmunition)
        {
            errors.Add(
                $"Unit '{definition.Key}' spawns with {initialAmmunition:F3} Ammunition but production only consumes {ammunitionCost:F3} Ammunition.");
        }
    }

    private static double GetCost(
        UnitDefinition definition,
        ResourceId resourceId)
    {
        for (int index = 0; index < definition.Costs.Count; index++)
        {
            UnitResourceCost cost = definition.Costs[index];
            if (cost.ResourceId == resourceId)
            {
                return cost.Quantity;
            }
        }

        return 0.0;
    }

    private static void ValidateUnitProductionCoverage(
        FactionContentDefinition faction,
        BuildingDefinitionCatalog buildings,
        UnitDefinition unit,
        List<string> errors)
    {
        // Another unit starts it, so no building has to make it.
        if (unit.Link is not null) return;

        UnitAvailability availability =
            faction.Units.First(entry => entry.UnitId == unit.Id);

        bool supported =
            faction.Buildings
                .Where(entry => entry.Tier <= availability.Tier)
                .Select(
                    entry =>
                        buildings.TryGet(
                            entry.BuildingId,
                            out BuildingDefinition? building)
                            ? building
                            : null)
                .Where(static building => building is not null)
                .Any(
                    building =>
                        building!.Capabilities.HasFlag(
                            BuildingCapability.UnitProduction) &&
                        (building.UnitProductionCapabilities &
                         unit.RequiredProductionCapability) ==
                        unit.RequiredProductionCapability);

        if (!supported)
        {
            errors.Add(
                $"Unit '{unit.Key}' has no available production facility at tier '{availability.Tier}'.");
        }
    }

    private static void ValidateRecipes(
        ResourceCatalog resources,
        ProductionRecipeCatalog recipes,
        List<string> errors)
    {
        foreach (ProductionRecipeDefinition recipe in recipes.Definitions)
        {
            foreach (ProductionIngredient input in recipe.Inputs)
            {
                if (!resources.TryGet(input.ResourceId, out _))
                {
                    errors.Add(
                        $"Recipe '{recipe.Key}' references unknown input resource '{input.ResourceId}'.");
                }
            }

            foreach (ProductionIngredient output in recipe.Outputs)
            {
                if (!resources.TryGet(output.ResourceId, out _))
                {
                    errors.Add(
                        $"Recipe '{recipe.Key}' references unknown output resource '{output.ResourceId}'.");
                }
            }
        }
    }

    private static void ValidateProductionMenus(
        FactionContentDefinition faction,
        BuildingDefinitionCatalog buildings,
        UnitDefinitionCatalog units,
        List<string> errors)
    {
        foreach (BuildingAvailability entry in faction.Buildings)
        {
            if (!buildings.TryGet(
                    entry.BuildingId,
                    out BuildingDefinition? building) ||
                !building.Capabilities.HasFlag(
                    BuildingCapability.UnitProduction))
            {
                continue;
            }

            IReadOnlyList<UnitId> menu =
                faction.GetUnitProductionMenu(
                    building,
                    units,
                    ContentAvailabilityTier.MechanizedWarfare);

            // A pad also serves without a unit of its own.
            if (menu.Count == 0 && !building.Capabilities.HasFlag(BuildingCapability.Helipad) && !building.Capabilities.HasFlag(BuildingCapability.Airfield))
            {
                errors.Add(
                    $"Unit production building '{building.Key}' has an empty production menu.");
            }
        }
    }

    private static void TryValidate(
        Action validation,
        string area,
        List<string> errors)
    {
        try
        {
            validation();
        }
        catch (Exception exception)
            when (exception is
                  ArgumentException or
                  InvalidOperationException)
        {
            errors.Add(
                $"{area}: {exception.Message}");
        }
    }
}
