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
        new("house_cottage_b", SettlementRole.Building, 10140, 8850, 9347),
        new("house_cottage_c", SettlementRole.Building, 10140, 8850, 9347),
        new("house_farm_b", SettlementRole.Building, 14140, 9450, 12948),
        new("house_farm_c", SettlementRole.Building, 14140, 9450, 12948),
        new("house_village_b", SettlementRole.Building, 11140, 12150, 9647),
        new("house_village_c", SettlementRole.Building, 11140, 12150, 9647),
        new("house_villa_b", SettlementRole.Building, 13000, 11550, 12300),
        new("house_villa_c", SettlementRole.Building, 13000, 11550, 12300),
        new("house_log_b", SettlementRole.Building, 9140, 9050, 8851),
        new("house_log_c", SettlementRole.Building, 9140, 9050, 8851),
        new("house_blue_b", SettlementRole.Building, 10140, 10050, 11952),
        new("house_blue_c", SettlementRole.Building, 10140, 10050, 11952),
        new("house_row_b", SettlementRole.Building, 19140, 11950, 9645),
        new("house_row_c", SettlementRole.Building, 19140, 11950, 9645),
        new("apartment_long_b", SettlementRole.Building, 48200, 18500, 13900),
        new("apartment_mid_b", SettlementRole.Building, 30200, 18500, 13900),
        new("apartment_tower_b", SettlementRole.Building, 21200, 29700, 16900),
        new("apartment_brick_b", SettlementRole.Building, 27200, 15700, 13900),
        new("shop_corner_b", SettlementRole.Building, 15240, 10150, 13550),
        new("shop_long_b", SettlementRole.Building, 24240, 6950, 13550),
        new("shop_tall_b", SettlementRole.Building, 12240, 16550, 13550),
        new("shop_plaster_b", SettlementRole.Building, 18240, 13350, 13550),
        new("hall_works_b", SettlementRole.Building, 44940, 13300, 22224),
        new("hall_store_b", SettlementRole.Building, 32940, 10800, 20219),
        new("barn_red_b", SettlementRole.Building, 19340, 10230, 12290),
        new("barn_dark_b", SettlementRole.Building, 25340, 9030, 11287),
        new("yard_woodpile", SettlementRole.Detail, 3000, 1520, 1430),
        new("yard_swing", SettlementRole.Detail, 3900, 2478, 1993),
        new("yard_slide", SettlementRole.Detail, 1100, 2900, 3257),
        new("yard_sandbox", SettlementRole.Detail, 3400, 450, 3400),
        new("yard_bench", SettlementRole.Detail, 1800, 905, 605),
        new("yard_dumpster", SettlementRole.Detail, 1800, 1950, 1500),
        new("yard_bins", SettlementRole.Detail, 2124, 1010, 1167),
        new("yard_well", SettlementRole.Detail, 2300, 2350, 1680),
        new("yard_greenhouse", SettlementRole.Detail, 3320, 2445, 4920),
        new("yard_antenna", SettlementRole.Detail, 2720, 9403, 3140),
        new("yard_laundry", SettlementRole.Detail, 4490, 1950, 900),
        new("yard_lean_to", SettlementRole.Detail, 2976, 2032, 1950),
        new("yard_vegetable_bed", SettlementRole.Detail, 3000, 480, 1800),
        new("yard_dog_house", SettlementRole.Detail, 1623, 1000, 1834),
        new("yard_coop", SettlementRole.Detail, 3485, 1600, 1500),
        new("yard_barrels", SettlementRole.Detail, 1830, 920, 1330),
        new("yard_pallets", SettlementRole.Detail, 1272, 900, 840),
        new("yard_pipes", SettlementRole.Detail, 2840, 1575, 3000),
        new("yard_cable_drum", SettlementRole.Detail, 1600, 1020, 1600),
        new("yard_scrap", SettlementRole.Detail, 3320, 1541, 2601),
        new("yard_bus_stop", SettlementRole.Detail, 4620, 2680, 1800),
        new("yard_kiosk", SettlementRole.Detail, 3400, 3100, 3000),
        new("yard_transformer", SettlementRole.Detail, 2500, 2600, 2100),
        new("yard_carpet_rack", SettlementRole.Detail, 2700, 1710, 1000),
        new("yard_trough", SettlementRole.Detail, 2580, 1323, 849),
        new("yard_cart", SettlementRole.Detail, 2220, 1340, 4812),
        new("yard_pumpkins", SettlementRole.Detail, 3040, 615, 2702),
        new("yard_log_pile", SettlementRole.Detail, 4213, 1667, 2140),
        new("yard_field_camp", SettlementRole.Detail, 4800, 1800, 5050),
        new("desert_house_small", SettlementRole.Building, 9200, 6050, 7250),
        new("desert_house", SettlementRole.Building, 12050, 8950, 8250),
        new("desert_house_wide", SettlementRole.Building, 14200, 6050, 9300),
        new("desert_house_tall", SettlementRole.Building, 10200, 8950, 9250),
        new("desert_house_step", SettlementRole.Building, 13200, 8950, 10250),
        new("desert_court_small", SettlementRole.Building, 18200, 6050, 12250),
        new("desert_court_large", SettlementRole.Building, 26200, 8950, 13250),
        new("desert_block_two", SettlementRole.Building, 16200, 8950, 12700),
        new("desert_block_three", SettlementRole.Building, 16200, 11850, 13700),
        new("desert_block_four", SettlementRole.Building, 20200, 14750, 13700),
        new("desert_block_five", SettlementRole.Building, 18200, 17650, 13700),
        new("desert_workshop", SettlementRole.Building, 16200, 8150, 9250),
        new("desert_market", SettlementRole.Building, 18200, 8150, 10300),
        new("desert_stalls", SettlementRole.Detail, 12800, 2800, 3400),
        new("desert_water_tower", SettlementRole.Building, 5150, 14500, 5000),
        new("desert_dome", SettlementRole.Building, 18800, 26438, 15800),
        new("desert_ruin", SettlementRole.Building, 12000, 7300, 9000),
        new("desert_ruin_low", SettlementRole.Building, 10000, 4400, 8000),
        new("desert_wall_clay", SettlementRole.Building, 15600, 4220, 760),
        new("desert_wall_stone", SettlementRole.Building, 15600, 3920, 760),
        new("desert_gate", SettlementRole.Detail, 17240, 3550, 3231),
        new("desert_garden", SettlementRole.Detail, 7941, 763, 5200),
        new("desert_boulders", SettlementRole.Detail, 3959, 1707, 3370),
    ]);

    private static readonly Dictionary<string, ushort> Indices =
        Models.Select((model, index) => (model.Name, index)).ToDictionary(m => m.Name, m => (ushort)m.index, StringComparer.Ordinal);

    public static ushort IndexOf(string name) => Indices[name];
}
