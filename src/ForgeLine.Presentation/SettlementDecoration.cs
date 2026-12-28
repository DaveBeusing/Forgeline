using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Turns a settlement plan into the instanced scenery of its map chunks.</summary>
internal static class SettlementDecoration
{
    private const int ChunkMillimeters = 256_000;
    // Wild scenery uses its map cell as identity. This range lies far outside every map.
    private const ulong FirstIdentity = 0x5E00_0000_0000_0000;

    internal static Dictionary<ChunkCoordinate, (ScatterSpecies[] Species, ScatterInstance[] Instances)> CreateChunks(SettlementPlan plan, bool keepTrees = false,
        ITerrainQuery? ground = null)
    {
        var result = new Dictionary<ChunkCoordinate, (ScatterSpecies[], ScatterInstance[])>();
        var items = SettlementYards.Create(plan, ground).Select((item, index) => (Item: item, Identity: FirstIdentity + (ulong)index));
        foreach (var chunk in items.GroupBy(o => new ChunkCoordinate(o.Item.X / ChunkMillimeters, o.Item.Z / ChunkMillimeters)))
        {
            ushort[] models = [.. chunk.Select(o => o.Item.Model).Distinct().Order()];
            var instances = chunk.Select(o => new ScatterInstance(o.Identity, o.Item.X % ChunkMillimeters, o.Item.Y, o.Item.Z % ChunkMillimeters,
                (ushort)Array.BinarySearch(models, o.Item.Model), o.Item.YawCentidegrees, o.Item.ScalePermille, o.Item.Tint,
                keepTrees && SettlementCatalog.Models[o.Item.Model].Role is SettlementRole.Tree or SettlementRole.Hedge
                    ? ScatterClassification.Landmark : Classify(SettlementCatalog.Models[o.Item.Model])));
            result.Add(chunk.Key, ([.. models.Select(m => Species(SettlementCatalog.Models[m]))], [.. instances]));
        }
        return result;
    }

    /// <summary>A crop that the ground cover grows again. Furrows keep their full depth.</summary>
    internal static bool IsCrop(string assetId) => assetId is SettlementCatalog.AssetPrefix + "field_wheat" or SettlementCatalog.AssetPrefix + "field_crop";

    private static ScatterClassification Classify(SettlementModel model) => model.Role switch
    {
        SettlementRole.Tree => ScatterClassification.Tree,
        SettlementRole.Hedge => ScatterClassification.Shrub,
        SettlementRole.Building or SettlementRole.Crop => ScatterClassification.Landmark,
        _ => ScatterClassification.IndustrialProp
    };

    private static ScatterSpecies Species(SettlementModel model) => new(model.AssetId, Classify(model), model.Width, model.Height, model.Depth,
        RadiusMillimeters: 0, MinimumScalePermille: 1000, MaximumScalePermille: 1000, PivotHeightPermille: 0, Affinity: default);
}
