using System.Numerics;
using System.Security.Cryptography;
using ForgeLine.World;

namespace ForgeLine.Game;

public enum SettlementKind : byte { Village = 1, Town = 2, Estate = 3, Industry = 4, Farm = 5 }
public enum SettlementGroundKind : byte { Yard = 1, Field = 2, Track = 3 }

/// <summary>One placed model. X and Z are its centre and Y is its lower edge, in millimeters.</summary>
public readonly record struct SettlementObject(ushort Model, int X, int Y, int Z, ushort YawCentidegrees, ushort ScalePermille, byte Tint);

/// <summary>A straight paved street in millimeters.</summary>
public readonly record struct SettlementStreet(int StartX, int StartZ, int EndX, int EndZ, int Width)
{
    public Vector2 Start => new(StartX / 1000f, StartZ / 1000f);
    public Vector2 End => new(EndX / 1000f, EndZ / 1000f);
    public float WidthMeters => Width / 1000f;
}

/// <summary>Worn ground: a rotated rectangle in millimeters.</summary>
public readonly record struct SettlementGround(SettlementGroundKind Kind, int X, int Z, int HalfWidth, int HalfDepth, ushort YawCentidegrees);

/// <summary>The area of one settlement.</summary>
public readonly record struct SettlementPlace(SettlementKind Kind, int X, int Z, AxisAlignedBounds Bounds);

/// <summary>Everything that people built on a generated map: buildings, streets, fields, tree lines and small objects.</summary>
public sealed class SettlementPlan
{
    /// <summary>Limits up to 4,096 m. Older maps depend on them, so they must not change.</summary>
    public const int MaximumObjects = 32_768;
    public const int MaximumObstacles = 4096;
    /// <summary>Larger maps have up to four times the area.</summary>
    internal static int MaximumFor(int standard, int widthMeters, int heightMeters) =>
        (long)widthMeters * heightMeters > 4096L * 4096 ? standard * 4 : standard;

    public static SettlementPlan Empty { get; } = new([], [], [], [], [], null);

    internal SettlementPlan(SettlementObject[] objects, SettlementStreet[] streets, SettlementGround[] grounds,
        SettlementPlace[] places, AxisAlignedBounds[] obstacles, SettlementRaster? raster)
    {
        Objects = Array.AsReadOnly(objects);
        Streets = Array.AsReadOnly(streets);
        Grounds = Array.AsReadOnly(grounds);
        Places = Array.AsReadOnly(places);
        Obstacles = Array.AsReadOnly(obstacles);
        Raster = raster;
        Sha256 = Fingerprint(objects, streets, grounds, places);
    }

    public IReadOnlyList<SettlementObject> Objects { get; }
    public IReadOnlyList<SettlementStreet> Streets { get; }
    public IReadOnlyList<SettlementGround> Grounds { get; }
    public IReadOnlyList<SettlementPlace> Places { get; }
    /// <summary>Areas that vehicles cannot cross, in meters.</summary>
    public IReadOnlyList<AxisAlignedBounds> Obstacles { get; }
    /// <summary>Whether the obstacles follow the walls as in <see cref="SettlementFootprint"/>. Older maps have coarser ones.</summary>
    internal bool ExactObstacles { get; init; }
    public string Sha256 { get; }
    internal SettlementRaster? Raster { get; }

    private static string Fingerprint(SettlementObject[] objects, SettlementStreet[] streets, SettlementGround[] grounds, SettlementPlace[] places)
    {
        var writer = new WorldCanonicalWriter();
        void Write(params ReadOnlySpan<int> values) { foreach (int value in values) writer.WriteInt32(value); }
        Write(1, objects.Length);
        foreach (var o in objects) Write(o.Model, o.X, o.Y, o.Z, o.YawCentidegrees, o.ScalePermille, o.Tint);
        Write(streets.Length);
        foreach (var s in streets) Write(s.StartX, s.StartZ, s.EndX, s.EndZ, s.Width);
        Write(grounds.Length);
        foreach (var g in grounds) Write((int)g.Kind, g.X, g.Z, g.HalfWidth, g.HalfDepth, g.YawCentidegrees);
        Write(places.Length);
        foreach (var p in places) Write((int)p.Kind, p.X, p.Z);
        return Convert.ToHexStringLower(SHA256.HashData(writer.ToArray()));
    }
}

/// <summary>Keeps wild plants and rocks out of buildings, streets and fields.</summary>
internal sealed class SettlementScatterClearance(IScatterClearance terrain, SettlementPlan plan) : IScatterClearance
{
    private const SettlementUse Occupied = SettlementUse.Building | SettlementUse.Street | SettlementUse.Field | SettlementUse.Object;
    // Grass grows in gardens, but nothing larger grows wild there.
    private const int LargestGardenPlant = 1200;

    public string Sha256 { get; } = GeneratedMapCompiler.Hash(Convert.FromHexString(terrain.Sha256 + plan.Sha256));

    public bool IsBlocked(long xMillimeters, long zMillimeters, int radiusMillimeters) =>
        terrain.IsBlocked(xMillimeters, zMillimeters, radiusMillimeters) || plan.Raster is { } raster &&
        raster.AnyAround(xMillimeters, zMillimeters, radiusMillimeters,
            radiusMillimeters > LargestGardenPlant ? Occupied | SettlementUse.Place : Occupied);

    public bool IsYard(long xMillimeters, long zMillimeters, int radiusMillimeters) =>
        terrain.IsYard(xMillimeters, zMillimeters, radiusMillimeters);

    public bool OverlapsYard(long xMillimeters, long zMillimeters, int radiusMillimeters) =>
        terrain.OverlapsYard(xMillimeters, zMillimeters, radiusMillimeters);
}
