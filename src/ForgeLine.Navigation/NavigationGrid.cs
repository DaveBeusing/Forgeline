using System.Numerics;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using ForgeLine.World;

namespace ForgeLine.Navigation;

public sealed record NavigationGridSettings
{
    public const float DefaultCellSizeMeters = 8.0f;

    public float CellSizeMeters { get; init; } =
        DefaultCellSizeMeters;

    public float StaticObstacleClearanceMeters { get; init; } = 0.5f;

    /// <summary>
    /// Whether a cell is as steep as its steepest spot instead of its middle. A river bank or a railway embankment of
    /// a real place is narrower than a cell, and a vehicle that is sent across it stands still in front of it.
    /// </summary>
    public bool SteepestSpotCounts { get; init; }

    public void Validate(WorldGridSettings worldSettings)
    {
        ArgumentNullException.ThrowIfNull(worldSettings);
        worldSettings.Validate();

        if (!float.IsFinite(CellSizeMeters) ||
            CellSizeMeters <= 0.0f)
        {
            throw new InvalidOperationException(
                "Navigation cell size must be finite and greater than zero.");
        }

        if (!float.IsFinite(StaticObstacleClearanceMeters) ||
            StaticObstacleClearanceMeters < 0.0f)
        {
            throw new InvalidOperationException(
                "Static obstacle clearance must be finite and non-negative.");
        }

        float cellsPerChunk =
            worldSettings.ChunkSizeMeters / CellSizeMeters;
        float rounded = MathF.Round(cellsPerChunk);

        if (rounded < 1.0f ||
            MathF.Abs(cellsPerChunk - rounded) > 0.0001f)
        {
            throw new InvalidOperationException(
                "Navigation cell size must divide the world chunk size exactly.");
        }
    }
}

public readonly record struct NavigationCellCoordinate(int X, int Z)
{
    public override string ToString() => $"({X},{Z})";
}

public readonly record struct NavigationCellSample(
    float Height,
    float SlopeDegrees,
    bool StaticBlocked,
    bool HasTerrain);

/// <summary>What the terrain alone says about a cell. Grids of the same terrain share it, because buildings only block cells.</summary>
internal readonly record struct NavigationGroundSample(float Height, float SlopeDegrees, bool HasTerrain);

public sealed class NavigationGrid
{
    private readonly NavigationGroundSample[] _ground;
    // Empty while nothing is blocked.
    private readonly bool[] _blocked;
    private readonly NavigationPosts? _postLayout;
    // Both are made at the first question, because every new building and every fallen house needs a new grid.
    private readonly Lazy<Vector128<float>[]> _obstacleSides;
    private readonly Lazy<ObstacleIndex> _index;

    internal NavigationGrid(
        Vector2 origin,
        int width,
        int height,
        NavigationGridSettings settings,
        float chunkSizeMeters,
        NavigationGroundSample[] ground,
        bool[] blocked,
        AxisAlignedBounds[]? staticObstacles = null,
        NavigationBarriers? barriers = null,
        NavigationPosts? postLayout = null,
        AxisAlignedBounds[]? posts = null,
        VehicleObstacles? vehicleObstacles = null,
        NavigationBarriers? wire = null,
        WeakBridges? weakBridges = null)
    {
        WeakBridges = weakBridges;
        _postLayout = postLayout;
        VehicleObstacles = vehicleObstacles;
        Wire = wire;
        Posts = Array.AsReadOnly(posts ?? []);
        Barriers = barriers;
        Origin = origin;
        Width = width;
        Height = height;
        Settings = settings;
        ChunkSizeMeters = chunkSizeMeters;
        _ground = ground;
        _blocked = blocked;
        HasExactObstacleGeometry = staticObstacles is not null;
        StaticObstacles = Array.AsReadOnly(staticObstacles ?? []);
        _index = new(() => new ObstacleIndex(staticObstacles ?? []));
        ObstaclesOfVehicles = vehicleObstacles is null ? StaticObstacles : [.. StaticObstacles, .. vehicleObstacles.Bounds];
        _obstacleSides = new(PadObstacles);
    }

