using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// The contested fields of a map: three deposits around a yard for a depot and defences, or one deposit of Rare Elements with a yard.
/// They lie along the line that both sides reach equally fast. Rivers keep them on the banks, each with an equal partner on the other side.
/// </summary>
public static partial class ProceduralStrategicLayoutGenerator
{
    public const string FieldPrefix = "field.";
    /// <summary>How much longer the way of one side to a field may be, unless the other side has an equal partner.</summary>
    public const float LargestFieldRatio = 1.15f;
    private const float WidePitch = 128, NarrowPitch = 2 * 48, FieldLot = 48, RiverBank = 224, LargestLead = .08f, LargestDepositLead = .2f;
    private const int GroundChoices = 12;
    // Coarse steps are enough, because the lots of a field are larger.
    private static readonly (int X, int Z)[] FieldOffsets =
        [.. from z in Enumerable.Range(-24, 49) from x in Enumerable.Range(-24, 49)
            orderby x * x + z * z, z, x select (x * 32, z * 32)];
    private static readonly (int X, int Z)[] Lots = [(-1, -1), (1, -1), (-1, 1), (1, 1)];
    // Which lot is the yard, and which one holds each kind of resource.
    private static readonly int[][] Arrangements =
        [.. from yard in Enumerable.Range(0, 4) from ore in Enumerable.Range(0, 4) from fuel in Enumerable.Range(0, 4) from sand in Enumerable.Range(0, 4)
            where new[] { yard, ore, fuel, sand }.Distinct().Count() == 4 select new[] { yard, ore, fuel, sand }];

    /// <summary>Whether a site is the yard of a resource field.</summary>
    public static bool IsField(in BattlefieldSiteDefinition site) => site.Key.StartsWith(FieldPrefix, StringComparison.Ordinal);

