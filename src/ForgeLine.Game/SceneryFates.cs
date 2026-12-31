using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What is left of a plant or an object after a vehicle or a shell has hit its place.</summary>
public enum SceneryFate : byte
{
    Stands = 0,
    /// <summary>Lies on its side.</summary>
    Fallen = 1,
    /// <summary>Pressed to the ground.</summary>
    Flattened = 2,
    Gone = 3,
    /// <summary>A tree that has lost its trunk.</summary>
    Stump = 4,
    /// <summary>The trunk of a tree without its leaves.</summary>
    Trunk = 5,
    /// <summary>A burnt-out vehicle.</summary>
    Burnt = 6
}

/// <summary>Decides which objects of a settlement break, for the cover of the match and for the picture alike.</summary>
public static class SceneryFates
{
    /// <summary>Higher trees do not give way to a vehicle.</summary>
    public const float SmallTreeMeters = 9;
    // Long things break as a whole when one of three places along them is hit.
    private const float LongMeters = 3, OuterShare = .35f;

    private static readonly (SceneryFate Crushed, SceneryFate Blasted)[] s_models = [.. SettlementCatalog.Models.Select(static model => Rule(model))];

    /// <param name="heightMeters">The height of the plant as it stands there.</param>
    public static SceneryFate OfTree(SceneryBreak breaks, float heightMeters, bool keepsStump) =>
        (breaks & SceneryBreak.Blasted) != 0 ? keepsStump ? SceneryFate.Stump : SceneryFate.Trunk
        : (breaks & SceneryBreak.Crushed) != 0 && heightMeters <= SmallTreeMeters ? SceneryFate.Fallen : SceneryFate.Stands;

    public static SceneryFate OfShrub(SceneryBreak breaks) =>
        (breaks & SceneryBreak.Blasted) != 0 ? SceneryFate.Gone : (breaks & SceneryBreak.Crushed) != 0 ? SceneryFate.Fallen : SceneryFate.Stands;

    public static bool CanBreak(in SettlementObject item) => s_models[item.Model] != default;

    public static (SceneryFate Fate, byte Direction) Of(in SettlementObject item, Func<Vector2, SceneryBreakPlace> at)
    {
        ArgumentNullException.ThrowIfNull(at);
        (SceneryFate crushed, SceneryFate blasted) = s_models[item.Model];
        if (crushed == SceneryFate.Stands && blasted == SceneryFate.Stands) return default;
        SceneryBreakPlace hit = default;
        Span<Vector2> places = stackalloc Vector2[3];
        foreach (Vector2 place in places[..Places(item, places)])
        {
            SceneryBreakPlace found = at(place);
            if ((found.Breaks & SceneryBreak.Blasted) != 0) { hit = found; break; }
            if (hit.Breaks == 0) hit = found;
        }
        if (hit.Breaks == 0) return default;
        SettlementModel model = SettlementCatalog.Models[item.Model];
        SceneryFate fate = model.Role == SettlementRole.Tree ? OfTree(hit.Breaks, model.Height * item.ScalePermille * 1e-6f, (item.X + item.Z & 1) == 0)
            : (hit.Breaks & SceneryBreak.Blasted) != 0 ? blasted : crushed;
        return (fate, hit.Direction);
    }

    /// <summary>The places along an object that decide about it.</summary>
    internal static int Places(in SettlementObject item, Span<Vector2> places)
    {
        SettlementModel model = SettlementCatalog.Models[item.Model];
        SolidBox box = SolidObstacles.Of(item);
        places[0] = box.Middle;
        if (model.Role == SettlementRole.Tree || MathF.Max(box.Half.X, box.Half.Y) * 2 <= LongMeters) return 1;
        Vector2 along = (box.Half.X >= box.Half.Y ? box.Across * box.Half.X : box.Ahead * box.Half.Y) * (OuterShare * 2);
        places[1] = box.Middle - along; places[2] = box.Middle + along;
        return 3;
    }

    private static (SceneryFate, SceneryFate) Rule(SettlementModel model) => model.Role switch
    {
        SettlementRole.Tree => (SceneryFate.Fallen, SceneryFate.Stump),
        SettlementRole.Hedge => (SceneryFate.Fallen, SceneryFate.Gone),
        SettlementRole.Detail => model.Name switch
        {
            "street_lamp" or "power_pole" or "yard_antenna" => (SceneryFate.Fallen, SceneryFate.Fallen),
            "fence_timber" or "fence_concrete" or "fence_stone" => (SceneryFate.Fallen, SceneryFate.Gone),
            "car_sedan" or "car_hatch" or "car_wagon" or "van" => (SceneryFate.Flattened, SceneryFate.Burnt),
            "car_burnt" => (SceneryFate.Flattened, SceneryFate.Stands),
            "lorry" or "bus" => (SceneryFate.Stands, SceneryFate.Burnt),
            "container" or "desert_gate" or "desert_boulders" or "old_trench" or "old_crater" or "rail_arch" => default,
            _ => (SceneryFate.Flattened, SceneryFate.Gone)
        },
        _ => default
    };
}
