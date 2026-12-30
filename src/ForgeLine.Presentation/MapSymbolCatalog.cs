using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>How units and buildings are marked on the map, in lists and in production.</summary>
public enum MapSymbolMode : byte { Military, Pictures, Both }

/// <summary>Side of an object. It decides the shape of the frame, so it is readable without color.</summary>
public enum MapSide : byte { Own, Enemy, Neutral, Unknown }

/// <summary>
/// Military map symbols: a frame for the side, and a sign for the type. The shapes come from
/// build/Author-MapSymbols.py. A new unit or building needs a sign here; a test fails without one.
/// </summary>
internal static class MapSymbolCatalog
{
    private static readonly int[] Sizes = [16, 24, 32, 48, 64];
    private static readonly string[] Structures = Sprites("structure");
    /// <summary>Plain field behind numbers and names, so that they stay readable on other symbols.</summary>
    internal static readonly string Plate = Sprites("plate")[0];
    private static readonly string[] Soldiers = Sprites("soldier");
    private static readonly string[][] Frames = [.. new[] { "", "_reported" }
        .SelectMany(suffix => Enum.GetNames<MapSide>().Select(side => Sprites("frame_" + side.ToLowerInvariant() + suffix)))];
    private static readonly string[][] Signs = [.. Enum.GetValues<RtsUiIcon>().Where(IsType).Select(icon => Sprites("sign_" + Name(icon)))];
    private static readonly UnitDefinitionCatalog UnitDefinitions = DirectorateContent.CreateUnitCatalog();
    private static readonly BuildingDefinitionCatalog BuildingDefinitions = InitialBuildingDefinitions.CreateCatalog();
    private static readonly ResourceManager Texts = new("ForgeLine.Presentation.MapSymbolText", typeof(MapSymbolCatalog).Assembly);

    internal static IEnumerable<string> RequiredSprites => Frames.Concat(Signs).Append(Structures).Append(Soldiers).SelectMany(ids => ids).Append(Plate);

    /// <summary>True for every symbol, including one whose type is not known.</summary>
    internal static bool IsSymbol(RtsUiIcon icon) => icon >= RtsUiIcon.SymbolUnidentified;
    internal static bool IsType(RtsUiIcon icon) => icon > RtsUiIcon.SymbolUnidentified;
    internal static bool IsStructure(RtsUiIcon icon) => icon >= RtsUiIcon.SymbolCommand;

    internal static string Frame(MapSide side, bool reported, float pixels) => Frames[(int)side + (reported ? 4 : 0)][Step(pixels)];
    internal static string Sign(RtsUiIcon icon, float pixels) => Signs[icon - RtsUiIcon.SymbolUnidentified - 1][Step(pixels)];
    internal static string Soldier(float pixels) => Soldiers[Step(pixels)];
    internal static string Structure(float pixels) => Structures[Step(pixels)];