    private static Placement WithFields(Placement placement, TerrainWorld terrain, DepositPlan? plan, RiverPlan? water, CancellationToken cancellationToken)
    {
        if (plan is null) return placement;
        float width = terrain.WorldBounds.Maximum.X, height = terrain.WorldBounds.Maximum.Z;
        var (center, country) = Country(water, height);
        bool coast = water?.Coast is not null;
        Vector3 first = placement.Starts[0].Position, second = placement.Starts[1].Position;
        var middle = new Vector2(width / 2, center);
        var line = Vector2.Normalize(new(first.Z - second.Z, second.X - first.X));
        float reach = MathF.Min(country * .4f / MathF.Abs(line.Y), line.X == 0 ? float.MaxValue : width * .36f / MathF.Abs(line.X));
        bool oneRiver = water?.Rivers.Length == 1;
        List<AxisAlignedBounds> used =
        [
            .. placement.Starts.Select(s => s.BuildArea), .. placement.Resources.Select(r => Bounds(r.Center.X, r.Center.Z, FieldLot)), .. placement.Sites.Select(s => s.BuildArea),
            .. water?.Crossings.Select(c => new AxisAlignedBounds(new(c.X - 104, -64, c.Z - c.HalfPassage - 24), new(c.X + 104, 128, c.Z + c.HalfPassage + 24))) ?? [], .. HarbourGround(water)
        ];
        var slots = plan.Slots(!oneRiver);
        int contested = 0, rare = 0;
        float pitch = WidePitch;
        for (int i = 0; i < slots.Length; i++)
        {
            // At a coast both sides reach every field on the line equally fast.
            bool pair = !coast && i + 1 < slots.Length && slots[i + 1].Along == -slots[i].Along && slots[i + 1].Rare == slots[i].Rare;
            Vector2 wish = line * (float)slots[i].Along * reach;
            // Every second pair lies on the other bank.
            if (oneRiver) wish.X = water!.Rivers[0].At(middle.Y + wish.Y).X - middle.X + (i / 2 % 2 == 0 ? -RiverBank : RiverBank);
            // Where the ground is scarce, the lots stand without a gap or the field lies farther away.
            (Vector2, int[])? place = null;
            foreach ((int distance, float lots) in new[] { (384, WidePitch), (384, NarrowPitch), (768, WidePitch), (768, NarrowPitch) })
            {
                pitch = lots;
                place = Find(wish, slots[i].Rare, pair, distance);
                if (place is not null) break;
            }
            (Vector2 Center, int[] Arrangement) field = place ??
                throw new LayoutRejectedException("PlacementExhausted", (slots[i].Rare ? "rare" : "contested") + " field: no clear low-slope ground within 768 m.");
            Add(field.Center, field.Arrangement, slots[i], false);
            if (pair) Add(field.Center, field.Arrangement, slots[++i], true);
        }
        return placement;

        // The yard and the deposits of a field. Turned fields look the same after half a turn around the middle of the map.
        Vector2 Lot(Vector2 field, int lot, bool turned) => turned ? 2 * middle - Lot(field, lot, false) : field + new Vector2(Lots[lot].X, Lots[lot].Z) * pitch / 2;

        (Vector2, int[])? Find(Vector2 wish, bool isRare, bool pair, int distance)
        {
            (float Score, Vector2 Center, int[] Arrangement)? best = null;
            int found = 0;
            foreach (var offset in FieldOffsets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Math.Max(Math.Abs(offset.X), Math.Abs(offset.Z)) > distance) continue;
                Vector2 center = middle + wish + new Vector2(offset.X, offset.Z);
                // On whole navigation cells also after half a turn.
                center = new(MathF.Round(center.X / 16) * 16 + 8, MathF.Round(center.Y / 16) * 16 + 8);
                bool[] free = [.. Enumerable.Range(0, 4).Select(lot => IsFree(Lot(center, lot, false)) && (!pair || IsFree(Lot(center, lot, true))))];
                if (pair && Vector2.Distance(center, middle) < 2 * pitch) continue;
                if (!isRare && free.Contains(false)) continue;
                // A field of Rare Elements needs two lots beside each other.
                int[][] choices = isRare ? [.. Arrangements.Where(a => a[2] < a[3] && free[a[0]] && free[a[1]] && (a[0] ^ a[1]) != 3)] : Arrangements;
                if (choices.Length == 0) continue;
                float[][] fits = [.. Enumerable.Range(0, 4).Select(lot => Fits(Lot(center, lot, false)).Zip(pair ? Fits(Lot(center, lot, true)) : new float[3], (a, b) => a + b).ToArray())];
                float way = MathF.Sqrt(offset.X * offset.X + offset.Z * offset.Z) / 128;
                foreach (int[] choice in choices)
                {
                    float score = (isRare ? 0 : fits[choice[1]][0] + fits[choice[2]][1] + fits[choice[3]][2]) - way;
                    if (!pair)
                    {
                        // Both sides need an equal way to a field without a partner. Streets and slopes add to this difference.
                        if (Lead(Lot(center, choice[0], false)) > LargestLead || !isRare && choice.Any(lot => Lead(Lot(center, lot, false)) > LargestDepositLead)) continue;
                        for (int lot = 0; lot < (isRare ? 2 : 4); lot++) score -= Lead(Lot(center, choice[lot], false)) * 2;
                    }
                    if (best is null || score > best.Value.Score) best = (score, center, choice);
                }
                if (best is not null && ++found == GroundChoices) break;
            }
            return best is { } chosen ? (chosen.Center, chosen.Arrangement) : null;
        }

        // How much farther one side has in a straight line.
        float Lead(Vector2 at)
        {
            float a = Vector2.Distance(at, new(first.X, first.Z)), b = Vector2.Distance(at, new(second.X, second.Z));
            return MathF.Max(a, b) / MathF.Min(a, b) - 1;
        }

        bool IsFree(Vector2 at)
        {
            var area = Bounds(at.X, at.Y, FieldLot);
            return area.Minimum.X >= 16 && area.Minimum.Z >= 16 && area.Maximum.X < width - 16 && area.Maximum.Z < height - 16 && !used.Exists(other => Overlap(other, area)) &&
                (water is null || !Array.Exists(water.Blockers, blocker => Overlap(blocker, Bounds(at.X, at.Y, DepositZone)))) && IsSuitableConstructionFootprint(terrain, area);
        }