    private Vector128<float>[] PadObstacles()
    {
        float padding = Settings.StaticObstacleClearanceMeters;
        var sides = new Vector128<float>[ObstaclesOfVehicles.Count];
        for (int index = 0; index < sides.Length; index++)
        {
            AxisAlignedBounds obstacle = ObstaclesOfVehicles[index];
            sides[index] = Vector128.Create(
                obstacle.Minimum.X - padding, obstacle.Minimum.Z - padding,
                -(obstacle.Maximum.X + padding), -(obstacle.Maximum.Z + padding));
        }

        return sides;
    }

    public bool HasExactObstacleGeometry { get; }

    /// <summary>Walls on the borders between cells, or null without any.</summary>
    public NavigationBarriers? Barriers { get; }

    /// <summary>Tank traps, or null without any. They only stop vehicles.</summary>
    public VehicleObstacles? VehicleObstacles { get; }

    /// <summary>Bridges that do not carry heavy vehicles, or null without any.</summary>
    public WeakBridges? WeakBridges { get; }

    /// <summary>Barbed wire on the borders between cells, or null without any. It stops nobody but takes time.</summary>
    public NavigationBarriers? Wire { get; }

    /// <summary>Thin posts that leave their cells open. Small cells treat posts as <see cref="StaticObstacles"/> instead.</summary>
    public IReadOnlyList<AxisAlignedBounds> Posts { get; }

    /// <summary>Whether no wall or post stands between two neighbouring cells. The cells themselves are not checked.</summary>
    public bool CanCross(NavigationCellCoordinate from, NavigationCellCoordinate to, in NavigationCapabilities capabilities) =>
        (capabilities.MovementClass == NavigationMovementClass.Infantry || VehicleObstacles?.Barriers is not { } traps || !traps.Blocks(from, to)) &&
        (Barriers is null || !Barriers.Blocks(from, to)) && (_postLayout is null || !_postLayout.Blocks(from, to));

    /// <summary>What it costs to get through the wire between two neighbouring cells, in cells. Tracks flatten it.</summary>
    public float CrossingCost(NavigationCellCoordinate from, NavigationCellCoordinate to, in NavigationCapabilities capabilities) =>
        Wire is null || capabilities.MovementClass is NavigationMovementClass.Tracked or NavigationMovementClass.Heavy || !Wire.Blocks(from, to) ? 0 : WireDetourMeters / Settings.CellSizeMeters;

    /// <summary>A detour of this length is as good as the way through the wire.</summary>
    public const float WireDetourMeters = 24;

    public IReadOnlyList<AxisAlignedBounds> StaticObstacles { get; }

    /// <summary>The same together with the tank traps.</summary>
    public IReadOnlyList<AxisAlignedBounds> ObstaclesOfVehicles { get; }

    /// <summary>The padded sides of each obstacle of vehicles: lowest X and Z, then the negated highest X and Z.</summary>
    internal ReadOnlySpan<Vector128<float>> ObstacleSides => _obstacleSides.Value;

    /// <summary>Finds the <see cref="StaticObstacles"/> near a place. The tank traps are not part of it.</summary>
    internal ObstacleIndex ObstacleIndex => _index.Value;

    public Vector2 Origin { get; }

    public int Width { get; }

    public int Height { get; }

    public int CellCount => _ground.Length;

    public NavigationGridSettings Settings { get; }

    public float ChunkSizeMeters { get; }

    public int CellsPerChunk =>
        checked((int)MathF.Round(
            ChunkSizeMeters / Settings.CellSizeMeters));

    public bool Contains(NavigationCellCoordinate coordinate) =>
        (uint)coordinate.X < (uint)Width &&
        (uint)coordinate.Z < (uint)Height;

