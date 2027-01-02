using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using ForgeLine.Core;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// A finished real place: the map with starts, houses and scenery, and its ground. It takes about half a minute to make one from the source,
/// so the game ships the result. <see cref="Sha256"/> covers the content and not its compression.
/// </summary>
public sealed class PlacePackage
{
    public const int FormatVersion = 1, TerrainVersion = 1, MaximumFileBytes = 32 * 1024 * 1024, MaximumContentBytes = 128 * 1024 * 1024;
    public const string Extension = ".flplace";
    private static readonly byte[] s_mark = "FLPLACE1"u8.ToArray();
    private readonly byte[] _content;

    private PlacePackage(byte[] content, BattlefieldDefinition map, PlaceTerrainOutput ground) =>
        (_content, Map, Ground, Sha256) = (content, map, ground, Convert.ToHexStringLower(SHA256.HashData(content)));

    public BattlefieldDefinition Map { get; }
    public PlaceTerrainOutput Ground { get; }
    public string Sha256 { get; }

    /// <summary>Looks for the starts and builds everything around them.</summary>
    /// <param name="version">1 is the layout before the <see cref="DepositPlan">resource fields</see>.</param>
    public static PlacePackage Compile(PlaceSource source, int version = RealPlaces.CurrentVersion, CancellationToken cancellationToken = default)
    {
        PlaceQualification fair = PlaceLayoutFinder.Create(source, plan: version == 1 ? null : DepositPlan.For(source.EdgeMeters), cancellationToken: cancellationToken);
        PlaceScenery scenery = PlaceScenery.Create(source, fair.Place, fair.Houses, fair.Layout.Open);
        BattlefieldDefinition map = fair.Place.CreateMap(new(KeyOf(source.Id), source.Name, source.EdgeMeters, source.EdgeMeters, fair.Layout.Starts.Length),
            fair.Layout.Starts, fair.Layout.Deposits, fair.Layout.Sites, fair.Houses, scenery);
        BattlefieldValidator.ValidateDefinition(map);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            WriteMap(writer, map);
            fair.Place.Ground.Write(writer);
        }
        // What the game gets is what the file says, also here.
        return Read(stream.ToArray());
    }

    public static string KeyOf(string id) => "place." + id;

    /// <summary>The whole file. Compression never changes the identity.</summary>
    public byte[] ToFile()
    {
        using var stream = new MemoryStream();
        stream.Write(s_mark);
        using (var packed = new BrotliStream(stream, CompressionLevel.SmallestSize, leaveOpen: true)) packed.Write(_content);
        return stream.ToArray();
    }

    /// <exception cref="InvalidDataException">The file is damaged or comes from another version.</exception>
    public static PlacePackage FromFile(ReadOnlySpan<byte> file, string expectedSha256)
    {
        byte[] content = Unpack(file);
        if (Convert.ToHexStringLower(SHA256.HashData(content)) != expectedSha256) throw new InvalidDataException("The place does not match its registered revision.");
        return Read(content);
    }

    /// <summary>Checks a file without building the map.</summary>
    public static void Verify(ReadOnlySpan<byte> file, string expectedSha256)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(Unpack(file))) != expectedSha256) throw new InvalidDataException("The place does not match its registered revision.");
    }

    private static byte[] Unpack(ReadOnlySpan<byte> file)
    {
        if (file.Length > MaximumFileBytes || !file.StartsWith(s_mark)) throw new InvalidDataException("This is no compiled place of this version.");
        using var packed = new BrotliStream(new MemoryStream(file[s_mark.Length..].ToArray()), CompressionMode.Decompress);
        using var content = new MemoryStream();
        var part = new byte[81_920];
        for (int read; (read = packed.Read(part)) > 0;)
        {
            if (content.Length + read > MaximumContentBytes) throw new InvalidDataException("The compiled place is too large.");
            content.Write(part, 0, read);
        }
        return content.ToArray();
    }

    private static PlacePackage Read(byte[] content)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(content), Encoding.UTF8);
            BattlefieldDefinition map = ReadMap(reader);
            PlaceTerrainOutput ground = PlaceTerrainOutput.Read(reader);
            if (reader.BaseStream.Position != content.Length) throw new InvalidDataException("The compiled place has unknown data at its end.");
            return new(content, new(map.Metadata, [.. map.Starts], [.. map.Resources], [], [.. map.Sites], [.. map.RoadNodes], [.. map.RoadEdges], [.. map.Crossings],
                [.. map.Objectives], [.. map.StaticNavigationObstacles], map.TerrainVisual)
                { Rivers = map.Rivers, Waters = map.Waters, Settlement = map.Settlement, TacticalAreas = new([], ground.LandUse.Woods) }, ground);
        }
        catch (Exception error) when (error is EndOfStreamException or FormatException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("The compiled place is damaged.", error);
        }
    }

    /// <summary>The same place in another climate.</summary>
    internal static BattlefieldDefinition InClimate(BattlefieldDefinition map, string? biomeProfileId) => biomeProfileId is null ? map :
        new(map.Metadata, [.. map.Starts], [.. map.Resources], [], [.. map.Sites], [.. map.RoadNodes], [.. map.RoadEdges], [.. map.Crossings],
            [.. map.Objectives], [.. map.StaticNavigationObstacles], map.TerrainVisual with { BiomeProfileId = biomeProfileId })
        { Rivers = map.Rivers, Waters = map.Waters, Settlement = map.Settlement, TacticalAreas = map.TacticalAreas };

    private static void WriteMap(BinaryWriter writer, BattlefieldDefinition map)
    {
        void Point(Vector3 point) { writer.Write(point.X); writer.Write(point.Y); writer.Write(point.Z); }
        void Box(AxisAlignedBounds box) { Point(box.Minimum); Point(box.Maximum); }
        void All<T>(IReadOnlyCollection<T> items, Action<T> write) { writer.Write(items.Count); foreach (T item in items) write(item); }
        void Numbers(int[] values) { writer.Write(values.Length); foreach (int value in values) writer.Write(value); }

        writer.Write(map.Metadata.Key);
        writer.Write(map.Metadata.DisplayName);
        writer.Write(map.Metadata.WidthMeters);
        writer.Write(map.Metadata.HeightMeters);
        writer.Write(map.Metadata.RecommendedPlayers);
        All(map.Starts, start => { writer.Write(start.Player.Value); Point(start.Position); Point(start.CommandCorePosition); Box(start.BuildArea); });
        All(map.Resources, deposit =>
        {
            writer.Write(deposit.Key); writer.Write(deposit.ResourceId.Value); Point(deposit.Center); Point(deposit.HalfExtents);
            writer.Write(deposit.TotalQuantity); writer.Write(deposit.ExtractionRatePerSecond); writer.Write(deposit.Contested);
        });
        All(map.Sites, site => { writer.Write(site.Key); writer.Write(site.DisplayName); writer.Write((byte)site.Kind); Point(site.Position); Box(site.BuildArea); });
        All(map.RoadNodes, node => { writer.Write(node.Key); Point(node.Position); });
        All(map.RoadEdges, edge => { writer.Write(edge.Key); writer.Write(edge.SourceNodeKey); writer.Write(edge.DestinationNodeKey); writer.Write(edge.BaseCost); writer.Write(edge.CapacityPerSecond); });
        All(map.Crossings, crossing =>
        {
            writer.Write(crossing.Key); writer.Write(crossing.DisplayName); Point(crossing.Position); Box(crossing.PassageBounds); writer.Write(crossing.LogisticsEdgeKey);
            writer.Write(crossing.InitiallyOperational); writer.Write(crossing.Restorable); writer.Write(crossing.RestorationTicks); writer.Write(crossing.IsWeak);
        });
        All(map.Objectives, objective => { writer.Write(objective.Key); writer.Write(objective.Owner.Value); Point(objective.CommandCorePosition); });
        All(map.StaticNavigationObstacles, Box);
        BattlefieldTerrainVisualDefinition visual = map.TerrainVisual;
        writer.Write(visual.ProfileId); writer.Write((byte)visual.ControlEncoding); writer.Write(visual.ActiveLayerLimit); writer.Write(visual.ControlSamplesPerSide);
        All(visual.MaterialAssetIds, writer.Write);
        All(map.Rivers, river =>
        {
            writer.Write(river.Key); writer.Write(river.LevelMeters.HasValue); writer.Write(river.LevelMeters ?? 0); writer.Write(river.Flow);
            All(river.Points, point => { writer.Write(point.X); writer.Write(point.Z); writer.Write(point.WidthMeters); writer.Write(point.DepthMeters); });
        });
        All(map.Waters, water => { writer.Write(water.Key); writer.Write(water.LevelMeters); writer.Write(water.Flows); Numbers(water.Outline); All(water.Holes, Numbers); });

        // Names of the models, because their numbers change whenever the settlement kit grows.
        SettlementPlan plan = map.Settlement;
        ushort[] models = [.. plan.Objects.Select(static item => item.Model).Distinct().Order()];
        All(models, model => writer.Write(SettlementCatalog.Models[model].Name));
        All(plan.Objects, item =>
        {
            writer.Write((ushort)Array.BinarySearch(models, item.Model)); writer.Write(item.X); writer.Write(item.Y); writer.Write(item.Z);
            writer.Write(item.YawCentidegrees); writer.Write(item.ScalePermille); writer.Write(item.Tint);
        });
        All(plan.Streets, street => { writer.Write(street.StartX); writer.Write(street.StartZ); writer.Write(street.EndX); writer.Write(street.EndZ); writer.Write(street.Width); });
        All(plan.Grounds, ground => { writer.Write((byte)ground.Kind); writer.Write(ground.X); writer.Write(ground.Z); writer.Write(ground.HalfWidth); writer.Write(ground.HalfDepth); writer.Write(ground.YawCentidegrees); });
        All(plan.Places, place => { writer.Write((byte)place.Kind); writer.Write(place.X); writer.Write(place.Z); Box(place.Bounds); });
        All(plan.Obstacles, Box);
    }

    private static BattlefieldDefinition ReadMap(BinaryReader reader)
    {
        Vector3 Point() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        AxisAlignedBounds Box() => new(Point(), Point());
        int[] Numbers() => All(reader.ReadInt32);
        T[] All<T>(Func<T> read)
        {
            int count = reader.ReadInt32();
            if (count < 0 || count > reader.BaseStream.Length - reader.BaseStream.Position) throw new InvalidDataException("The compiled place is damaged.");
            var items = new T[count];
            for (int index = 0; index < count; index++) items[index] = read();
            return items;
        }

        BattlefieldMapMetadata metadata = new(reader.ReadString(), reader.ReadString(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadInt32());
        BattlefieldStartPosition[] starts = All(() => new BattlefieldStartPosition(new(reader.ReadUInt64()), Point(), Point(), Box()));
        BattlefieldResourceDepositDefinition[] deposits = All(() => new BattlefieldResourceDepositDefinition(reader.ReadString(), new(reader.ReadUInt32()), Point(), Point(),
            reader.ReadDouble(), reader.ReadDouble(), reader.ReadBoolean()));
        BattlefieldSiteDefinition[] sites = All(() => new BattlefieldSiteDefinition(reader.ReadString(), reader.ReadString(), (BattlefieldSiteKind)reader.ReadByte(), Point(), Box()));
        BattlefieldRoadNodeDefinition[] nodes = All(() => new BattlefieldRoadNodeDefinition(reader.ReadString(), Point()));
        BattlefieldRoadEdgeDefinition[] edges = All(() => new BattlefieldRoadEdgeDefinition(reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadDouble(), reader.ReadDouble()));
        BattlefieldCrossingDefinition[] crossings = All(() => new BattlefieldCrossingDefinition(reader.ReadString(), reader.ReadString(), Point(), Box(), reader.ReadString(),
            reader.ReadBoolean(), reader.ReadBoolean(), reader.ReadUInt32()) { IsWeak = reader.ReadBoolean() });
        BattlefieldObjectiveDefinition[] objectives = All(() => new BattlefieldObjectiveDefinition(reader.ReadString(), new(reader.ReadUInt64()), Point()));
        AxisAlignedBounds[] obstacles = All(Box);
        var visual = new BattlefieldTerrainVisualDefinition(reader.ReadString(), (BattlefieldTerrainControlEncoding)reader.ReadByte(), reader.ReadInt32(), reader.ReadInt32(), All(reader.ReadString));
        MapRiver[] rivers = All(() =>
        {
            string key = reader.ReadString();
            bool real = reader.ReadBoolean();
            float level = reader.ReadSingle(), flow = reader.ReadSingle();
            return new MapRiver(key, All(() => new RiverPoint(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle())), real ? level : null, flow);
        });
        MapWaterArea[] waters = All(() => new MapWaterArea(reader.ReadString(), reader.ReadSingle(), reader.ReadBoolean(), Numbers(), All(Numbers)));
        ushort[] models = All(() => SettlementCatalog.IndexOf(reader.ReadString()));
        SettlementObject[] objects = All(() => new SettlementObject(models[reader.ReadUInt16()], reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadByte()));
        SettlementStreet[] streets = All(() => new SettlementStreet(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()));
        SettlementGround[] grounds = All(() => new SettlementGround((SettlementGroundKind)reader.ReadByte(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadUInt16()));
        SettlementPlace[] places = All(() => new SettlementPlace((SettlementKind)reader.ReadByte(), reader.ReadInt32(), reader.ReadInt32(), Box()));
        return new(metadata, starts, deposits, [], sites, nodes, edges, crossings, objectives, obstacles, visual)
        {
            Rivers = rivers, Waters = waters, Settlement = new(objects, streets, grounds, places, All(Box), null) { ExactObstacles = true }
        };
    }
}
