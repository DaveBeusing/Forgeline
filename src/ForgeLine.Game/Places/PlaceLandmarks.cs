using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Puts the models of famous buildings on a real place. The author of the place says where they stand, so nothing here moves or shrinks them.</summary>
internal static class PlaceLandmarks
{
    // The foundation below the entrance bridges this much. On steeper ground the building sinks in on one side.
    private const float FoundationMeters = 1.3f;
    // Half of the narrowest street.
    private const double StreetMargin = 2;
    private const byte Tint = 236;

    internal static SettlementObject[] Create(PlaceSource source, PlaceTerrainOutput ground) => [.. source.Landmarks.Select(landmark =>
    {
        ushort model = SettlementCatalog.IndexOf(landmark.Model);
        if (SettlementCatalog.Models[model].Role != SettlementRole.Building) throw new InvalidDataException($"'{landmark.Model}' is no building.");
        var building = new SettlementObject(model, Millimeters(landmark.Middle.X), 0, Millimeters(landmark.Middle.Z), (ushort)(((int)Math.Round(-landmark.Degrees * 100) % 36000 + 36000) % 36000), 1000, Tint);
        var walls = new SettlementFootprint(building);
        float low = float.PositiveInfinity, high = float.NegativeInfinity;
        for (int row = -8; row <= 8; row++)
            for (int column = -8; column <= 8; column++)
            {
                (double x, double z) = walls.At(column / 8d, row / 8d);
                if (x < 1 || z < 1 || x > source.EdgeMeters - 1 || z > source.EdgeMeters - 1) throw new InvalidDataException($"'{landmark.Model}' stands across the edge of the map.");
                float height = ground.Height((float)x, (float)z);
                (low, high) = (Math.Min(low, height), Math.Max(high, height));
            }
        return building with { Y = (int)MathF.Round(MathF.Min(high, low + FoundationMeters) * 1000) };
    })];

    internal static SettlementFootprint[] Walls(PlaceSource source, PlaceTerrainOutput ground) => [.. Create(source, ground).Select(static landmark => new SettlementFootprint(landmark))];

    /// <summary>The parts of a street outside all landmarks. The box of a cathedral covers corners that are open in reality, and a path across them ends there.</summary>
    internal static IEnumerable<(PlacePoint A, PlacePoint B)> Outside(SettlementFootprint[] landmarks, PlacePoint a, PlacePoint b)
    {
        double x = b.X - a.X, z = b.Z - a.Z;
        double from = 0;
        foreach ((double enter, double leave) in landmarks.Select(walls => walls.Cross(a.X, a.Z, x, z, StreetMargin)).Where(static cut => cut.Enter < cut.Leave).OrderBy(static cut => cut.Enter))
        {
            if (enter > from) yield return (At(from), At(enter));
            from = Math.Max(from, leave);
        }
        if (from < 1) yield return (At(from), At(1));

        PlacePoint At(double share) => share == 0 ? a : share == 1 ? b : new(a.X + x * share, a.Z + z * share);
    }

    private static int Millimeters(double meters) => (int)Math.Round(meters * 1000);
}
