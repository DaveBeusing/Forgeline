using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Turns a settlement plan into the instanced scenery of its map chunks.</summary>
internal static class SettlementDecoration
{
    private const int ChunkMillimeters = 256_000;
    // Wild scenery uses its map cell as identity. This range lies far outside every map.
    private const ulong FirstIdentity = 0x5E00_0000_0000_0000;

    internal static ulong BuildingIdentity(int objectIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(objectIndex);
        return FirstIdentity + (uint)objectIndex;
    }

    internal static bool TryBuildingObjectIndex(SettlementPlan plan, ulong identity, out int objectIndex)
    {
        objectIndex = -1;
        if (identity < FirstIdentity || identity - FirstIdentity >= (ulong)plan.Objects.Count) return false;
        int index = (int)(identity - FirstIdentity);
        if (SettlementCatalog.Models[plan.Objects[index].Model].Role != SettlementRole.Building) return false;
        objectIndex = index; return true;
    }

    internal static Dictionary<ChunkCoordinate, (ScatterSpecies[] Species, ScatterInstance[] Instances)> CreateChunks(SettlementPlan plan, bool keepTrees = false,
        ITerrainQuery? ground = null, bool harvest = false)
    {
        var result = new Dictionary<ChunkCoordinate, (ScatterSpecies[], ScatterInstance[])>();
        SettlementObject[] roster = SettlementYards.Create(plan, ground, harvest);
        ValidatePlanPrefix(plan, roster);
        var items = roster.Select((item, index) => (Item: item, Identity: FirstIdentity + (ulong)index));
        foreach (var chunk in items.GroupBy(o => new ChunkCoordinate(o.Item.X / ChunkMillimeters, o.Item.Z / ChunkMillimeters)))
        {
            ushort[] models = [.. chunk.Select(o => o.Item.Model).Distinct().Order()];
            var instances = chunk.Select(o => new ScatterInstance(o.Identity, o.Item.X % ChunkMillimeters, o.Item.Y, o.Item.Z % ChunkMillimeters,
                (ushort)Array.BinarySearch(models, o.Item.Model), Yaw(o.Item), o.Item.ScalePermille, Tint(o.Item),
                keepTrees && SettlementCatalog.Models[o.Item.Model].Role is SettlementRole.Tree or SettlementRole.Hedge
                    ? ScatterClassification.Landmark : Classify(SettlementCatalog.Models[o.Item.Model])));
            result.Add(chunk.Key, ([.. models.Select(m => Species(SettlementCatalog.Models[m]))], [.. instances]));
        }
        return result;
    }

    /// <summary>Every second piece of a field lies the other way round, so that the same piece does not follow itself. Its rows keep their direction.</summary>
    internal static ushort Yaw(in SettlementObject item) => IsFieldPiece(item) && GroundCoverField.Noise(Place(item) / 2, 21) > .5f
        ? (ushort)((item.YawCentidegrees + 18000) % 36000) : item.YawCentidegrees;

    /// <summary>A field is lighter and darker over areas that are larger than its pieces. Their own brightness would show them as a grid.</summary>
    internal static byte Tint(in SettlementObject item) => IsFieldPiece(item)
        ? (byte)(205 + 50 * (.65f * GroundCoverField.Noise(Place(item) / 52, 22) + .35f * GroundCoverField.Noise(Place(item) / 23, 23))) : item.Tint;

    private static bool IsFieldPiece(in SettlementObject item) => SettlementCatalog.Models[item.Model].Role == SettlementRole.Crop;
    internal static bool IsField(string assetId) => ModelOf(assetId) is { } model && SettlementCatalog.Models[model].Role == SettlementRole.Crop;
    private static Vector2 Place(in SettlementObject item) => new(item.X / 1000f, item.Z / 1000f);

    private static void ValidatePlanPrefix(SettlementPlan plan, SettlementObject[] roster)
    {
        if (roster.Length < plan.Objects.Count) throw new InvalidOperationException("Settlement decoration lost its original plan prefix.");
        for (int index = 0; index < plan.Objects.Count; index++)
        {
            SettlementObject original = plan.Objects[index], displayed = roster[index];
            SettlementModel before = SettlementCatalog.Models[original.Model], after = SettlementCatalog.Models[displayed.Model];
            if (original.X != displayed.X || original.Y != displayed.Y || original.Z != displayed.Z ||
                original.YawCentidegrees != displayed.YawCentidegrees || original.ScalePermille != displayed.ScalePermille ||
                before.Role != after.Role || before.Width != after.Width || before.Height != after.Height || before.Depth != after.Depth)
                throw new InvalidOperationException("Settlement appearance variants must preserve their plan object's identity and pose.");
        }
    }

    /// <summary>The model of the settlement kit with this asset, or null.</summary>
    internal static ushort? ModelOf(string assetId) => Models.TryGetValue(assetId, out ushort model) ? model : null;
    private static readonly Dictionary<string, ushort> Models = SettlementCatalog.Models.Select(static (model, index) => (model.AssetId, index))
        .ToDictionary(static item => item.AssetId, static item => (ushort)item.index, StringComparer.Ordinal);

    /// <summary>A crop that the ground cover grows again. Furrows keep their full depth.</summary>
    internal static bool IsCrop(string assetId) => assetId is SettlementCatalog.AssetPrefix + "field_wheat" or SettlementCatalog.AssetPrefix + "field_crop";

    private static ScatterClassification Classify(SettlementModel model) => model.Role switch
    {
        SettlementRole.Tree => ScatterClassification.Tree,
        SettlementRole.Hedge => ScatterClassification.Shrub,
        SettlementRole.Building or SettlementRole.Crop => ScatterClassification.Landmark,
        // The arches of a bridge belong to the outline of the city and stay visible in the overview.
        _ when model.Name == PlaceRailways.ArchModel => ScatterClassification.Landmark,
        _ => ScatterClassification.IndustrialProp
    };

    private static ScatterSpecies Species(SettlementModel model) => new(model.AssetId, Classify(model), model.Width, model.Height, model.Depth,
        RadiusMillimeters: 0, MinimumScalePermille: 1000, MaximumScalePermille: 1000, PivotHeightPermille: 0, Affinity: default);
}
