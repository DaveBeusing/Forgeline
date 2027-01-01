using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Combat;

namespace ForgeLine.Presentation;

public enum ImpactSurface { Earth, Sand, Snow, Concrete, Brick, Wood, Metal, Water }

/// <summary>Presentation material mapping. Unknown content is ordinary earth, never a hidden target classification.</summary>
public static class ImpactSurfaces
{
    private static readonly HashSet<string> KnownSettlementModels = new(SettlementCatalog.Models.Select(x => x.Name), StringComparer.Ordinal);
    public static ImpactSurface FromMaterial(string? material)
    {
        if (string.IsNullOrWhiteSpace(material)) return ImpactSurface.Earth;
        ReadOnlySpan<char> text = material.AsSpan();
        int first = 0, priority = 0;
        ImpactSurface result = ImpactSurface.Earth;
        for (int end = 0; end <= text.Length; end++)
        {
            if (end < text.Length && text[end] is not ('.' or '_' or '-')) continue;
            ReadOnlySpan<char> token = text[first..end];
            first = end + 1;
            (int Rank, ImpactSurface Surface) match = Is(token, "water") ? (8, ImpactSurface.Water)
                : Is(token, "snow") || Is(token, "ice") ? (7, ImpactSurface.Snow)
                : Is(token, "sand") ? (6, ImpactSurface.Sand)
                : Is(token, "brick") || Is(token, "plaster") || Is(token, "terracotta") ? (5, ImpactSurface.Brick)
                : Is(token, "wood") || Is(token, "timber") || Is(token, "bark") ? (4, ImpactSurface.Wood)
                : Is(token, "concrete") || Is(token, "paved") ? (3, ImpactSurface.Concrete)
                : Is(token, "metal") || Is(token, "steel") ? (2, ImpactSurface.Metal) : (0, ImpactSurface.Earth);
            if (match.Rank > priority) { priority = match.Rank; result = match.Surface; }
        }
        return result;

        static bool Is(ReadOnlySpan<char> token, ReadOnlySpan<char> word) => token.Equals(word, StringComparison.OrdinalIgnoreCase);
    }

    public static VfxEffectKind Effect(ImpactSurface surface) => surface switch
    {
        ImpactSurface.Sand => VfxEffectKind.ImpactSand,
        ImpactSurface.Snow => VfxEffectKind.ImpactSnow,
        ImpactSurface.Concrete => VfxEffectKind.ImpactConcrete,
        ImpactSurface.Brick => VfxEffectKind.ImpactBrick,
        ImpactSurface.Wood => VfxEffectKind.ImpactWood,
        ImpactSurface.Metal => VfxEffectKind.ImpactMetal,
        ImpactSurface.Water => VfxEffectKind.ImpactWater,
        _ => VfxEffectKind.ImpactDirt
    };

    /// <summary>Only copied, currently known target metadata may be passed here.</summary>
    public static ImpactSurface? FromKnownTarget(TargetClass? target, string? material)
    {
        if (target is TargetClass.ArmoredVehicle or TargetClass.LightVehicle) return ImpactSurface.Metal;
        if (!string.IsNullOrWhiteSpace(material)) return FromMaterial(material);
        return target == TargetClass.Structure ? ImpactSurface.Concrete : null;
    }

    public static ImpactSurface FromTerrain(TerrainPresentationProfile? profile, Vector3 position, Vector3 normal)
    {
        if (profile is null) return ImpactSurface.Earth;
        if (profile.Water is { } water && water.Depth(position.X, position.Z) > 0) return ImpactSurface.Water;
        Span<float> weights = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
        profile.CalculateMaterialWeights(position, normal, weights);
        int dominant = 0;
        for (int i = 1; i < weights.Length; i++) if (weights[i] > weights[dominant]) dominant = i;
        TerrainMaterialDefinition material = profile.GetMaterial((TerrainMaterialSlot)dominant);
        return material.ImpactSurface ?? FromMaterial(material.AssetId);
    }

    public static ImpactSurface FromSettlementModel(SettlementModel model)
    {
        string name = model.Name;
        if (!KnownSettlementModels.Contains(name)) return FromMaterial(name);
        if (model.Role is SettlementRole.Tree or SettlementRole.Hedge || name.Contains("wood", StringComparison.Ordinal) ||
            name.Contains("log", StringComparison.Ordinal) || name.StartsWith("barn_", StringComparison.Ordinal)) return ImpactSurface.Wood;
        if (name.StartsWith("car_", StringComparison.Ordinal) || name.StartsWith("hall_", StringComparison.Ordinal) || name is "tank" or "station_hall" or "rail_arch" or "blast_furnace" or "gas_holder" or "container_crane" or "container_stack") return ImpactSurface.Metal;
        if (name.StartsWith("apartment_", StringComparison.Ordinal) && name != "apartment_brick" || name is "office" or "water_tower" or "silo" or "weir") return ImpactSurface.Concrete;
        return model.Role == SettlementRole.Building ? ImpactSurface.Brick : FromMaterial(name);
    }

    /// <summary>Static, authored model bounds at an already visible impact. No hidden entity state is consulted.</summary>
    public static ImpactSurface? FromSettlement(SettlementPlan plan, Vector3 position)
    {
        ImpactSurface? result = null;
        float smallest = float.PositiveInfinity;
        for (int i = 0; i < plan.Objects.Count; i++)
        {
            SettlementObject item = plan.Objects[i];
            SettlementModel model = SettlementCatalog.Models[item.Model];
            if (model.Role == SettlementRole.Crop) continue;
            float scale = item.ScalePermille * .001f;
            float halfX = model.Width * .0005f * scale, halfZ = model.Depth * .0005f * scale;
            Vector3 offset = position - new Vector3(item.X, item.Y, item.Z) * .001f;
            float reach = halfX + halfZ;
            if (MathF.Abs(offset.X) > reach || MathF.Abs(offset.Z) > reach || offset.Y < -.25f || offset.Y > model.Height * .001f * scale + .25f) continue;
            (float sin, float cos) = MathF.SinCos(item.YawCentidegrees * (MathF.PI / 18000));
            if (MathF.Abs(offset.X * cos - offset.Z * sin) > halfX || MathF.Abs(offset.X * sin + offset.Z * cos) > halfZ) continue;
            float area = halfX * halfZ;
            if (area >= smallest) continue;
            smallest = area;
            result = FromSettlementModel(model);
        }
        return result;
    }
}