    public NavigationCellSample GetCell(
        NavigationCellCoordinate coordinate)
    {
        int index = GetIndex(coordinate);
        NavigationGroundSample ground = _ground[index];
        return new NavigationCellSample(
            ground.Height, ground.SlopeDegrees, _blocked.Length != 0 && _blocked[index], ground.HasTerrain);
    }

    public bool IsTraversable(
        NavigationCellCoordinate coordinate,
        in NavigationCapabilities capabilities)
    {
        if (!Contains(coordinate))
        {
            return false;
        }

        int index = coordinate.Z * Width + coordinate.X;
        ref readonly NavigationGroundSample ground = ref _ground[index];

        return ground.HasTerrain &&
               (_blocked.Length == 0 || !_blocked[index]) &&
               (capabilities.MovementClass == NavigationMovementClass.Infantry || VehicleObstacles?.Blocks(index) != true) &&
               (capabilities.MovementClass != NavigationMovementClass.Heavy || WeakBridges?.Blocks(index) != true) &&
               ground.SlopeDegrees <= capabilities.MaximumSlopeDegrees;
    }

    /// <summary>True when a soldier can stand here, even if an obstacle elsewhere in the cell blocks it for vehicles.</summary>
    public bool IsOpenGround(Vector3 position, in NavigationCapabilities capabilities)
    {
        if (!TryWorldToCell(position, out NavigationCellCoordinate coordinate)) return false;
        NavigationCellSample cell = GetCell(coordinate);
        return cell.HasTerrain && cell.SlopeDegrees <= capabilities.MaximumSlopeDegrees && IsOpenLine(position, position);
    }

    /// <summary>True when no obstacle stands on the straight line between two places.</summary>
    /// <param name="vehicle">Tank traps are in the way too.</param>
    public bool IsOpenLine(Vector3 start, Vector3 end, bool vehicle = false)
    {
        float clearance = Settings.StaticObstacleClearanceMeters;
        ObstacleIndex index = ObstacleIndex;
        foreach (int number in index.Near(MathF.Min(start.X, end.X) - clearance, MathF.Min(start.Z, end.Z) - clearance,
            MathF.Max(start.X, end.X) + clearance, MathF.Max(start.Z, end.Z) + clearance))
            if (Crosses(index.Boxes[number])) return false;
        if (vehicle && VehicleObstacles is { } traps)
            foreach (AxisAlignedBounds trap in traps.Bounds)
                if (Crosses(trap)) return false;
        return true;

        bool Crosses(in AxisAlignedBounds obstacle)
        {
            float enter = 0, leave = 1;
            return Clip(start.X, end.X - start.X, obstacle.Minimum.X - clearance, obstacle.Maximum.X + clearance, ref enter, ref leave) &&
                Clip(start.Z, end.Z - start.Z, obstacle.Minimum.Z - clearance, obstacle.Maximum.Z + clearance, ref enter, ref leave);
        }

        static bool Clip(float from, float step, float low, float high, ref float enter, ref float leave)
        {
            if (MathF.Abs(step) < 1e-6f) return from > low && from < high;
            float first = (low - from) / step, second = (high - from) / step;
            enter = MathF.Max(enter, MathF.Min(first, second));
            leave = MathF.Min(leave, MathF.Max(first, second));
            return enter < leave;
        }
    }

    public float GetTraversalCost(
        NavigationCellCoordinate coordinate,
        in NavigationCapabilities capabilities)
    {
        NavigationCellSample cell = GetCell(coordinate);

        if (!cell.HasTerrain ||
            cell.StaticBlocked ||
            capabilities.MovementClass != NavigationMovementClass.Infantry && VehicleObstacles?.Blocks(GetIndex(coordinate)) == true ||
            capabilities.MovementClass == NavigationMovementClass.Heavy && WeakBridges?.Blocks(GetIndex(coordinate)) == true ||
            cell.SlopeDegrees > capabilities.MaximumSlopeDegrees)
        {
            return float.PositiveInfinity;
        }

        float normalizedSlope =
            capabilities.MaximumSlopeDegrees <= 0.0f
                ? 0.0f
                : cell.SlopeDegrees / capabilities.MaximumSlopeDegrees;

        return 1.0f +
               normalizedSlope * capabilities.SlopeCostWeight;
    }

