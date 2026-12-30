using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Shows the simple trees and shrubs of older maps with the plants of the forest kit. The maps keep their content and
/// their identity: position, height and turn stay, only the picture changes.
/// </summary>
internal static class ForestPalette
{
    private static readonly string[] Conifers = Names("spruce_a", "spruce_b", "spruce_c", "spruce_a", "spruce_b", "spruce_c", "pine_a", "pine_b", "pine_c");
    private static readonly string[] Broadleaves = Names("oak_a", "oak_b", "oak_c", "beech_a", "beech_b", "beech_c", "birch_a", "birch_b", "birch_c");
    private static readonly string[] Shrubs = Names("hazel", "hawthorn", "elder", "hawthorn", "juniper");
    private static readonly string[] Planted = Names("oak_b", "oak_a", "beech_b", "beech_a", "birch_b");
    private static readonly string[] Poplars = Names("poplar_a", "poplar_b", "poplar_c");

    private static string[] Names(params string[] names) => [.. names.Select(static n => ForestCatalog.Get(n).AssetId)];

    /// <summary>The plant that is drawn in place of a model of an older map, or null.</summary>
    internal static string? Replacement(string assetId, double pick, out bool autumn)
    {
        autumn = assetId == SettlementCatalog.AssetPrefix + "tree_autumn";
        string[]? choices = assetId switch
        {
            "mesh.world.vegetation.conifer" or "mesh.world.environment.conifer_swept" => Conifers,
            "mesh.world.vegetation.broadleaf" or "mesh.world.environment.broadleaf_asymmetric" => Broadleaves,
            "mesh.world.vegetation.scrub" => Shrubs,
            SettlementCatalog.AssetPrefix + "tree_autumn" or SettlementCatalog.AssetPrefix + "tree_summer" => Planted,
            SettlementCatalog.AssetPrefix + "tree_poplar" => Poplars,
            _ => null
        };
        return choices?[(int)(pick * choices.Length)];
    }

    /// <summary>Turns the scale of a plant into the size of its model at the same height.</summary>
    internal static Vector3 Size(ForestModel model, float heightMeters)
    {
        // The part below the ground does not count as height.
        float scale = heightMeters / (model.Height - model.Foot);
        return new(model.Width * scale, model.Height * scale, model.Width * scale);
    }

    internal static float PivotHeight(ForestModel model) => model.Foot / (float)model.Height;

    /// <summary>Gives a single plant of a hand-made map its new model.</summary>
    internal static bool TryDress(in RenderInstance instance, out RenderInstance dressed)
    {
        dressed = instance;
        if (instance.WorldFeature.Kind != WorldPresentationKind.Vegetation || instance.Decoration.IsSpecified ||
            !WorldPresentationCatalog.TryGet(instance.WorldFeature.Visual, out WorldPresentationDefinition definition)) return false;
        ulong identity = ((ulong)instance.Entity.Index << 32) | instance.DebugIdentity;
        if (Replacement(definition.MeshAssetId, VegetationRenderSettings.Rank(identity), out bool autumn) is not { } asset) return false;
        ForestModel model = ForestCatalog.Find(asset)!;
        dressed = instance with
        {
            Transform = instance.Transform with { Scale = Size(model, instance.Transform.Scale.Y) },
            Decoration = new(identity, asset, PivotHeight(model), 1) { Season = autumn ? ForestSeason.Autumn : ForestSeason.Summer }
        };
        return true;
    }
}