        // Ore lies below slopes, fuel in low ground, sand and gravel on the banks of a river or on a rise. Only a preference, from 0 to 1 each.
        float[] Fits(Vector2 at)
        {
            float here = HeightAt(at), highest = here, sum = 0;
            const int directions = 12;
            for (int i = 0; i < directions; i++)
            {
                float angle = i * MathF.Tau / directions;
                float there = HeightAt(at + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 176);
                (highest, sum) = (MathF.Max(highest, there), sum + there);
            }
            float rise = here - sum / directions;
            float bank = water is null ? rise / 6 : water.Coast is { } sea ? 1 - MathF.Max(0, sea.Inland(at.X, at.Y) - 200) / 320 : 1 - MathF.Max(0, water.Rivers.Min(river => MathF.Abs(river.At(at.Y).X - at.X)) - 160) / 320;
            return [Math.Clamp((highest - here) / 16, 0, 1), Math.Clamp(-rise / 6, 0, 1), Math.Clamp(bank, 0, 1)];
        }

        float HeightAt(Vector2 at) => RiverPlanner.HeightAt(terrain, Math.Clamp(at.X, 0, width - 1), Math.Clamp(at.Y, 0, height - 1));

        void Add(Vector2 center, int[] arrangement, (double Along, bool Rare, double Share) slot, bool turned)
        {
            string kind = slot.Rare ? "rare" : "contested";
            int number = slot.Rare ? rare++ : contested++;
            for (int type = 0; type < (slot.Rare ? 1 : 3); type++)
            {
                Vector3 at = Take(Lot(center, arrangement[type + 1], turned));
                placement.Resources.Add(slot.Rare
                    ? new(Key(kind, number, 0), ResourceIds.RareElements, at, new(42, 4, 42), Math.Round(DepositPlan.RareAmount * slot.Share / 100) * 100, DepositPlan.RareRate, true)
                    : new(Key(kind, number, type), Vital[type], at, new(42, 4, 42), plan.Quantity(type, DepositPlan.ContestedAmount * slot.Share), DepositPlan.Rate(type, true), true));
            }
            Vector3 yard = Take(Lot(center, arrangement[0], turned));
            string key = string.Create(CultureInfo.InvariantCulture, $"{FieldPrefix}{kind}.{number}");
            placement.Sites.Add(new(key, key, BattlefieldSiteKind.MiningOutpost, yard, Bounds(yard.X, yard.Z, FieldLot)));
        }

        Vector3 Take(Vector2 at)
        {
            used.Add(Bounds(at.X, at.Y, FieldLot));
            return new(at.X, HeightAt(at), at.Y);
        }
    }

    /// <summary>A field that one side reaches much faster, without an equal one for the other side.</summary>
    internal static string? FindFieldFault(BattlefieldDefinition map, StrategicMapAuditReport audit)
    {
        foreach (var movement in audit.Routes.Where(route => route.State == "Baseline" && route.TargetKind == "Site" && route.Target.StartsWith(FieldPrefix, StringComparison.Ordinal)).GroupBy(route => route.Movement))
        {
            var fields = movement.GroupBy(route => route.Target).Select(ways => (Key: ways.Key, First: Way(ways, map.Starts[0].Player), Second: Way(ways, map.Starts[1].Player))).ToArray();
            foreach (var field in fields)
                if (!Equal(field.First, field.Second) && !Array.Exists(fields, other => other.Key != field.Key && KindOf(other.Key) == KindOf(field.Key) && Equal(field.First, other.Second) && Equal(field.Second, other.First)))
                    return FormattableString.Invariant($"{field.Key} ({movement.Key}): {field.First:0} m for one side and {field.Second:0} m for the other, without an equal partner.");
        }
        return null;

        static float Way(IEnumerable<StrategicMapRoute> ways, PlayerId player) => ways.First(way => way.Player == player.Value).AccessibleDistanceMeters ?? float.PositiveInfinity;
        static bool Equal(float a, float b) => MathF.Max(a, b) <= MathF.Min(a, b) * LargestFieldRatio;
        bool KindOf(string key) => map.Resources.Any(deposit => deposit.ResourceId == ResourceIds.RareElements && deposit.Key.StartsWith(key[FieldPrefix.Length..] + ".", StringComparison.Ordinal));
    }
}