    public bool TryWorldToCell(
        Vector3 worldPosition,
        out NavigationCellCoordinate coordinate)
    {
        if (!IsFinite(worldPosition))
        {
            coordinate = default;
            return false;
        }

        float localX = worldPosition.X - Origin.X;
        float localZ = worldPosition.Z - Origin.Y;
        float maximumX = Width * Settings.CellSizeMeters;
        float maximumZ = Height * Settings.CellSizeMeters;

        if (localX < 0.0f ||
            localZ < 0.0f ||
            localX > maximumX ||
            localZ > maximumZ)
        {
            coordinate = default;
            return false;
        }

        int x = Math.Min(
            (int)MathF.Floor(localX / Settings.CellSizeMeters),
            Width - 1);
        int z = Math.Min(
            (int)MathF.Floor(localZ / Settings.CellSizeMeters),
            Height - 1);

        coordinate = new NavigationCellCoordinate(x, z);
        return true;
    }

    /// <summary>The point that paths use in a cell: its centre, or a point beside the posts that stand there.</summary>
    public Vector3 GetCellCenter(
        NavigationCellCoordinate coordinate)
    {
        if (_postLayout is not null && _postLayout.TryGetPoint(GetIndex(coordinate), out Vector2 point))
            return new Vector3(point.X, GetCell(coordinate).Height, point.Y);
        return GetMiddle(coordinate);
    }

    /// <summary>Whether paths use a point beside the centre of a cell, because of posts.</summary>
    internal bool HasMovedPoint(NavigationCellCoordinate coordinate) =>
        _postLayout is not null && _postLayout.TryGetPoint(GetIndex(coordinate), out _);

    private Vector3 GetMiddle(
        NavigationCellCoordinate coordinate)
    {
        NavigationCellSample cell = GetCell(coordinate);
        float half = Settings.CellSizeMeters * 0.5f;

        return new Vector3(
            Origin.X + coordinate.X * Settings.CellSizeMeters + half,
            cell.Height,
            Origin.Y + coordinate.Z * Settings.CellSizeMeters + half);
    }

    public AxisAlignedBounds GetCellBounds(
        NavigationCellCoordinate coordinate,
        float verticalHalfExtent = 0.05f)
    {
        if (!float.IsFinite(verticalHalfExtent) ||
            verticalHalfExtent < 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(verticalHalfExtent));
        }

        Vector3 center = GetMiddle(coordinate);
        float half = Settings.CellSizeMeters * 0.5f;

        return new AxisAlignedBounds(
            new Vector3(
                center.X - half,
                center.Y - verticalHalfExtent,
                center.Z - half),
            new Vector3(
                center.X + half,
                center.Y + verticalHalfExtent,
                center.Z + half));
    }

    public int GetIndex(NavigationCellCoordinate coordinate)
    {
        if (!Contains(coordinate))
        {
            throw new ArgumentOutOfRangeException(nameof(coordinate));
        }

        return coordinate.Z * Width + coordinate.X;
    }

    public NavigationCellCoordinate GetCoordinate(int index)
    {
        if ((uint)index >= (uint)_ground.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return new NavigationCellCoordinate(
            index % Width,
            index / Width);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z);
}

/// <summary>Obstacles that stop vehicles and let infantry pass.</summary>
/// <param name="bounds">Every one of them.</param>
/// <param name="barriers">Those on the borders between cells, or null without any.</param>
/// <param name="blockedCells">The cells of all others, or empty.</param>
public sealed class VehicleObstacles(IReadOnlyList<AxisAlignedBounds> bounds, NavigationBarriers? barriers, bool[] blockedCells)
{
    public IReadOnlyList<AxisAlignedBounds> Bounds { get; } = bounds;
    public NavigationBarriers? Barriers { get; } = barriers;
    internal bool Blocks(int cell) => blockedCells.Length != 0 && blockedCells[cell];
}

