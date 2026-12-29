namespace ForgeLine.World;

/// <summary>The clothes of the forest kit. In winter leafy trees are bare and conifers carry snow.
/// Golden is the autumn of the autumn climate, with a color for every kind of tree. Older maps keep the first one.
/// In a dry country palms, thorn trees and thorn bushes grow in place of all other plants.</summary>
public enum ForestSeason : byte { Summer, Autumn, Winter, Golden, Dry }

public enum ForestPlant : byte { Tree = 1, Shrub = 2, DeadTree = 3, Stump = 4 }

/// <summary>One plant of build/Author-Forest.py with its natural size in millimeters.</summary>
/// <param name="Width">Size of the square around the foot.</param>
/// <param name="Foot">How far the model continues below the ground.</param>
public sealed record ForestModel(string Name, ForestPlant Plant, int Width, int Height, int Foot)
{
    public string AssetId { get; } = ForestCatalog.AssetPrefix + Name;
}

/// <summary>The plants of the forest kit. A test compares the sizes with the exported models.</summary>
public static class ForestCatalog
{
    public const string AssetPrefix = "mesh.world.forest.";
    public const string SummerMaterialId = "material.world.forest.summer", AutumnMaterialId = "material.world.forest.autumn", WinterMaterialId = "material.world.winter.forest", GoldenMaterialId = "material.world.autumn.forest";
    /// <summary>The last level is a card with pictures of the plant, which has materials of its own.</summary>
    public const int CardLevel = Levels - 1;
    public const string SummerCardMaterialId = "material.world.forest.views_summer", AutumnCardMaterialId = "material.world.forest.views_autumn", WinterCardMaterialId = "material.world.winter.forest_views", GoldenCardMaterialId = "material.world.autumn.forest_views";

    public static string MaterialFor(ForestSeason season, bool card) => season switch
    {
        ForestSeason.Autumn => card ? AutumnCardMaterialId : AutumnMaterialId,
        ForestSeason.Golden => card ? GoldenCardMaterialId : GoldenMaterialId,
        ForestSeason.Winter => card ? WinterCardMaterialId : WinterMaterialId,
        _ => card ? SummerCardMaterialId : SummerMaterialId
    };

    /// <summary>Detail levels of a tree, from near to the flat distant view. Stumps have no flat view.</summary>
    public const int Levels = 4;

    public static IReadOnlyList<ForestModel> Models { get; } =
    [
        new("oak_a", ForestPlant.Tree, 17458, 16725, 320),
        new("oak_b", ForestPlant.Tree, 16916, 14608, 290),
        new("oak_c", ForestPlant.Tree, 17163, 18544, 265),
        new("beech_a", ForestPlant.Tree, 14961, 18942, 289),
        new("beech_b", ForestPlant.Tree, 14658, 16143, 281),
        new("beech_c", ForestPlant.Tree, 15563, 21887, 267),
        new("birch_a", ForestPlant.Tree, 9216, 15637, 265),
        new("birch_b", ForestPlant.Tree, 8241, 13291, 285),
        new("birch_c", ForestPlant.Tree, 9533, 17206, 282),
        new("poplar_a", ForestPlant.Tree, 7777, 21078, 275),
        new("poplar_b", ForestPlant.Tree, 7033, 18091, 268),
        new("poplar_c", ForestPlant.Tree, 8218, 23471, 299),
        new("spruce_a", ForestPlant.Tree, 9304, 20079, 1079),
        new("spruce_b", ForestPlant.Tree, 8223, 15891, 1391),
        new("spruce_c", ForestPlant.Tree, 10645, 24591, 1591),
        new("pine_a", ForestPlant.Tree, 10963, 18609, 278),
        new("pine_b", ForestPlant.Tree, 10329, 15882, 278),
        new("pine_c", ForestPlant.Tree, 11222, 21151, 283),
        new("hazel", ForestPlant.Shrub, 6347, 4863, 226),
        new("hawthorn", ForestPlant.Shrub, 5447, 4289, 474),
        new("elder", ForestPlant.Shrub, 4116, 3084, 233),
        new("juniper", ForestPlant.Shrub, 2757, 2919, 350),
        new("dead_a", ForestPlant.DeadTree, 11489, 10777, 957),
        new("dead_b", ForestPlant.DeadTree, 9334, 8643, 290),
        new("stump_a", ForestPlant.Stump, 1825, 809, 150),
        new("stump_b", ForestPlant.Stump, 1303, 609, 150),
        new("palm_a", ForestPlant.Tree, 7194, 11052, 260),
        new("palm_b", ForestPlant.Tree, 6925, 8802, 259),
        new("palm_c", ForestPlant.Tree, 8395, 13560, 262),
        new("acacia_a", ForestPlant.Tree, 11285, 6612, 261),
        new("acacia_b", ForestPlant.Tree, 8509, 5494, 265),
        new("thorn_a", ForestPlant.Shrub, 4056, 2184, 353),
        new("thorn_b", ForestPlant.Shrub, 2984, 2082, 555),
    ];

    private static readonly Dictionary<string, ForestModel> ByAsset = Models.ToDictionary(static m => m.AssetId, StringComparer.Ordinal);

    public static ForestModel Get(string name) => ByAsset[AssetPrefix + name];
    public static ForestModel? Find(string? assetId) => assetId is not null && ByAsset.TryGetValue(assetId, out ForestModel? model) ? model : null;
}
