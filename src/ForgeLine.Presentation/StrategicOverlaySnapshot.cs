using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public readonly record struct StrategicLogisticsNodeReadModel(
    EntityId Entity,
    Vector3 WorldPosition,
    LogisticsNodeKind Kind,
    LogisticsNodeCapabilities Capabilities,
    bool Enabled);

public readonly record struct StrategicLogisticsLinkReadModel(
    Vector3 SourcePosition,
    Vector3 DestinationPosition,
    LogisticsTransportMode Mode,
    double CapacityPerSecond,
    bool Enabled);

public readonly record struct StrategicSupplyReadModel(
    EntityId Entity,
    Vector3 WorldPosition,
    bool IsProvider,
    bool IsDepot,
    bool IsTruck,
    float ResupplyRangeMeters,
    bool ProviderEnabled,
    bool HasUnitState,
    BattlefieldSupplyStatus Status,
    double FuelFraction,
    double AmmunitionFraction);

public readonly record struct StrategicSensorReadModel(
    EntityId Entity,
    Vector3 WorldPosition,
    float VisualRangeMeters,
    float RadarRangeMeters,
    float IdentificationRangeMeters)
{
    public bool HasVisual =>
        VisualRangeMeters >
        0.0f;

    public bool HasRadar =>
        RadarRangeMeters >
        0.0f;
}

public readonly record struct StrategicNavigationSectorReadModel(
    NavigationSectorCoordinate Sector,
    AxisAlignedBounds WorldBounds,
    int ConnectionCount);

public readonly record struct StrategicNavigationPortalReadModel(
    Vector3 WorldPosition);

public readonly record struct StrategicPowerEntityReadModel(
    EntityId Entity,
    Vector3 WorldPosition,
    PowerNetworkId NetworkId,
    bool IsGenerator,
    double MaximumGeneration,
    bool GeneratorEnabled,
    PowerGeneratorState GeneratorState,
    bool IsConsumer,
    double Demand,
    double AllocatedPower,
    PowerPriority Priority,
    bool ConsumerEnabled,
    PowerOperationalState ConsumerState);

public readonly record struct StrategicPowerNetworkReadModel(
    PowerNetworkId NetworkId,
    double Generation,
    double Demand,
    double AllocatedPower,
    double Deficit,
    int GeneratorCount,
    int ActiveGeneratorCount,
    int ConsumerCount,
    int PoweredConsumerCount,
    int BrownoutConsumerCount,
    int OfflineConsumerCount)
{
    public bool IsConstrained =>
        Deficit >
            0.0 ||
        BrownoutConsumerCount >
            0 ||
        OfflineConsumerCount >
            0;
}

public readonly record struct StrategicTacticalAreaReadModel(
    string Label, Vector3 A, Vector3 B, Vector3 C, Vector3 D, bool BlocksVisual)
{
    /// <summary>The areas that protect infantry, from public map data.</summary>
    public static StrategicTacticalAreaReadModel[] CaptureCover(ITerrainQuery terrain, TacticalAreaSet areas)
    {
        ArgumentNullException.ThrowIfNull(areas);
        return StrategicOverlaySnapshotFactory.CaptureTacticalAreas(terrain,
            new(areas.Areas.Where(area => area.InfantryDamageMultiplier < 1)));
    }
}

public sealed class StrategicOverlaySnapshot
{
    private readonly IReadOnlyList<StrategicLogisticsNodeReadModel> _logisticsNodes;
    private readonly IReadOnlyList<StrategicLogisticsLinkReadModel> _logisticsLinks;
    private readonly IReadOnlyList<StrategicSupplyReadModel> _supply;
    private readonly IReadOnlyList<StrategicSensorReadModel> _sensors;
    private readonly IReadOnlyList<StrategicNavigationSectorReadModel> _navigationSectors;
    private readonly IReadOnlyList<StrategicNavigationPortalReadModel> _navigationPortals;
    private readonly IReadOnlyList<StrategicPowerEntityReadModel> _powerEntities;
    private readonly IReadOnlyList<StrategicPowerNetworkReadModel> _powerNetworks;