    internal static RtsUiIcon Unit(UnitId unit) => unit switch
    {
        var id when id == UnitIds.RifleSquad => RtsUiIcon.SymbolInfantry,
        var id when id == UnitIds.MachineGunTeam => RtsUiIcon.SymbolMachineGun,
        var id when id == UnitIds.AntiTankTeam => RtsUiIcon.SymbolAntiTank,
        var id when id == UnitIds.MortarTeam => RtsUiIcon.SymbolMortar,
        var id when id == UnitIds.FieldMedic => RtsUiIcon.SymbolMedic,
        var id when id == UnitIds.CombatEngineer => RtsUiIcon.SymbolEngineer,
        var id when id == UnitIds.InfantryFightingVehicle => RtsUiIcon.SymbolInfantryCarrier,
        var id when id == UnitIds.ScoutVehicle => RtsUiIcon.SymbolReconnaissance,
        var id when id == UnitIds.MainBattleTank => RtsUiIcon.SymbolArmor,
        var id when id == UnitIds.MobileArtillery => RtsUiIcon.SymbolArtillery,
        var id when id == UnitIds.CargoTruck => RtsUiIcon.SymbolCargo,
        var id when id == UnitIds.SupplyTruck => RtsUiIcon.SymbolSupply,
        var id when id == UnitIds.FlakTank => RtsUiIcon.SymbolAirDefence,
        var id when id == UnitIds.MarksmanTeam => RtsUiIcon.SymbolMarksman,
        var id when id == UnitIds.ReconDrone => RtsUiIcon.SymbolDrone,
        var id when id == UnitIds.ReconTeam => RtsUiIcon.SymbolObserver,
        var id when id == UnitIds.AssaultSquad => RtsUiIcon.SymbolAssault,
        var id when id == UnitIds.PatrolVehicle => RtsUiIcon.SymbolPatrolVehicle,
        var id when id == UnitIds.TroopTruck => RtsUiIcon.SymbolTroopTruck,
        var id when id == UnitIds.ArmouredCarrier => RtsUiIcon.SymbolTroopCarrier,
        var id when id == UnitIds.MissileCarrier => RtsUiIcon.SymbolMissileCarrier,
        var id when id == UnitIds.DroneTeam => RtsUiIcon.SymbolDroneTeam,
        var id when id == UnitIds.AttackDrone => RtsUiIcon.SymbolAttackDrone,
        var id when id == UnitIds.JammingVehicle => RtsUiIcon.SymbolJamming,
        var id when id == UnitIds.LightTank => RtsUiIcon.SymbolLightArmor,
        var id when id == UnitIds.AssaultTank => RtsUiIcon.SymbolHeavyArmor,
        _ => UnitDefinitions.TryGet(unit, out UnitDefinition? definition) ? Branch(definition) : RtsUiIcon.SymbolUnidentified
    };

    /// <summary>The sign of the branch, for a unit type that has no line of its own above.</summary>
    internal static RtsUiIcon Branch(UnitDefinition unit) =>
        unit.IsSupplyTruck ? RtsUiIcon.SymbolSupply :
        unit.CargoCapacity > 0 ? RtsUiIcon.SymbolCargo :
        unit.Flight is not null ? RtsUiIcon.SymbolAircraft :
        unit.RequiredProductionCapability == UnitProductionCapability.Infantry ? RtsUiIcon.SymbolInfantry :
        unit.ArtilleryWeaponId.IsSpecified ? RtsUiIcon.SymbolArtillery : RtsUiIcon.SymbolLightArmor;

    /// <summary>Conveyor pieces are infrastructure without a type of their own.</summary>
    internal static RtsUiIcon Building(BuildingId building) => building switch
    {
        var id when id == BuildingIds.CommandCore => RtsUiIcon.SymbolCommand,
        var id when id == BuildingIds.PowerPlant => RtsUiIcon.SymbolPower,
        var id when id == BuildingIds.Extractor => RtsUiIcon.SymbolExtraction,
        var id when id == BuildingIds.StorageDepot => RtsUiIcon.SymbolStorage,
        var id when id == BuildingIds.Smelter => RtsUiIcon.SymbolSmelter,
        var id when id == BuildingIds.Refinery => RtsUiIcon.SymbolRefinery,
        var id when id == BuildingIds.ElectronicsPlant => RtsUiIcon.SymbolElectronics,
        var id when id == BuildingIds.LogisticsHub => RtsUiIcon.SymbolLogisticsHub,
        var id when id == BuildingIds.AmmunitionPlant => RtsUiIcon.SymbolAmmunition,
        var id when id == BuildingIds.SupplyDepot => RtsUiIcon.SymbolSupplyDepot,
        var id when id == BuildingIds.Barracks => RtsUiIcon.SymbolInfantryProduction,
        var id when id == BuildingIds.VehicleFactory => RtsUiIcon.SymbolVehicleProduction,
        var id when id == BuildingIds.Radar => RtsUiIcon.SymbolRadar,
        var id when id == BuildingIds.Trench || id == BuildingIds.BarrierWall => RtsUiIcon.SymbolFortification,
        var id when id == BuildingIds.WeaponPosition => RtsUiIcon.SymbolGunPosition,
        var id when id == BuildingIds.AidStation => RtsUiIcon.SymbolAidStation,
        var id when id == BuildingIds.BarbedWire => RtsUiIcon.SymbolBarbedWire,
        var id when id == BuildingIds.TankTraps => RtsUiIcon.SymbolTankTraps,
        var id when id == BuildingIds.Minefield => RtsUiIcon.SymbolMinefield,
        var id when id == BuildingIds.Bunker => RtsUiIcon.SymbolBunker,
        _ => BuildingDefinitions.TryGet(building, out BuildingDefinition? definition) ? Purpose(definition) : RtsUiIcon.SymbolUnidentified
    };