/// <summary>Bridges that stop heavy vehicles and carry all others.</summary>
public sealed class WeakBridges(IReadOnlyList<AxisAlignedBounds> bounds, bool[] blockedCells)
{
    public IReadOnlyList<AxisAlignedBounds> Bounds { get; } = bounds;
    internal bool Blocks(int cell) => blockedCells.Length != 0 && blockedCells[cell];
}

public static class NavigationGridBuilder
{
    public static NavigationGrid Build(
        TerrainWorld terrain,
        IEnumerable<AxisAlignedBounds>? staticObstacles = null,
        NavigationGridSettings? settings = null,
        IReadOnlyCollection<AxisAlignedBounds>? walls = null,
        IReadOnlyCollection<AxisAlignedBounds>? posts = null,
        IReadOnlyCollection<AxisAlignedBounds>? traps = null,
        IReadOnlyCollection<AxisAlignedBounds>? wire = null,
        IReadOnlyCollection<AxisAlignedBounds>? weakBridges = null)
    {
        ArgumentNullException.ThrowIfNull(terrain);

        NavigationGridSettings resolvedSettings =
            settings ?? new NavigationGridSettings();
        resolvedSettings.Validate(terrain.Settings);

        AxisAlignedBounds worldBounds = terrain.WorldBounds;
        float widthMeters =
            worldBounds.Maximum.X - worldBounds.Minimum.X;
        float heightMeters =
            worldBounds.Maximum.Z - worldBounds.Minimum.Z;

        int width = checked((int)MathF.Round(
            widthMeters / resolvedSettings.CellSizeMeters));
        int height = checked((int)MathF.Round(
            heightMeters / resolvedSettings.CellSizeMeters));

        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException(
                "Terrain bounds do not contain a navigable horizontal area.",
                nameof(terrain));
        }

        AxisAlignedBounds[] obstacles =
            staticObstacles?.ToArray() ?? [];
        ValidateObstacles(obstacles);
        NavigationBarriers? barriers = null;
        AxisAlignedBounds[] blocking = obstacles;
        if (walls is { Count: > 0 })
        {
            AxisAlignedBounds[] validated = [.. walls];
            ValidateObstacles(validated);
            var misplaced = new List<AxisAlignedBounds>();
            barriers = NavigationBarriers.Create(new(worldBounds.Minimum.X, worldBounds.Minimum.Z), width, height,
                resolvedSettings.CellSizeMeters, validated, misplaced);
            blocking = [.. obstacles, .. misplaced];
            obstacles = [.. obstacles, .. validated];
        }
        AxisAlignedBounds[] standing = posts is null ? [] : [.. posts];
        ValidateObstacles(standing);
        if (standing.Length != 0 && resolvedSettings.CellSizeMeters < NavigationPosts.MinimumCellMeters)
        {
            blocking = [.. blocking, .. standing];
            obstacles = [.. obstacles, .. standing];
            standing = [];
        }

        bool[] staticBlocked = RasterizeStaticObstacles(
            worldBounds, width, height, resolvedSettings, blocking);
        NavigationPosts? postLayout = null;
        if (standing.Length != 0)
        {
            if (staticBlocked.Length == 0) staticBlocked = new bool[checked(width * height)];
            postLayout = NavigationPosts.Create(new(worldBounds.Minimum.X, worldBounds.Minimum.Z), width, height,
                resolvedSettings.CellSizeMeters, standing, staticBlocked);
        }

        VehicleObstacles? vehicleObstacles = null;
        var origin = new Vector2(worldBounds.Minimum.X, worldBounds.Minimum.Z);
        if (traps is { Count: > 0 })
        {
            AxisAlignedBounds[] standingTraps = [.. traps];
            ValidateObstacles(standingTraps);
            var misplaced = new List<AxisAlignedBounds>();
            NavigationBarriers? lines = NavigationBarriers.Create(origin, width, height, resolvedSettings.CellSizeMeters, standingTraps, misplaced);
            vehicleObstacles = new(standingTraps, lines, RasterizeStaticObstacles(worldBounds, width, height, resolvedSettings, [.. misplaced]));
        }
        NavigationBarriers? wireLines = null;
        if (wire is { Count: > 0 })
        {
            AxisAlignedBounds[] laid = [.. wire];
            ValidateObstacles(laid);
            wireLines = NavigationBarriers.Create(origin, width, height, resolvedSettings.CellSizeMeters, laid);
        }

