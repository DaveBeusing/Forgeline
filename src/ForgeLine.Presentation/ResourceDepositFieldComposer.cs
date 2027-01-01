using System.Globalization;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// Simulation-owner presentation cache; never retained by or mutated through a snapshot.
internal sealed class ResourceDepositFieldComposer(ITerrainQuery terrain, RuntimeAssetCatalog? assets = null, RoadAxes? roads = null)
{
    private readonly Dictionary<EntityId, ResourceDepositFieldIdentity> _authored = [];
    private readonly Dictionary<EntityId, Entry> _cache = [];
    private readonly Dictionary<EntityId, double> _seen = [];
    private readonly List<EntityId> _expired = [];
    private EntityRegistry? _registry;
    private int _deposits;
    internal int CachedDepositCount => _cache.Count;

    internal static ResourceDepositFieldComposer Create(MatchRuntime scenario, RuntimeAssetCatalog? assets)
    {
        var result = new ResourceDepositFieldComposer(scenario.Terrain, assets, RoadAxes.Of(scenario.Battlefield));
        var ids = scenario.BattlefieldRuntime.ResourceEntities;
        var definitions = scenario.Battlefield.Resources;
        for (int index = 0; index < ids.Count; index++)
            result._authored.Add(ids[index], new(scenario.Battlefield.Metadata.Key, definitions[index].Key));
        return result;
    }

    internal void Begin(EntityRegistry entities)
    {
        if (!ReferenceEquals(_registry, entities.Origin)) { _cache.Clear(); _registry = entities.Origin; }
        _seen.Clear();
        _deposits = 0;
    }

    /// <summary>Announces a deposit that the viewer sees.</summary>
    /// <param name="remaining">The amount that the viewer knows. Without a viewer it is the real one.</param>
    internal void Admit(EntityId entity, double? remaining = null)
    {
        if (!_registry!.TryGetComponent(entity, out ResourceDeposit deposit) ||
            !ResourceDepositFieldComposition.Supports(deposit.ResourceId)) return;
        _deposits++;
        if (_deposits <= ResourceDepositFieldComposition.MaximumCachedDeposits) _seen[entity] = remaining ?? deposit.RemainingQuantity;
    }

    internal void Compose()
    {
        // Every admitted field receives the same quota. No dictionary ordering,
        // first-family preference, camera distance or render-pass budget influences layout.
        int quota = _deposits == 0 || _deposits > ResourceDepositFieldComposition.MaximumCachedDeposits ? 0 : Math.Min(ResourceDepositFieldComposition.MaximumClustersPerDeposit,
            ResourceDepositFieldComposition.MaximumSnapshotClusters / _deposits);
        // Retire before admitting new parents, including complete viewer/session changes.
        _expired.Clear();
        foreach (var entity in _cache.Keys)
            if (quota == 0 || !_seen.ContainsKey(entity)) _expired.Add(entity);
        foreach (var entity in _expired) _cache.Remove(entity);
        if (quota == 0) return;
        foreach (var (entity, remaining) in _seen)
        {
            ResourceDeposit deposit = _registry!.GetComponent<ResourceDeposit>(entity);
            if (!_cache.TryGetValue(entity, out var entry) || entry.Bounds.Minimum != deposit.Bounds.Minimum ||
                entry.Bounds.Maximum != deposit.Bounds.Maximum ||
                entry.Resource != deposit.ResourceId || entry.Quota != quota)
            {
                var identity = _authored.TryGetValue(entity, out var known) ? known :
                    new ResourceDepositFieldIdentity("entity", string.Create(CultureInfo.InvariantCulture,
                        $"entity.{entity.Index}.{entity.Generation}"));
                entry = new(deposit.Bounds, deposit.ResourceId, quota,
                    ResourceDepositFieldComposition.Create(identity, deposit.ResourceId, deposit.Bounds, terrain, quota, assets, roads));
                _cache[entity] = entry;
            }
            if (entry.Remaining != remaining || entry.Total != deposit.TotalQuantity)
            {
                entry.Field = ResourceDepositFieldComposition.WithRemaining(entry.Layout, deposit.TotalQuantity > 0 ? remaining / deposit.TotalQuantity : 0);
                entry.Remaining = remaining;
                entry.Total = deposit.TotalQuantity;
            }
        }
    }

    internal ResourceDepositField? Find(EntityId entity) =>
        _cache.Count != 0 && _cache.TryGetValue(entity, out Entry? entry) ? entry.Field : null;

    private sealed class Entry(AxisAlignedBounds bounds, ResourceId resource, int quota, ResourceDepositFieldCluster[] layout)
    {
        internal AxisAlignedBounds Bounds { get; } = bounds;
        internal ResourceId Resource { get; } = resource;
        internal int Quota { get; } = quota;
        internal ResourceDepositFieldCluster[] Layout { get; } = layout;
        internal double Remaining { get; set; } = double.NaN;
        internal double Total { get; set; }
        internal ResourceDepositField? Field { get; set; }
    }
}