    /// <summary>Works that stand in long lines. The minimap draws them smaller.</summary>
    internal static bool IsFieldWork(BuildingId building) => building == BuildingIds.Trench || building == BuildingIds.BarrierWall ||
        building == BuildingIds.BarbedWire || building == BuildingIds.TankTraps || building == BuildingIds.Minefield;

    /// <summary>The sign of the main purpose, for a building type that has no line of its own above.</summary>
    internal static RtsUiIcon Purpose(BuildingDefinition building)
    {
        bool Has(BuildingCapability capability) => (building.Capabilities & capability) != 0;
        return Has(BuildingCapability.Command) ? RtsUiIcon.SymbolCommand :
            Has(BuildingCapability.UnitProduction) ? RtsUiIcon.SymbolVehicleProduction :
            Has(BuildingCapability.Radar) ? RtsUiIcon.SymbolRadar :
            Has(BuildingCapability.PowerGeneration) ? RtsUiIcon.SymbolPower :
            Has(BuildingCapability.Extraction) ? RtsUiIcon.SymbolExtraction :
            Has(BuildingCapability.Processing) ? RtsUiIcon.SymbolSmelter :
            Has(BuildingCapability.Supply) ? RtsUiIcon.SymbolSupplyDepot :
            Has(BuildingCapability.Distribution) ? RtsUiIcon.SymbolLogisticsHub :
            Has(BuildingCapability.Storage) ? RtsUiIcon.SymbolStorage : RtsUiIcon.SymbolFortification;
    }

    /// <summary>The type that a report names. A sensor contact without identification has none.</summary>
    internal static RtsUiIcon Report(uint identityKey) =>
        BattlefieldContactIdentity.TryGetBuilding(identityKey, out BuildingId building) ? Building(building) : Unit(new(identityKey));

    /// <summary>The simple picture with the same meaning, for players who prefer pictures.</summary>
    internal static RtsUiIcon Picture(RtsUiIcon symbol) => symbol switch
    {
        RtsUiIcon.SymbolUnidentified => RtsUiIcon.MinimapDetectedContact,
        RtsUiIcon.SymbolEngineer => RtsUiIcon.UnitRepair,
        RtsUiIcon.SymbolMedic => RtsUiIcon.UnitMedic,
        RtsUiIcon.SymbolReconnaissance or RtsUiIcon.SymbolHelicopter or RtsUiIcon.SymbolAircraft => RtsUiIcon.UnitReconnaissance,
        RtsUiIcon.SymbolArmor => RtsUiIcon.UnitArmor,
        RtsUiIcon.SymbolLightArmor => RtsUiIcon.UnitLightTank,
        RtsUiIcon.SymbolHeavyArmor => RtsUiIcon.UnitAssaultTank,
        RtsUiIcon.SymbolInfantryCarrier => RtsUiIcon.UnitInfantryVehicle,
        RtsUiIcon.SymbolMortar => RtsUiIcon.UnitMortar,
        RtsUiIcon.SymbolAirDefence => RtsUiIcon.UnitAirDefence,
        RtsUiIcon.SymbolArtillery or RtsUiIcon.SymbolGunPosition => RtsUiIcon.UnitArtillery,
        RtsUiIcon.SymbolCargo or RtsUiIcon.SymbolSupply => RtsUiIcon.UnitLogistics,
        RtsUiIcon.SymbolMachineGun => RtsUiIcon.UnitMachineGun,
        RtsUiIcon.SymbolAntiTank => RtsUiIcon.UnitAntiTank,
        RtsUiIcon.SymbolInfantry => RtsUiIcon.UnitInfantry,
        RtsUiIcon.SymbolMarksman => RtsUiIcon.UnitMarksman,
        RtsUiIcon.SymbolObserver => RtsUiIcon.UnitObserver,
        RtsUiIcon.SymbolAssault => RtsUiIcon.UnitAssault,
        RtsUiIcon.SymbolPatrolVehicle => RtsUiIcon.UnitPatrol,
        RtsUiIcon.SymbolTroopTruck => RtsUiIcon.UnitTroopTruck,
        RtsUiIcon.SymbolTroopCarrier => RtsUiIcon.UnitArmouredCarrier,
        RtsUiIcon.SymbolMissileCarrier => RtsUiIcon.UnitMissileCarrier,
        RtsUiIcon.SymbolDroneTeam => RtsUiIcon.UnitStrikeDrone,
        RtsUiIcon.SymbolAttackDrone => RtsUiIcon.UnitStrikeDrone,
        RtsUiIcon.SymbolJamming => RtsUiIcon.UnitJammer,
        RtsUiIcon.SymbolDrone => RtsUiIcon.UnitDrone,
        RtsUiIcon.SymbolCommand or RtsUiIcon.SymbolRadar => RtsUiIcon.BuildingCommand,
        RtsUiIcon.SymbolExtraction => RtsUiIcon.BuildingExtraction,
        RtsUiIcon.SymbolSmelter or RtsUiIcon.SymbolRefinery or RtsUiIcon.SymbolElectronics or RtsUiIcon.SymbolAmmunition => RtsUiIcon.BuildingProcessing,
        RtsUiIcon.SymbolVehicleProduction or RtsUiIcon.SymbolInfantryProduction => RtsUiIcon.BuildingFactory,
        RtsUiIcon.SymbolStorage => RtsUiIcon.BuildingStorage,
        RtsUiIcon.SymbolSupplyDepot or RtsUiIcon.SymbolLogisticsHub or RtsUiIcon.SymbolAidStation => RtsUiIcon.BuildingSupply,
        RtsUiIcon.SymbolPower => RtsUiIcon.BuildingPower,
        RtsUiIcon.SymbolFortification or RtsUiIcon.SymbolBarbedWire or RtsUiIcon.SymbolTankTraps or RtsUiIcon.SymbolMinefield or RtsUiIcon.SymbolBunker => RtsUiIcon.CommandHold,
        _ => symbol
    };