        WeakBridges? weak = null;
        if (weakBridges is { Count: > 0 })
        {
            AxisAlignedBounds[] spans = [.. weakBridges];
            ValidateObstacles(spans);
            weak = new(spans, RasterizeStaticObstacles(worldBounds, width, height, resolvedSettings, spans));
        }

        return new NavigationGrid(
            new Vector2(
                worldBounds.Minimum.X,
                worldBounds.Minimum.Z),
            width,
            height,
            resolvedSettings,
            terrain.Settings.ChunkSizeMeters,
            GetGround(terrain, resolvedSettings, width, height),
            staticBlocked, obstacles, barriers, postLayout, standing, vehicleObstacles, wireLines, weak);
    }

    // The heights of a terrain never change, and sampling them takes nearly all the time of a build. Each new
    // building needs a new grid, so the ground is kept as long as its terrain.
    private static readonly ConditionalWeakTable<
        TerrainWorld, ConcurrentDictionary<(float CellSizeMeters, bool Steepest), Lazy<NavigationGroundSample[]>>> s_ground = [];

    private static NavigationGroundSample[] GetGround(TerrainWorld terrain, NavigationGridSettings settings, int width, int height) =>
        s_ground.GetOrCreateValue(terrain).GetOrAdd(
            (settings.CellSizeMeters, settings.SteepestSpotCounts),
            key => new Lazy<NavigationGroundSample[]>(() =>
                SampleGround(terrain, key.CellSizeMeters, key.Steepest, width, height))).Value;

    private static float SteepestSlopeDegrees(TerrainWorld terrain, float minimumX, float minimumZ, float size)
    {
        ChunkCoordinate coordinate = WorldCoordinateConverter.WorldToChunk(minimumX, minimumZ, terrain.Settings).Chunk;
        if (!terrain.TryGetChunk(coordinate, out TerrainChunk chunk)) return 90;
        TerrainHeightfield heights = chunk.Heightfield;
        float spacing = heights.SampleSpacing;
        float localX = minimumX - chunk.Bounds.Minimum.X, localZ = minimumZ - chunk.Bounds.Minimum.Z;
        int firstX = (int)(localX / spacing), firstZ = (int)(localZ / spacing);
        int endX = Math.Min((int)MathF.Ceiling((localX + size) / spacing), heights.SamplesPerSide - 1);
        int endZ = Math.Min((int)MathF.Ceiling((localZ + size) / spacing), heights.SamplesPerSide - 1);
        float steepest = 0;
        for (int z = firstZ; z < endZ; z++)
            for (int x = firstX; x < endX; x++)
            {
                float a = heights.GetHeight(x, z), b = heights.GetHeight(x + 1, z),
                    c = heights.GetHeight(x, z + 1), d = heights.GetHeight(x + 1, z + 1);
                // The same upper bound that the check of a driven step uses.
                float alongX = MathF.Max(MathF.Abs(b - a), MathF.Abs(d - c)), alongZ = MathF.Max(MathF.Abs(c - a), MathF.Abs(d - b));
                steepest = MathF.Max(steepest, alongX * alongX + alongZ * alongZ);
            }
        return MathF.Atan(MathF.Sqrt(steepest) / spacing) * (180 / MathF.PI);
    }

    private static NavigationGroundSample[] SampleGround(TerrainWorld terrain, float cellSizeMeters, bool steepest, int width, int height)
    {
        AxisAlignedBounds worldBounds = terrain.WorldBounds;
        var cells =
            new NavigationGroundSample[checked(width * height)];
        float halfCell =
            cellSizeMeters * 0.5f;

        for (int z = 0; z < height; z++)
        {
            float worldZ =
                worldBounds.Minimum.Z +
                z * cellSizeMeters +
                halfCell;

            for (int x = 0; x < width; x++)
            {
                float worldX =
                    worldBounds.Minimum.X +
                    x * cellSizeMeters +
                    halfCell;

                bool hasHeight =
                    terrain.TrySampleHeight(
                        worldX,
                        worldZ,
                        out float sampledHeight);
                bool hasNormal =
                    terrain.TrySampleNormal(
                        worldX,
                        worldZ,
                        out Vector3 normal);

                float slopeDegrees =
                    hasNormal
                        ? MathF.Acos(
                            Math.Clamp(normal.Y, -1.0f, 1.0f)) *
                          (180.0f / MathF.PI)
                        : 90.0f;
                if (steepest && hasNormal)
                    slopeDegrees = SteepestSlopeDegrees(terrain, worldX - halfCell, worldZ - halfCell, cellSizeMeters);

                cells[z * width + x] =
                    new NavigationGroundSample(
                        hasHeight ? sampledHeight : 0.0f,
                        slopeDegrees,
                        hasHeight && hasNormal);
            }
        }

        return cells;
    }

    private static bool[] RasterizeStaticObstacles(
        in AxisAlignedBounds worldBounds,
        int width,
        int height,
        NavigationGridSettings settings,
        ReadOnlySpan<AxisAlignedBounds> obstacles)
    {
        if (obstacles.IsEmpty) return [];
        var blocked = new bool[checked(width * height)];
        foreach (AxisAlignedBounds obstacle in obstacles)
        {
            GetOverlappingCells(worldBounds.Minimum.X, width, settings.CellSizeMeters,
                obstacle.Minimum.X - settings.StaticObstacleClearanceMeters,
                obstacle.Maximum.X + settings.StaticObstacleClearanceMeters,
                out int firstX, out int endX);
            if (firstX >= endX) continue;
            GetOverlappingCells(worldBounds.Minimum.Z, height, settings.CellSizeMeters,
                obstacle.Minimum.Z - settings.StaticObstacleClearanceMeters,
                obstacle.Maximum.Z + settings.StaticObstacleClearanceMeters,
                out int firstZ, out int endZ);
            for (int z = firstZ; z < endZ; z++)
            {
                Array.Fill(blocked, true, z * width + firstX, endX - firstX);
            }
        }
        return blocked;
    }

    private static void GetOverlappingCells(
        float origin, int count, float cellSize, float minimum, float maximum,
        out int first, out int end)
    {
        // The first cell whose far edge reaches the obstacle, and the first one whose near edge lies behind it. Both start
        // from a division and then compare the exact edges, because rounding can otherwise omit touching cells.
        float half = cellSize * 0.5f;
        first = (int)Math.Clamp((minimum - origin) / cellSize, 0, count);
        while (first > 0 && origin + (first - 1) * cellSize + half + half >= minimum) first--;
        while (first < count && origin + first * cellSize + half + half < minimum) first++;
        end = (int)Math.Clamp((maximum - origin) / cellSize, first, count);
        while (end > first && origin + (end - 1) * cellSize + half - half > maximum) end--;
        while (end < count && origin + end * cellSize + half - half <= maximum) end++;
    }

    private static void ValidateObstacles(
        ReadOnlySpan<AxisAlignedBounds> obstacles)
    {
        for (int index = 0; index < obstacles.Length; index++)
        {
            AxisAlignedBounds obstacle = obstacles[index];

            if (!float.IsFinite(obstacle.Minimum.X) ||
                !float.IsFinite(obstacle.Minimum.Z) ||
                !float.IsFinite(obstacle.Maximum.X) ||
                !float.IsFinite(obstacle.Maximum.Z))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(obstacles),
                    "Static obstacle bounds must be finite.");
            }
        }
    }
}
