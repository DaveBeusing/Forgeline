namespace ForgeLine.Game;

/// <summary>What an object of a settlement does on the map.</summary>
public enum SettlementRole : byte
{
    /// <summary>Blocks vehicles and stays visible from far away.</summary>
    Building = 1,
    /// <summary>Cars, fences, lamps and other small objects without collision.</summary>
    Detail = 2,
    /// <summary>One tile of a field.</summary>
    Crop = 3,
    Tree = 4,
    Hedge = 5
}

/// <summary>One model of the settlement kit with its size in millimeters. The entrance faces +Z.</summary>
public sealed record SettlementModel(string Name, SettlementRole Role, int Width, int Height, int Depth)
{
    public string AssetId => SettlementCatalog.AssetPrefix + Name;
}

/// <summary>The models of build/Author-Settlement.py. The order is part of the map identity: append new models at the end.</summary>
public static class SettlementCatalog
{
    public const string AssetPrefix = "mesh.world.settlement.";
    /// <summary>Foundation below the entrance of every building.</summary>
    public const int FoundationMillimeters = 1500;

    public static IReadOnlyList<SettlementModel> Models { get; } = Array.AsReadOnly<SettlementModel>(
    [
        new("house_cottage", SettlementRole.Building, 10140, 8850, 9347),
        new("house_farm", SettlementRole.Building, 14140, 9450, 12948),
        new("house_village", SettlementRole.Building, 11140, 12150, 9647),
        new("house_villa", SettlementRole.Building, 13000, 11550, 12300),
        new("house_log", SettlementRole.Building, 9140, 9050, 8851),
        new("house_blue", SettlementRole.Building, 10140, 10050, 11952),
        new("house_row", SettlementRole.Building, 19140, 11950, 9645),
        new("house_shell", SettlementRole.Building, 10000, 7300, 8000),
        new("house_shell_low", SettlementRole.Building, 9000, 4400, 7000),
        new("apartment_long", SettlementRole.Building, 48200, 18500, 13900),
        new("apartment_mid", SettlementRole.Building, 30200, 18500, 13900),
        new("apartment_tower", SettlementRole.Building, 21200, 29700, 16900),
        new("apartment_brick", SettlementRole.Building, 27200, 15700, 13900),
        new("apartment_hit", SettlementRole.Building, 36200, 16800, 12200),
        new("shop_corner", SettlementRole.Building, 15240, 10150, 13550),
        new("shop_long", SettlementRole.Building, 24240, 6950, 13550),
        new("shop_tall", SettlementRole.Building, 12240, 16550, 13550),
        new("shop_plaster", SettlementRole.Building, 18240, 13350, 13550),
        new("office", SettlementRole.Building, 24300, 24700, 18300),
        new("hall_works", SettlementRole.Building, 44940, 13300, 22224),
        new("hall_store", SettlementRole.Building, 32940, 10800, 20219),
        new("hall_saw", SettlementRole.Building, 40000, 10500, 24000),
        new("hall_hit", SettlementRole.Building, 40120, 11114, 18076),
        new("barn_red", SettlementRole.Building, 19340, 10230, 12290),
        new("barn_dark", SettlementRole.Building, 25340, 9030, 11287),
        new("shed_wood", SettlementRole.Building, 5500, 4260, 4500),
        new("garage_row", SettlementRole.Building, 18500, 4260, 6500),
        new("church", SettlementRole.Building, 26870, 29500, 12094),
        new("silo", SettlementRole.Building, 13000, 17300, 6200),
        new("water_tower", SettlementRole.Building, 8800, 30500, 8800),
        new("smokestack", SettlementRole.Building, 6000, 37500, 6000),
        new("tank", SettlementRole.Building, 14500, 9500, 12100),
        new("car_sedan", SettlementRole.Detail, 1916, 1490, 4560),
        new("car_hatch", SettlementRole.Detail, 1821, 1489, 3960),
        new("car_wagon", SettlementRole.Detail, 1928, 1490, 4760),
        new("car_burnt", SettlementRole.Detail, 1915, 1291, 4500),
        new("van", SettlementRole.Detail, 2112, 2250, 5460),
        new("lorry", SettlementRole.Detail, 2500, 3100, 8060),
        new("bus", SettlementRole.Detail, 2600, 2958, 11060),
        new("container", SettlementRole.Detail, 2440, 2550, 6060),
        new("power_pole", SettlementRole.Detail, 2300, 8600, 320),
        new("street_lamp", SettlementRole.Detail, 320, 7250, 2220),
        new("fence_timber", SettlementRole.Detail, 6000, 1355, 170),
        new("fence_concrete", SettlementRole.Detail, 6240, 2400, 400),
        new("fence_stone", SettlementRole.Detail, 6240, 1300, 400),
        new("hedge", SettlementRole.Hedge, 1854, 2052, 7649),
        new("hay_bale", SettlementRole.Detail, 1240, 1500, 1500),
        new("field_wheat", SettlementRole.Crop, 7968, 850, 8000),
        new("field_crop", SettlementRole.Crop, 7587, 500, 8000),
        new("field_furrow", SettlementRole.Crop, 8033, 240, 8000),
        new("tree_autumn", SettlementRole.Tree, 9070, 10653, 9770),
        new("tree_summer", SettlementRole.Tree, 10804, 11558, 11428),
        new("tree_poplar", SettlementRole.Tree, 3580, 17680, 3255),
    ]);

    private static readonly Dictionary<string, ushort> Indices =
        Models.Select((model, index) => (model.Name, index)).ToDictionary(m => m.Name, m => (ushort)m.index, StringComparer.Ordinal);

    public static ushort IndexOf(string name) => Indices[name];
}
