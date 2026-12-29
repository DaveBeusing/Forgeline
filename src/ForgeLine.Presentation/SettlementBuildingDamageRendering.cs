using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>Damage assets are separate from the immutable procedural model palette.</summary>
internal static class SettlementBuildingDamageCatalog
{
    private static readonly Dictionary<string, SettlementModel> Buildings = SettlementCatalog.Models
        .Where(model => model.Role == SettlementRole.Building).ToDictionary(model => model.AssetId, StringComparer.Ordinal);
    private static readonly int AdditionalLooks = checked(Buildings.Count * 3 + Buildings.Values.Count(IsLarge) * 4);

    internal static bool Contains(string? asset) => asset is not null && Buildings.ContainsKey(asset);
    internal static int DerivedAssetCount => AdditionalLooks;

    internal static int CollapseSections(string intactAsset) =>
        Buildings.TryGetValue(intactAsset, out SettlementModel? model) ? IsLarge(model) ? 4 : 1 :
            throw new ArgumentException("Collapse sections require an original settlement building asset.", nameof(intactAsset));

    private static bool IsLarge(SettlementModel model) => Math.Max(model.Width, model.Depth) >= 20_000 || model.Height >= 18_000;

    internal static string SectionAssetFor(string intactAsset, int section)
    {
        int count = CollapseSections(intactAsset);
        ArgumentOutOfRangeException.ThrowIfNegative(section);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(section, count);
        return count == 1 ? AssetFor(intactAsset, SettlementBuildingStage.Ruined) :
            SettlementCatalog.AssetPrefix + "damage." + intactAsset[SettlementCatalog.AssetPrefix.Length..] + ".collapse" + section;
    }

    internal static string AssetFor(string intactAsset, SettlementBuildingStage stage)
    {
        if (!Buildings.ContainsKey(intactAsset)) throw new ArgumentException("Damage requires an original settlement building asset.", nameof(intactAsset));
        string suffix = stage switch
        {
            SettlementBuildingStage.Intact => "",
            SettlementBuildingStage.Damaged => ".damaged",
            SettlementBuildingStage.Ruined => ".ruined",
            SettlementBuildingStage.Rubble => ".rubble",
            _ => throw new ArgumentOutOfRangeException(nameof(stage))
        };
        return suffix.Length == 0 ? intactAsset : SettlementCatalog.AssetPrefix + "damage." +
            intactAsset[SettlementCatalog.AssetPrefix.Length..] + suffix;
    }
}

/// <summary>Only copied knowledge selects another mesh. The source instance and gameplay geometry stay unchanged.</summary>
internal static class SettlementBuildingDamageRendering
{
    internal static RenderInstance Project(in RenderInstance original, SettlementPlan plan, SettlementBuildingKnowledgeSnapshot? knowledge)
    {
        if (knowledge is null || !SettlementDecoration.TryBuildingObjectIndex(plan, original.Decoration.StableId, out int index)) return original;
        SettlementBuildingStage stage = knowledge.Get(index).Stage;
        if (stage == SettlementBuildingStage.Intact) return original;
        string asset = original.Decoration.MeshAssetId ?? throw new InvalidOperationException("Settlement building has no original mesh.");
        float shade = stage switch { SettlementBuildingStage.Damaged => .9f, SettlementBuildingStage.Ruined => .72f, _ => .65f };
        return original with { Decoration = original.Decoration with
            { MeshAssetId = SettlementBuildingDamageCatalog.AssetFor(asset, stage), Tint = original.Decoration.Tint * shade } };
    }
}
