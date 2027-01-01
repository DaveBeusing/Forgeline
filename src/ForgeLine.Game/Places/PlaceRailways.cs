using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Lays the tracks of a real place as scenery. Nobody is stopped by them, and in a road they lie level with its surface.</summary>
public static class PlaceRailways
{
    private const double Reach = 32;
    /// <summary>The model reaches this far below the surface of its bed. The bed itself stands a little above the ground.</summary>
    private const float BedDepth = .9f, BedAboveGround = .12f, BedBelowRoad = .16f;
    /// <summary>Steeper ground belongs to a bridge that is not on the map, or to a wall.</summary>
    private const float SteepestSlope = .045f;
    private const double RoadMargin = 4;
    private const byte Tint = 230;

    internal static SettlementObject[] Create(PlaceSource source, PlaceTerrainOutput ground, SettlementFootprint[] landmarks, IEnumerable<(PlacePoint A, PlacePoint B, double Width)> roads, float edge)
    {
        ushort model = SettlementCatalog.IndexOf("rail_track");
        double length = SettlementCatalog.Models[model].Depth / 1000d;
        var near = new Dictionary<(int, int), List<(PlacePoint A, PlacePoint B, double Width)>>();
        foreach ((PlacePoint A, PlacePoint B, double Width) road in roads)
            for (int z = Bucket(Math.Min(road.A.Z, road.B.Z) - Reach); z <= Bucket(Math.Max(road.A.Z, road.B.Z) + Reach); z++)
                for (int x = Bucket(Math.Min(road.A.X, road.B.X) - Reach); x <= Bucket(Math.Max(road.A.X, road.B.X) + Reach); x++)
                {
                    if (!near.TryGetValue((x, z), out var list)) near.Add((x, z), list = []);
                    list.Add(road);
                }
        var tracks = new List<SettlementObject>();
        foreach (PlaceLine rail in source.Rails)
        {
            if (rail.Bridge || rail.Level < 0) continue;
            PlacePoint start = At(rail, 0);
            for (int i = 1; i < rail.Points.Length / 2;)
            {
                // A piece ends where the line has gone one length away from its start.
                PlacePoint next = At(rail, i);
                double x = next.X - start.X, z = next.Z - start.Z, distance = Math.Sqrt(x * x + z * z);
                if (distance < length)
                {
                    i++;
                    continue;
                }
                var end = new PlacePoint(start.X + x * length / distance, start.Z + z * length / distance);
                Lay(start, end);
                start = end;
            }
        }
        return [.. tracks];

        void Lay(PlacePoint a, PlacePoint b)
        {
            float x = (float)(a.X + b.X) / 2, z = (float)(a.Z + b.Z) / 2;
            if (Math.Min(Math.Min(a.X, a.Z), Math.Min(b.X, b.Z)) < 0 || Math.Max(Math.Max(a.X, a.Z), Math.Max(b.X, b.Z)) > edge || ground.WaterDepth(x, z) > 0) return;
            // A station hall shows platforms of its own.
            if (Array.Exists(landmarks, hall => hall.Holds(x, z))) return;
            float from = ground.Height((float)a.X, (float)a.Z), to = ground.Height((float)b.X, (float)b.Z), middle = ground.Height(x, z);
            if (MathF.Abs(from - to) > SteepestSlope * length || MathF.Abs((from + to) / 2 - middle) > .3f) return;
            bool road = near.TryGetValue((Bucket(x), Bucket(z)), out var list) && list.Exists(item => Distance(item.A, item.B, x, z) < item.Width / 2 + RoadMargin);
            float height = middle + (road ? -BedBelowRoad : BedAboveGround) - BedDepth;
            // The model lies along its Z axis and looks the same from both ends.
            double yaw = Math.Atan2(b.X - a.X, b.Z - a.Z) * 18000 / Math.PI;
            tracks.Add(new(model, Millimeters(x), Millimeters(height), Millimeters(z), (ushort)(((int)Math.Round(yaw) + 18000) % 18000), 1000, Tint));
        }
    }

    /// <summary>A long railway bridge hangs on steel arches. Each of them spans two sections of the deck and falls with them.</summary>
    internal static IEnumerable<SettlementObject> Arches(PlacePoint[] joints, PlaceTerrainOutput ground)
    {
        const int span = 2, fewest = 4;
        ushort model = SettlementCatalog.IndexOf(ArchModel);
        if (joints.Length - 1 < fewest) yield break;
        for (int first = (joints.Length - 1) % span / 2; first + span < joints.Length; first += span)
        {
            (PlacePoint a, PlacePoint b) = (joints[first], joints[first + span]);
            double x = b.X - a.X, z = b.Z - a.Z, length = Math.Sqrt(x * x + z * z);
            int yaw = ((int)Math.Round(Math.Atan2(-z, x) * 18000 / Math.PI) + 36000) % 18000;
            yield return new(model, Millimeters((float)(a.X + b.X) / 2), Millimeters((ground.Height((float)a.X, (float)a.Z) + ground.Height((float)b.X, (float)b.Z)) / 2), Millimeters((float)(a.Z + b.Z) / 2),
                (ushort)yaw, (ushort)Math.Round(length * 1e6 / SettlementCatalog.Models[model].Width), Tint);
        }
    }

    public const string ArchModel = "rail_arch";

    private static PlacePoint At(PlaceLine line, int index) => new(line.Points[index * 2] / 10d, line.Points[index * 2 + 1] / 10d);
    private static int Bucket(double meters) => (int)Math.Floor(meters / Reach);
    private static int Millimeters(float meters) => (int)MathF.Round(meters * 1000);

    private static double Distance(PlacePoint a, PlacePoint b, double x, double z)
    {
        double alongX = b.X - a.X, alongZ = b.Z - a.Z, share = Math.Clamp(((x - a.X) * alongX + (z - a.Z) * alongZ) / Math.Max(1e-6, alongX * alongX + alongZ * alongZ), 0, 1);
        double offX = x - a.X - alongX * share, offZ = z - a.Z - alongZ * share;
        return Math.Sqrt(offX * offX + offZ * offZ);
    }
}
