using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>How a broken item lies there.</summary>
/// <param name="Tilt">How far it has fallen over, in steps of <see cref="TiltStep"/>.</param>
/// <param name="EarlierTilt">The same in the picture before, for its motion.</param>
internal readonly record struct SceneryRest(SceneryFate Fate, byte Direction, ushort Tilt, ushort EarlierTilt)
{
    internal const float MostTilt = 2.1f, TiltStep = MostTilt / 4095, FlatShare = .3f;

    internal float Angle => Tilt * TiltStep;
    /// <summary>Three bits for the fate, four for the direction, twelve for each angle. The shader reads the same.</summary>
    internal uint Packed => (uint)Fate | (uint)Direction << 3 | (uint)Tilt << 7 | (uint)EarlierTilt << 19;
    internal static ushort Pack(float angle) => (ushort)MathF.Round(Math.Clamp(angle, 0, MostTilt) / TiltStep);
}

/// <summary>What a broken plant or vehicle looks like.</summary>
internal static class SceneryRuins
{
    private static readonly string[] Stumps = ["stump_a", "stump_b"], Trunks = ["dead_a", "dead_b"];
    private static readonly Dictionary<string, SettlementModel> Vehicles = SettlementCatalog.Models
        .Where(static model => model.Name is "car_sedan" or "car_hatch" or "car_wagon" or "van" or "lorry" or "bus").ToDictionary(static model => model.AssetId, StringComparer.Ordinal);

    internal static bool Has(in RenderInstance original) => IsTree(original) || original.Decoration.MeshAssetId is { } asset && Vehicles.ContainsKey(asset);

    /// <summary>The item with the model of its fate. It keeps its place and its turn.</summary>
    /// <param name="scale">The scale of the item against the usual size of its kind.</param>
    internal static RenderInstance Replace(in RenderInstance original, SceneryFate fate, float scale)
    {
        if (fate < SceneryFate.Stump || !Has(original)) return original;
        if (IsTree(original))
        {
            ForestModel tree = ForestCatalog.Find(original.Decoration.MeshAssetId)!;
            // The same kind of tree always leaves the same remains, so that few meshes are enough.
            ForestModel model = ForestCatalog.Get((fate == SceneryFate.Stump ? Stumps : Trunks)[tree.Height & 1]);
            return original with
            {
                Transform = original.Transform with { Scale = ForestPalette.Size(model, (model.Height - model.Foot) * .001f) * scale },
                WorldFeature = original.WorldFeature with { Kind = WorldPresentationKind.Prop },
                Decoration = original.Decoration with { MeshAssetId = model.AssetId, PivotHeight = ForestPalette.PivotHeight(model), IsSettlement = false }
            };
        }
        SettlementModel vehicle = Vehicles[original.Decoration.MeshAssetId!];
        // Large vehicles have no burnt model and only turn black.
        if (vehicle.Name is "van" or "lorry" or "bus") return original with { Decoration = original.Decoration with { Tint = original.Decoration.Tint * .16f } };
        SettlementModel burnt = SettlementCatalog.Models[SettlementCatalog.IndexOf("car_burnt")];
        return original with
        {
            Transform = original.Transform with { Scale = new Vector3(burnt.Width, burnt.Height, burnt.Depth) * (.001f * scale) },
            Decoration = original.Decoration with { MeshAssetId = burnt.AssetId }
        };
    }

    /// <summary>Turns an item to the side to which it has fallen.</summary>
    internal static RenderInstance Lay(in RenderInstance item, in SceneryRest rest)
    {
        RenderInstance broken = item with { Decoration = item.Decoration with { IsBroken = true } };
        if (rest.Fate == SceneryFate.Flattened) return broken with { Transform = item.Transform with { Scale = item.Transform.Scale with { Y = item.Transform.Scale.Y * SceneryRest.FlatShare } } };
        if (rest.Tilt == 0) return broken;
        Vector2 toward = new SceneryBreakPlace(default, rest.Direction).Toward;
        Quaternion turn = Quaternion.CreateFromAxisAngle(new(toward.Y, 0, -toward.X), rest.Angle);
        return broken with { Transform = item.Transform with { Rotation = Quaternion.Normalize(turn * item.Transform.Rotation) } };
    }

    private static bool IsTree(in RenderInstance original) => ForestCatalog.Find(original.Decoration.MeshAssetId)?.Plant is ForestPlant.Tree or ForestPlant.DeadTree;
}
