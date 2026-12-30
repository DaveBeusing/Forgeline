using System.Collections.Concurrent;
using ForgeLine.World;

namespace ForgeLine.Navigation;

public sealed class NavigationWorld
{
    private readonly ConcurrentDictionary<
        NavigationCapabilities,
        Lazy<NavigationSectorGraph>> _graphs = new();

    public NavigationWorld(
        NavigationGrid grid,
        NavigationSectorSettings? sectorSettings = null,
        NavigationVersion? version = null)
    {
        Grid = grid ?? throw new ArgumentNullException(nameof(grid));
        SectorSettings =
            sectorSettings ?? new NavigationSectorSettings();
        SectorSettings.Validate(Grid);

        Version = version ?? NavigationVersion.Initial;
        if (!Version.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(version));
        }
    }

    public NavigationGrid Grid { get; }

    public NavigationSectorSettings SectorSettings { get; }

    public NavigationVersion Version { get; }

    public int SectorGraphCacheEntryCount => _graphs.Count;

    public NavigationSectorGraph GetSectorGraph(
        in NavigationCapabilities capabilities)
    {
        NavigationCapabilities key = capabilities;
        if (_graphs.TryGetValue(key, out Lazy<NavigationSectorGraph>? cached))
        {
            return cached.Value;
        }
        return GetOrCreateSectorGraph(key);
    }

    private NavigationSectorGraph GetOrCreateSectorGraph(NavigationCapabilities key)
    {
        // Construct the capturing factory only on a miss, not for every truck route.
        var candidate =
            new Lazy<NavigationSectorGraph>(
                () => NavigationSectorGraphBuilder.Build(
                    Grid,
                    key,
                    SectorSettings),
                LazyThreadSafetyMode.ExecutionAndPublication);

        return _graphs.GetOrAdd(
            key,
            candidate).Value;
    }

    private readonly ConcurrentDictionary<NavigationCapabilities, Lazy<NavigationRegionGraph>> _regions = new();

    internal NavigationRegionGraph GetRegionGraph(NavigationCapabilities capabilities) =>
        _regions.TryGetValue(capabilities, out Lazy<NavigationRegionGraph>? cached) ? cached.Value : CreateRegionGraph(capabilities);

    private NavigationRegionGraph CreateRegionGraph(NavigationCapabilities capabilities) =>
        _regions.GetOrAdd(capabilities, new Lazy<NavigationRegionGraph>(
            () => NavigationRegionGraph.Build(Grid, GetSectorGraph(capabilities), capabilities))).Value;

    public static NavigationWorld Build(
        TerrainWorld terrain,
        IEnumerable<AxisAlignedBounds>? staticObstacles = null,
        NavigationGridSettings? gridSettings = null,
        NavigationSectorSettings? sectorSettings = null,
        NavigationVersion? version = null,
        IReadOnlyCollection<AxisAlignedBounds>? walls = null,
        IReadOnlyCollection<AxisAlignedBounds>? posts = null,
        IReadOnlyCollection<AxisAlignedBounds>? traps = null,
        IReadOnlyCollection<AxisAlignedBounds>? wire = null,
        IReadOnlyCollection<AxisAlignedBounds>? weakBridges = null)
    {
        return new NavigationWorld(
            NavigationGridBuilder.Build(
                terrain,
                staticObstacles,
                gridSettings,
                walls,
                posts,
                traps,
                wire,
                weakBridges),
            sectorSettings,
            version);
    }
}