    public StrategicOverlaySnapshot(
        SimulationTick tick,
        StrategicOverlayMode requestedMode,
        IReadOnlyList<StrategicLogisticsNodeReadModel> logisticsNodes,
        IReadOnlyList<StrategicLogisticsLinkReadModel> logisticsLinks,
        IReadOnlyList<StrategicSupplyReadModel> supply,
        IReadOnlyList<StrategicSensorReadModel> sensors,
        IReadOnlyList<StrategicNavigationSectorReadModel> navigationSectors,
        IReadOnlyList<StrategicNavigationPortalReadModel> navigationPortals,
        IReadOnlyList<StrategicPowerEntityReadModel> powerEntities,
        IReadOnlyList<StrategicPowerNetworkReadModel> powerNetworks,
        SimulationSessionId session = default, PlayerId player = default)
    {
        Tick = tick;
        Session = session; Player = player;
        RequestedMode = requestedMode;
        _logisticsNodes =
            Array.AsReadOnly(logisticsNodes?.ToArray() ??
            throw new ArgumentNullException(
                nameof(logisticsNodes)));
        _logisticsLinks =
            Array.AsReadOnly(logisticsLinks?.ToArray() ??
            throw new ArgumentNullException(
                nameof(logisticsLinks)));
        _supply =
            Array.AsReadOnly(supply?.ToArray() ??
            throw new ArgumentNullException(
                nameof(supply)));
        _sensors =
            Array.AsReadOnly(sensors?.ToArray() ??
            throw new ArgumentNullException(
                nameof(sensors)));
        _navigationSectors =
            Array.AsReadOnly(navigationSectors?.ToArray() ??
            throw new ArgumentNullException(
                nameof(navigationSectors)));
        _navigationPortals =
            Array.AsReadOnly(navigationPortals?.ToArray() ??
            throw new ArgumentNullException(
                nameof(navigationPortals)));
        _powerEntities =
            Array.AsReadOnly(powerEntities?.ToArray() ??
            throw new ArgumentNullException(
                nameof(powerEntities)));
        _powerNetworks =
            Array.AsReadOnly(powerNetworks?.ToArray() ??
            throw new ArgumentNullException(
                nameof(powerNetworks)));
    }

    public StrategicLogisticsCapacitySnapshot? LogisticsCapacity { get; init; }
    public SectorControlSnapshot? Sectors { get; private set; }

    /// <summary>Adds the sectors, which are known only later. Must happen before the snapshot is handed out.</summary>
    internal void AttachSectors(SectorControlSnapshot? sectors)
    {
        if (RequestedMode is StrategicOverlayMode.All or StrategicOverlayMode.Front) Sectors = sectors;
    }

    public SimulationTick Tick { get; }
    public SimulationSessionId Session { get; }
    public PlayerId Player { get; }

    public StrategicOverlayMode RequestedMode { get; }
    public IReadOnlyList<StrategicTacticalAreaReadModel> TacticalAreas { get; init; } = [];
    public IReadOnlyList<StrategicAirDefenceReadModel> AirDefences { get; init; } = [];

    public IReadOnlyList<StrategicLogisticsNodeReadModel> LogisticsNodes =>
        _logisticsNodes;

    public IReadOnlyList<StrategicLogisticsLinkReadModel> LogisticsLinks =>
        _logisticsLinks;

    public IReadOnlyList<StrategicSupplyReadModel> Supply =>
        _supply;

    public IReadOnlyList<StrategicSensorReadModel> Sensors =>
        _sensors;

    public IReadOnlyList<StrategicNavigationSectorReadModel> NavigationSectors =>
        _navigationSectors;

    public IReadOnlyList<StrategicNavigationPortalReadModel> NavigationPortals =>
        _navigationPortals;

    public IReadOnlyList<StrategicPowerEntityReadModel> PowerEntities =>
        _powerEntities;

    public IReadOnlyList<StrategicPowerNetworkReadModel> PowerNetworks =>
        _powerNetworks;
}