    internal static Vector4 Color(MapSide side, TacticalDisplaySettings settings) => side switch
    {
        MapSide.Own => settings.TeamColor(false, ForgeLineUiPalette.Own),
        MapSide.Enemy => settings.TeamColor(true, ForgeLineUiPalette.Enemy),
        MapSide.Neutral => settings.TeamPalette == TacticalTeamPalette.Grayscale ? new(.75f, .75f, .75f, 1) : ForgeLineUiPalette.Neutral,
        _ => settings.TeamPalette == TacticalTeamPalette.Grayscale ? new(.85f, .85f, .85f, 1) : ForgeLineUiPalette.Unknown
    };

    /// <summary>Name of a type in the language of the player.</summary>
    internal static string Label(RtsUiIcon symbol) => Texts.GetString(symbol.ToString(), CultureInfo.CurrentUICulture) ?? Name(symbol).Replace('_', ' ').ToUpperInvariant();
    internal static string Label(MapSide side) => Texts.GetString(side.ToString(), CultureInfo.CurrentUICulture) ?? side.ToString().ToUpperInvariant();
    internal static string Text(string key) => Texts.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    /// <summary>Dots and strokes above the frame, as on military maps: two dots, three dots, one, two or three strokes.</summary>
    internal static (int Marks, bool Strokes) GroupSize(int count) => count switch
    {
        < 2 => (0, false),
        < 4 => (2, false),
        < 10 => (3, false),
        < 30 => (1, true),
        < 90 => (2, true),
        _ => (3, true)
    };

    private static string[] Sprites(string name) => [.. Sizes.Select(size => $"ui.symbol.directorate.{name}.p{size}")];
    private static int Step(float pixels) => pixels <= 18 ? 0 : pixels <= 27 ? 1 : pixels <= 38 ? 2 : pixels <= 54 ? 3 : 4;
    private static string Name(RtsUiIcon icon) => string.Concat(icon.ToString()["Symbol".Length..]
        .Select((letter, index) => char.IsUpper(letter) && index > 0 ? "_" + char.ToLowerInvariant(letter) : char.ToLowerInvariant(letter).ToString()));
}
