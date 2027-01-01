using System.Numerics;
using ForgeLine.Core;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>A resource field of a drawn map: its deposits, the yard for a depot and defences, and the road to it. Authoring only.</summary>
internal sealed record AuthoredField(BattlefieldResourceDepositDefinition[] Deposits, BattlefieldSiteDefinition Yard, BattlefieldRoadNodeDefinition Node, BattlefieldRoadEdgeDefinition Road)
{
    private const float Half = 48;

    /// <summary>Two equal fields that share the amount of the middle one where the plan has an odd number.</summary>
    /// <param name="turn">Nothing for the west side. For the east side the width, and the height if the map is turned instead of mirrored.</param>
    /// <param name="yard">The lot of the yard: north-west, north-east, south-west, south-east. The next ones hold ore, fuel and sand.</param>
    internal static AuthoredField[] Pair(string name, Vector2 center, float pitch, DepositPlan plan, Func<bool, Vector2> turn, int yard, int ore, int fuel, int sand, (string West, string East) road)
    {
        double share = ContestedShare(plan);
        return [.. Sides(name, turn, side =>
        {
            Vector2 Lot(int lot) => center + new Vector2(lot % 2 == 0 ? -pitch / 2 : pitch / 2, lot < 2 ? -pitch / 2 : pitch / 2);
            (ResourceId, string, int)[] kinds = [(ResourceIds.FerrousOre, "ferrous", ore), (ResourceIds.Volatiles, "volatiles", fuel), (ResourceIds.Silicates, "silicates", sand)];
            return Create(side.Key, side.Name, side.At(Lot(yard)), [.. kinds.Select((kind, type) => new BattlefieldResourceDepositDefinition($"{side.Key}.{kind.Item2}", kind.Item1, side.At(Lot(kind.Item3)),
                new(42, 4, 42), plan.Quantity(type, DepositPlan.ContestedAmount * share), DepositPlan.Rate(type, true), true))], side.East ? road.East : road.West);
        })];
    }

    internal static AuthoredField[] RarePair(string name, Vector2 yard, Vector2 deposit, DepositPlan plan, Func<bool, Vector2> turn, (string West, string East) road)
    {
        double share = plan.RareFields % 2 == 0 ? 1 : plan.RareFields / (plan.RareFields + 1.0);
        return [.. Sides("rare." + name, turn, side => Create(side.Key, side.Name, side.At(yard),
            [new($"{side.Key}.rare_elements", ResourceIds.RareElements, side.At(deposit), new(42, 4, 42), Math.Round(DepositPlan.RareAmount * share / 100) * 100, DepositPlan.RareRate, true)], side.East ? road.East : road.West))];
    }

    /// <summary>The deposits beside both bases with the amounts of the plan. The contested ones of the older map are left out.</summary>
    internal static IEnumerable<BattlefieldResourceDepositDefinition> Home(IEnumerable<BattlefieldResourceDepositDefinition> deposits, DepositPlan plan) =>
        deposits.Where(static deposit => !deposit.Contested).Select(deposit => deposit with { TotalQuantity = plan.Quantity(DepositPlan.Vital.ToList().IndexOf(deposit.ResourceId)) });

    /// <summary>Takes away what would stand on a deposit or in a yard.</summary>
    internal static BattlefieldWorldObjectDefinition[] Clear(AuthoredField[]? fields, IEnumerable<BattlefieldWorldObjectDefinition> objects)
    {
        if (fields is null) return [.. objects];
        Vector3[] lots = [.. fields.SelectMany(field => field.Deposits.Select(deposit => deposit.Center).Append(field.Yard.Position))];
        return [.. objects.Where(item => !Array.Exists(lots, lot => MathF.Max(MathF.Abs(item.Position.X - lot.X), MathF.Abs(item.Position.Z - lot.Z)) < Half + 12 + MathF.Max(item.Scale.X, item.Scale.Z) / 2))];
    }

    private static double ContestedShare(DepositPlan plan) => plan.ContestedFields % 2 == 0 ? 1 : plan.ContestedFields / (plan.ContestedFields + 1.0);

    private static AuthoredField Create(string key, string name, Vector3 yard, BattlefieldResourceDepositDefinition[] deposits, string road) => new(deposits,
        new(ProceduralStrategicLayoutGenerator.FieldPrefix + key, name, BattlefieldSiteKind.MiningOutpost, yard, new(new(yard.X - Half, -64, yard.Z - Half), new(yard.X + Half, 128, yard.Z + Half))),
        new(ProceduralStrategicLayoutGenerator.FieldPrefix + key, yard), new(ProceduralStrategicLayoutGenerator.FieldPrefix + key + "-link", road, ProceduralStrategicLayoutGenerator.FieldPrefix + key, 1, 110));

    private static IEnumerable<AuthoredField> Sides(string name, Func<bool, Vector2> turn, Func<(string Key, string Name, bool East, Func<Vector2, Vector3> At), AuthoredField> create)
    {
        foreach (bool east in new[] { false, true })
        {
            Vector2 size = turn(east);
            string side = east ? "east" : "west";
            yield return create(($"{side}.{name}", string.Join(' ', $"{side}.{name}.field".Split('.').Select(word => char.ToUpperInvariant(word[0]) + word[1..])), east,
                point => new(east ? size.X - point.X : point.X, 0, size.Y > 0 ? size.Y - point.Y : point.Y)));
        }
    }
}