internal static class StrategicOverlaySnapshotFactory
{
    public static StrategicOverlaySnapshot Capture(
        SimulationContext context,
        PresentationExtractionContext extraction,
        StrategicOverlayMode mode,
        FactionIntelligenceSnapshot? intelligence, CrossingVisualLayout? crossings, KnownAirDefence airDefence)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extraction);

        bool all =
            mode ==
            StrategicOverlayMode.All;

        StrategicLogisticsNodeReadModel[] logisticsNodes = [];
        StrategicLogisticsLinkReadModel[] logisticsLinks = [];
        StrategicSupplyReadModel[] supply =
            all ||
            mode ==
                StrategicOverlayMode.Supply
                ? CaptureSupply(
                    context.Entities,
                    extraction.Player)
                : [];
        StrategicSensorReadModel[] sensors =
            all ||
            mode ==
                StrategicOverlayMode.Sensors
                ? CaptureSensors(
                    context.Entities,
                    new FactionId(
                        checked(
                            (uint)extraction.Player.Value)))
                : [];
        StrategicNavigationSectorReadModel[] navigationSectors =
            all ||
            mode ==
                StrategicOverlayMode.Navigation
                ? CaptureNavigationSectors(
                    extraction.Scenario.Services.Navigation.World,
                    intelligence)
                : [];
        StrategicNavigationPortalReadModel[] navigationPortals =
            all ||
            mode ==
                StrategicOverlayMode.Navigation
                ? CaptureNavigationPortals(
                    extraction.Scenario.Services.Navigation.World,
                    intelligence)
                : [];
        CapturePower(
            context.Entities,
            extraction,
            all ||
            mode ==
                StrategicOverlayMode.Power,
            out StrategicPowerEntityReadModel[] powerEntities,
            out StrategicPowerNetworkReadModel[] powerNetworks);

        return new StrategicOverlaySnapshot(
            context.Tick,
            mode,
            logisticsNodes,
            logisticsLinks,
            supply,
            sensors,
            navigationSectors,
            navigationPortals,
            powerEntities,
            powerNetworks, extraction.Scenario.Simulation.SessionId, extraction.Player)
        { LogisticsCapacity = all || StrategicLogisticsCapacityFilters.IsLogistics(mode)
            ? StrategicLogisticsCapacityCapture.Capture(context, extraction, crossings) : null,
          TacticalAreas = all || mode == StrategicOverlayMode.Sensors
            ? Array.AsReadOnly(CaptureTacticalAreas(extraction.Scenario.Terrain, extraction.Scenario.Battlefield.TacticalAreas)) : Array.Empty<StrategicTacticalAreaReadModel>(),
          AirDefences = all || mode == StrategicOverlayMode.Sensors
            ? airDefence.Capture(context.Entities, extraction.Player, intelligence) : [] };
    }

    internal static StrategicTacticalAreaReadModel[] CaptureTacticalAreas(ITerrainQuery terrain, TacticalAreaSet areas)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(areas);
        var rows = new List<StrategicTacticalAreaReadModel>(TacticalAreaSet.MaximumAreas);
        Vector3 Ground(float x, float z)
        {
            terrain.TrySampleHeight(x, z, out float height);
            return new Vector3(x, height + .3f, z);
        }
        // Authored geography is public. No entity occupancy, identity or enemy state is copied.
        foreach (var area in areas.Areas)
        {
            var b = area.Bounds;
            string label = area.DisplayName + (area.BlocksVisual ? " / VISUAL SCREEN" : "") + (area.InfantryDamageMultiplier < 1
                ? FormattableString.Invariant($" / INFANTRY -{(1 - area.InfantryDamageMultiplier) * 100:0}% DIRECT") : "");
            rows.Add(new(label, Ground(b.Minimum.X, b.Minimum.Z), Ground(b.Maximum.X, b.Minimum.Z),
                Ground(b.Maximum.X, b.Maximum.Z), Ground(b.Minimum.X, b.Maximum.Z), area.BlocksVisual));
        }
        return rows.ToArray();
    }

    private static StrategicSupplyReadModel[] CaptureSupply(
        EntityRegistry entities,
        PlayerId player)
    {
        var result =
            new List<StrategicSupplyReadModel>(
                entities.GetComponentCount<WorldTransform>());

        foreach (EntityId entity in
                 entities.Query<WorldTransform>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            WorldTransform transform =
                entities.GetComponent<WorldTransform>(
                    entity);
            bool providerOwned = false;
            bool isProvider = false;
            bool isDepot = false;
            bool isTruck = false;
            bool providerEnabled = false;
            float range = 0.0f;

            if (entities.TryGetComponent(
                    entity,
                    out SupplyProvider provider) &&
                provider.Owner ==
                    player)
            {
                providerOwned = true;
                isProvider = true;
                providerEnabled =
                    provider.Enabled;
                range =
                    provider.ResupplyRangeMeters;
            }

            if (entities.TryGetComponent(
                    entity,
                    out SupplyDepot depot) &&
                depot.Owner ==
                    player)
            {
                providerOwned = true;
                isProvider = true;
                isDepot = true;
                providerEnabled =
                    depot.State ==
                    SupplyDepotState.Operational;
            }

            if (entities.TryGetComponent(
                    entity,
                    out SupplyTruck truck) &&
                truck.Owner ==
                    player)
            {
                providerOwned = true;
                isProvider = true;
                isTruck = true;
                providerEnabled = true;
                range =
                    MathF.Max(
                        range,
                        truck.ResupplyRangeMeters);
            }

            UnitSupplyState unitSupply =
                default;
            bool hasUnitState =
                IsOwned(
                    entities,
                    entity,
                    player) &&
                entities.TryGetComponent(
                    entity,
                    out unitSupply);

            if (!providerOwned &&
                !hasUnitState)
            {
                continue;
            }

            result.Add(
                new StrategicSupplyReadModel(
                    entity,
                    transform.Position,
                    isProvider,
                    isDepot,
                    isTruck,
                    range,
                    providerEnabled,
                    hasUnitState,
                    hasUnitState
                        ? unitSupply.Status
                        : BattlefieldSupplyStatus.Supplied,
                    hasUnitState
                        ? unitSupply.FuelFraction
                        : 1.0,
                    hasUnitState
                        ? unitSupply.AmmunitionFraction
                        : 1.0));
        }

        return result.ToArray();
    }

    private static StrategicSensorReadModel[] CaptureSensors(
        EntityRegistry entities,
        FactionId faction)
    {
        var result =
            new List<StrategicSensorReadModel>(
                entities.GetComponentCount<WorldTransform>());

        foreach (EntityId entity in
                 entities.Query<WorldTransform>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            float visualRange = 0.0f;
            float radarRange = 0.0f;
            float identificationRange = 0.0f;

            if (entities.TryGetComponent(
                    entity,
                    out VisualSensorState visual) &&
                visual.Faction ==
                    faction)
            {
                visualRange =
                    UnitExperienceRules.SensorOf(entities, entity, visual).RangeMeters;
            }

            if (entities.TryGetComponent(
                    entity,
                    out RadarSensorState radar) &&
                radar.Faction ==
                    faction &&
                RadarOperation.IsOperational(entities, entity))
            {
                radarRange =
                    radar.DetectionRangeMeters * LauncherRadar.RangeFactor(entities, entity);
                identificationRange =
                    radar.IdentificationRangeMeters * LauncherRadar.RangeFactor(entities, entity);
            }

            if (visualRange <= 0.0f &&
                radarRange <= 0.0f)
            {
                continue;
            }

            result.Add(
                new StrategicSensorReadModel(
                    entity,
                    entities.GetComponent<WorldTransform>(
                        entity).Position,
                    visualRange,
                    radarRange,
                    identificationRange));
        }

        return result.ToArray();
    }

    private static StrategicNavigationSectorReadModel[] CaptureNavigationSectors(
        NavigationWorld world,
        FactionIntelligenceSnapshot? intelligence)
    {
        NavigationSectorGraph graph =
            world.GetSectorGraph(
                NavigationCapabilities.For(
                    NavigationMovementClass.Tracked));
        var result =
            new List<StrategicNavigationSectorReadModel>(
                graph.SectorCount);

        for (int z = 0;
             z < graph.Height;
             z++)
        {
            for (int x = 0;
                 x < graph.Width;
                 x++)
            {
                var sector =
                    new NavigationSectorCoordinate(
                        x,
                        z);

                if (!graph.Contains(
                        sector))
                {
                    continue;
                }

                AxisAlignedBounds bounds =
                    graph.GetWorldBounds(
                        sector);
                Vector3 center =
                    (bounds.Minimum +
                     bounds.Maximum) *
                    0.5f;

                if (!IsVisible(
                        intelligence,
                        center))
                {
                    continue;
                }

                result.Add(
                    new StrategicNavigationSectorReadModel(
                        sector,
                        bounds,
                        graph.GetEdges(
                                sector)
                            .Length));
            }
        }

        return result.ToArray();
    }

    private static StrategicNavigationPortalReadModel[] CaptureNavigationPortals(
        NavigationWorld world,
        FactionIntelligenceSnapshot? intelligence)
    {
        NavigationSectorGraph graph =
            world.GetSectorGraph(
                NavigationCapabilities.For(
                    NavigationMovementClass.Tracked));
        var result =
            new List<StrategicNavigationPortalReadModel>(
                graph.Portals.Count);

        for (int index = 0;
             index < graph.Portals.Count;
             index++)
        {
            NavigationPortal portal =
                graph.Portals[index];

            if (!IsVisible(
                    intelligence,
                    portal.WorldPosition))
            {
                continue;
            }

            result.Add(
                new StrategicNavigationPortalReadModel(
                    portal.WorldPosition));
        }

        return result.ToArray();
    }

    private static void CapturePower(
        EntityRegistry entities,
        PresentationExtractionContext extraction,
        bool requested,
        out StrategicPowerEntityReadModel[] powerEntities,
        out StrategicPowerNetworkReadModel[] powerNetworks)
    {
        if (!requested)
        {
            powerEntities = [];
            powerNetworks = [];
            return;
        }

        var entitiesResult =
            new List<StrategicPowerEntityReadModel>();
        var localNetworks =
            new HashSet<PowerNetworkId>();

        foreach (EntityId entity in
                 entities.Query<
                     PowerNetworkMembership,
                     WorldTransform>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            if (!IsOwned(
                    entities,
                    entity,
                    extraction.Player))
            {
                continue;
            }

            PowerNetworkMembership membership =
                entities.GetComponent<PowerNetworkMembership>(
                    entity);
            bool hasGenerator =
                entities.TryGetComponent(
                    entity,
                    out PowerGenerator generator);
            bool hasConsumer =
                entities.TryGetComponent(
                    entity,
                    out PowerConsumer consumer);

            if (!hasGenerator &&
                !hasConsumer)
            {
                continue;
            }

            localNetworks.Add(
                membership.NetworkId);
            entitiesResult.Add(
                new StrategicPowerEntityReadModel(
                    entity,
                    entities.GetComponent<WorldTransform>(
                        entity).Position,
                    membership.NetworkId,
                    hasGenerator,
                    hasGenerator
                        ? generator.MaximumGeneration
                        : 0.0,
                    hasGenerator &&
                    generator.Enabled,
                    hasGenerator
                        ? generator.State
                        : PowerGeneratorState.Offline,
                    hasConsumer,
                    hasConsumer
                        ? consumer.Demand
                        : 0.0,
                    hasConsumer
                        ? consumer.AllocatedPower
                        : 0.0,
                    hasConsumer
                        ? consumer.Priority
                        : PowerPriority.Industrial,
                    hasConsumer &&
                    consumer.Enabled,
                    hasConsumer
                        ? consumer.State
                        : PowerOperationalState.Offline));
        }

        IReadOnlyList<PowerNetworkReadModel> networks =
            extraction.Scenario.Power.Networks;
        var networksResult =
            new List<StrategicPowerNetworkReadModel>(
                localNetworks.Count);

        for (int index = 0;
             index < networks.Count;
             index++)
        {
            PowerNetworkReadModel network =
                networks[index];

            if (!localNetworks.Contains(
                    network.NetworkId))
            {
                continue;
            }

            networksResult.Add(
                new StrategicPowerNetworkReadModel(
                    network.NetworkId,
                    network.Generation,
                    network.Demand,
                    network.AllocatedPower,
                    network.Deficit,
                    network.GeneratorCount,
                    network.ActiveGeneratorCount,
                    network.ConsumerCount,
                    network.PoweredConsumerCount,
                    network.BrownoutConsumerCount,
                    network.OfflineConsumerCount));
        }

        powerEntities =
            entitiesResult.ToArray();
        powerNetworks =
            networksResult.ToArray();
    }

    private static bool IsOwned(
        EntityRegistry entities,
        EntityId entity,
        PlayerId player) =>
        entities.TryGetComponent(
            entity,
            out ControllableEntity controllable) &&
        controllable.Owner ==
            player;

    private static bool IsVisible(
        FactionIntelligenceSnapshot? intelligence,
        Vector3 worldPosition)
    {
        if (intelligence is null)
        {
            return true;
        }

        float cellSize =
            intelligence.CellSizeMeters;

        if (!float.IsFinite(
                cellSize) ||
            cellSize <= 0.0f)
        {
            return false;
        }

        var coordinate =
            new VisibilityCellCoordinate(
                (int)MathF.Floor(
                    worldPosition.X /
                    cellSize),
                (int)MathF.Floor(
                    worldPosition.Z /
                    cellSize));

        for (int index = 0;
             index < intelligence.Cells.Count;
             index++)
        {
            VisibilityCellSnapshot cell =
                intelligence.Cells[index];

            if (cell.Cell ==
                coordinate)
            {
                return cell.State ==
                    IntelligenceState.Visible;
            }
        }

        return false;
    }
}
