using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.World;

namespace ForgeLine.Game;

public enum BuildingPlacementFailureReason
{
    None = 0,
    UnknownBuilding = 1,
    TerrainUnavailable = 2,
    OutsideWorldBounds = 3,
    SlopeTooSteep = 4,
    Obstructed = 5,
    OutsideBuildableArea = 6,
    ResourceDepositRequired = 7,
    LoadingCorridorUnavailable = 8,
    GridAlignmentRequired = 9,
    ServiceLaneUnavailable = 10,
    FortificationLimitReached = 11,
    TroopsRequired = 12,
    TechnologyRequired = 13,

    /// <summary>The ground below the building rises or falls too much.</summary>
    GroundNotLevel = 14,

    /// <summary>Too far from the own Command Core.</summary>
    TooFarFromBase = 15,

    /// <summary>Aircraft need more free map before and behind the runway.</summary>
    NoRoomToFly = 16
}

public readonly record struct BuildingPlacementResult(
    bool IsValid,
    BuildingPlacementFailureReason Failure,
    BuildingId BuildingId,
    Vector3 GroundPosition,
    BuildingOrientation Orientation,
    AxisAlignedBounds Bounds,
    EntityId ResourceDeposit)
{
    public AxisAlignedBounds? LoadingCorridor { get; init; }
    public AxisAlignedBounds? GridEnvelope { get; init; }

    public static BuildingPlacementResult Invalid(
        BuildingPlacementFailureReason failure,
        BuildingId buildingId,
        Vector3 groundPosition,
        BuildingOrientation orientation) =>
        new(
            false,
            failure,
            buildingId,
            groundPosition,
            orientation,
            default,
            EntityId.Invalid);
}

public readonly record struct BuildingPlacementPreview(
    BuildingId BuildingId,
    string BuildingKey,
    string DisplayName,
    Vector3 GroundPosition,
    BuildingOrientation Orientation,
    AxisAlignedBounds Bounds,
    bool IsValid,
    BuildingPlacementFailureReason Failure,
    EntityId ResourceDeposit)
{
    public AxisAlignedBounds? LoadingCorridor { get; init; }
    public AxisAlignedBounds? GridEnvelope { get; init; }
    public IReadOnlyList<BuildingConveyorSocket> ConveyorPorts { get; init; } = Array.Empty<BuildingConveyorSocket>();
    public ConveyorSocket? ConveyorInput { get; init; }
    public ConveyorSocket? ConveyorOutput { get; init; }
    public string ConveyorInputMaterials { get; init; } = string.Empty;
    public string ConveyorOutputMaterials { get; init; } = string.Empty;
}

public interface IBuildableAreaQuery
{
    bool IsBuildable(
        PlayerId issuer,
        in AxisAlignedBounds footprintBounds);

    /// <summary>Whether the place touches the base area of another player.</summary>
    bool IsInForeignBase(
        PlayerId issuer,
        in AxisAlignedBounds footprintBounds) => false;
}

public sealed class WorldBoundsBuildableAreaQuery : IBuildableAreaQuery
{
    private readonly ITerrainQuery _terrain;

    public WorldBoundsBuildableAreaQuery(ITerrainQuery terrain)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
    }

    public bool IsBuildable(
        PlayerId issuer,
        in AxisAlignedBounds footprintBounds)
    {
        if (!issuer.IsSpecified)
        {
            return false;
        }

        AxisAlignedBounds world = _terrain.WorldBounds;
        return footprintBounds.Minimum.X >= world.Minimum.X &&
               footprintBounds.Maximum.X <= world.Maximum.X &&
               footprintBounds.Minimum.Z >= world.Minimum.Z &&
               footprintBounds.Maximum.Z <= world.Maximum.Z;
    }
}

public sealed class BuildingPlacementService
{
    private const float SegmentEdgeMeters = 0.05f;
    private readonly BuildingDefinitionCatalog _definitions;
    private readonly ITerrainQuery _terrain;
    private readonly SpatialGridIndex _spatialIndex;
    private readonly IBuildableAreaQuery _buildableArea;
    private readonly SpatialQueryBuffer _queryBuffer = new();

    /// <summary>Walls of the houses on the map. They are scenery without entities, but nothing can be built inside them.</summary>
    public IReadOnlyList<AxisAlignedBounds> Scenery { get; init; } = [];

    /// <summary>Ground that no unit can enter. Troops cannot dig in there, but buildings may stand in a build area on it.</summary>
    public IReadOnlyList<AxisAlignedBounds> Blockers { get; init; } = [];

    public BuildingPlacementService(
        BuildingDefinitionCatalog definitions,
        ITerrainQuery terrain,
        SpatialGridIndex spatialIndex,
        IBuildableAreaQuery? buildableArea = null)
    {
        _definitions = definitions ??
            throw new ArgumentNullException(nameof(definitions));
        _terrain = terrain ??
            throw new ArgumentNullException(nameof(terrain));
        _spatialIndex = spatialIndex ??
            throw new ArgumentNullException(nameof(spatialIndex));
        _buildableArea =
            buildableArea ??
            new WorldBoundsBuildableAreaQuery(terrain);
    }

    public BuildingPlacementPreview CreatePreview(
        EntityRegistry entities,
        PlayerId issuer,
        BuildingId buildingId,
        Vector3 requestedPosition,
        BuildingOrientation orientation,
        bool newPlayerPlacement = false)
    {
        if (newPlayerPlacement && _definitions.TryGet(buildingId, out BuildingDefinition? selected))
            requestedPosition = ConstructionGrid.Snap(requestedPosition, selected, orientation);

        BuildingPlacementResult result = Evaluate(
            entities,
            issuer,
            buildingId,
            requestedPosition,
            orientation,
            playerGrid: newPlayerPlacement);

        if (!_definitions.TryGet(buildingId, out BuildingDefinition? definition))
        {
            return new BuildingPlacementPreview(
                buildingId,
                string.Empty,
                string.Empty,
                result.GroundPosition,
                orientation,
                result.Bounds,
                false,
                result.Failure,
                EntityId.Invalid);
        }

        return new BuildingPlacementPreview(
            buildingId,
            definition.Key,
            definition.DisplayName,
            result.GroundPosition,
            orientation,
            result.Bounds,
            result.IsValid,
            result.Failure,
            result.ResourceDeposit)
        {
            LoadingCorridor = result.LoadingCorridor,
            GridEnvelope = newPlayerPlacement
                ? ConstructionGrid.BuildingEnvelope(result.GroundPosition, definition.Footprint, orientation)
                : result.GridEnvelope,
            ConveyorPorts = buildingId == BuildingIds.CommandCore || buildingId == BuildingIds.StorageDepot
                ? ConveyorGeometry.BuildingSockets(buildingId, result.GroundPosition,
                    BuildingFootprint.GetRotation(result.Orientation))
                : Array.Empty<BuildingConveyorSocket>(),
            ConveyorInput = PreviewPort(entities, result, true),
            ConveyorOutput = PreviewPort(entities, result, false)
        };
    }

    internal BuildingDefinition AirfieldDefinition => _definitions[BuildingIds.Airfield];

    /// <summary>A quick look at nine places, before the whole ground below an airfield is measured.</summary>
    internal bool MayBeLevel(Vector3 position, BuildingOrientation orientation)
    {
        Vector3 half = AirfieldDefinition.Footprint.GetHalfExtents(orientation);
        (float lowest, float highest) = (float.PositiveInfinity, float.NegativeInfinity);
        for (int place = 0; place < 9; place++)
        {
            if (!_terrain.TrySampleHeight(position.X + (place % 3 - 1) * half.X, position.Z + (place / 3 - 1) * half.Z, out float height)) return false;
            (lowest, highest) = (MathF.Min(lowest, height), MathF.Max(highest, height));
        }

        return highest - lowest <= AirfieldDefinition.MaximumReliefMeters;
    }

    /// <summary>
    /// Checks a line of segments between two points. The line runs along the longer axis and starts at the first point.
    /// Each segment is checked on its own, so that one blocked segment does not stop the others.
    /// </summary>
    public IReadOnlyList<BuildingPlacementPreview> CreateLinePreview(
        EntityRegistry entities,
        PlayerId issuer,
        BuildingId buildingId,
        Vector3 start,
        Vector3 end,
        BuildingOrientation orientation)
    {
        BuildingDefinition definition = _definitions[buildingId];
        if (definition.Fortification == FortificationKind.None)
            throw new ArgumentException("Only field defences are placed in lines.", nameof(buildingId));

        FortificationLine line = FortificationLine.Between(definition, start, end, orientation);
        int free = Fortification.MaximumPerPlayer - Fortification.CountOwnedBy(entities, issuer);
        var segments = new BuildingPlacementPreview[line.Segments.Count];
        for (int index = 0; index < segments.Length; index++)
        {
            BuildingPlacementPreview segment = CreatePreview(
                entities, issuer, buildingId, line.Segments[index], line.Orientation, newPlayerPlacement: true);
            if (segment.IsValid && free-- <= 0)
                segment = segment with { IsValid = false, Failure = BuildingPlacementFailureReason.FortificationLimitReached };
            segments[index] = segment;
        }
        return segments;
    }

    private static ConveyorSocket? PreviewPort(EntityRegistry entities, in BuildingPlacementResult result, bool input)
    {
        if (result.BuildingId == BuildingIds.Extractor &&
            (!entities.TryGetComponent(result.ResourceDeposit, out ResourceDeposit deposit) || !ConveyorSimulationSystem.Eligible(deposit.ResourceId)))
            return null;
        return ConveyorGeometry.TryGetBuildingPort(result.BuildingId, result.GroundPosition,
            BuildingFootprint.GetRotation(result.Orientation), input, out var socket) ? socket : null;
    }

    public BuildingPlacementResult Evaluate(
        EntityRegistry entities,
        PlayerId issuer,
        BuildingId buildingId,
        Vector3 requestedPosition,
        BuildingOrientation orientation,
        EntityId ignoredEntity = default,
        bool playerGrid = false)
    {
        ArgumentNullException.ThrowIfNull(entities);

        if (!issuer.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(issuer));
        }

        if (!float.IsFinite(requestedPosition.X) ||
            !float.IsFinite(requestedPosition.Y) ||
            !float.IsFinite(requestedPosition.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(requestedPosition));
        }

        if (!Enum.IsDefined(orientation))
        {
            throw new ArgumentOutOfRangeException(nameof(orientation));
        }

        if (!_definitions.TryGet(buildingId, out BuildingDefinition? definition))
        {
            return BuildingPlacementResult.Invalid(
                BuildingPlacementFailureReason.UnknownBuilding,
                buildingId,
                requestedPosition,
                orientation);
        }

        if (playerGrid && !ConstructionGrid.IsAligned(requestedPosition, definition, orientation))
            return BuildingPlacementResult.Invalid(
                BuildingPlacementFailureReason.GridAlignmentRequired, buildingId, requestedPosition, orientation);

        if (definition.RequiredTechnologyCapability.IsSpecified &&
            !TechnologyStateQueries.IsCapabilityUnlocked(entities, issuer, definition.RequiredTechnologyCapability))
            return BuildingPlacementResult.Invalid(BuildingPlacementFailureReason.TechnologyRequired, buildingId, requestedPosition, orientation);

        Vector3 halfExtents =
            definition.Footprint.GetHalfExtents(orientation);
        Span<Vector2> samples = stackalloc Vector2[5];
        samples[0] = new Vector2(requestedPosition.X, requestedPosition.Z);
        samples[1] = new Vector2(
            requestedPosition.X - halfExtents.X,
            requestedPosition.Z - halfExtents.Z);
        samples[2] = new Vector2(
            requestedPosition.X + halfExtents.X,
            requestedPosition.Z - halfExtents.Z);
        samples[3] = new Vector2(
            requestedPosition.X - halfExtents.X,
            requestedPosition.Z + halfExtents.Z);
        samples[4] = new Vector2(
            requestedPosition.X + halfExtents.X,
            requestedPosition.Z + halfExtents.Z);

        float maximumHeight = float.NegativeInfinity;
        float maximumSlope = 0.0f;

        for (int index = 0; index < samples.Length; index++)
        {
            Vector2 sample = samples[index];
            if (!_terrain.TrySampleHeight(sample.X, sample.Y, out float height) ||
                !_terrain.TrySampleNormal(sample.X, sample.Y, out Vector3 normal))
            {
                return BuildingPlacementResult.Invalid(
                    BuildingPlacementFailureReason.TerrainUnavailable,
                    buildingId,
                    requestedPosition,
                    orientation);
            }

            maximumHeight = MathF.Max(maximumHeight, height);
            float cosine = Math.Clamp(Vector3.Dot(normal, Vector3.UnitY), -1.0f, 1.0f);
            float slopeDegrees = MathF.Acos(cosine) * (180.0f / MathF.PI);
            maximumSlope = MathF.Max(maximumSlope, slopeDegrees);
        }

        Vector3 groundPosition = new(
            requestedPosition.X,
            maximumHeight,
            requestedPosition.Z);
        Vector3 center = groundPosition + new Vector3(0.0f, halfExtents.Y, 0.0f);
        var bounds = new AxisAlignedBounds(
            center - halfExtents,
            center + halfExtents);

        AxisAlignedBounds? gridEnvelope = playerGrid
            ? ConstructionGrid.BuildingEnvelope(groundPosition, definition.Footprint, orientation)
            : null;

        if (!IsWithinWorldBounds(gridEnvelope ?? bounds))
        {
            return new BuildingPlacementResult(
                false,
                BuildingPlacementFailureReason.OutsideWorldBounds,
                buildingId,
                groundPosition,
                orientation,
                bounds,
                EntityId.Invalid);
        }

        if (maximumSlope > definition.MaximumSlopeDegrees)
        {
            return new BuildingPlacementResult(
                false,
                BuildingPlacementFailureReason.SlopeTooSteep,
                buildingId,
                groundPosition,
                orientation,
                bounds,
                EntityId.Invalid);
        }

        // Its deck is as high as the highest ground below it.
        if (definition.MaximumReliefMeters > 0)
        {
            if (!AirfieldSites.TryMeasure(_terrain, bounds, out float lowest, out float highest))
                return BuildingPlacementResult.Invalid(BuildingPlacementFailureReason.TerrainUnavailable, buildingId, requestedPosition, orientation);
            if (highest - lowest > definition.MaximumReliefMeters)
                return new(false, BuildingPlacementFailureReason.GroundNotLevel, buildingId, groundPosition, orientation, bounds, EntityId.Invalid);
            groundPosition.Y = highest;
            center = groundPosition + new Vector3(0.0f, halfExtents.Y, 0.0f);
            bounds = new(center - halfExtents, center + halfExtents);
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Airfield) && !AirfieldSites.HasRoomToFly(_terrain.WorldBounds, groundPosition, orientation))
            return new(false, BuildingPlacementFailureReason.NoRoomToFly, buildingId, groundPosition, orientation, bounds, EntityId.Invalid);

        // Combat troops can also dig in outside the building areas, but not in the base of an enemy.
        bool isFieldDefence = definition.Fortification != FortificationKind.None || definition.StandsInField;
        AxisAlignedBounds site = gridEnvelope ?? bounds;
        bool inBuildArea = _buildableArea.IsBuildable(issuer, site);
        if (!inBuildArea && definition.BaseRadiusMeters > 0)
        {
            if (_buildableArea.IsInForeignBase(issuer, site))
                return new(false, BuildingPlacementFailureReason.OutsideBuildableArea, buildingId, groundPosition, orientation, bounds, EntityId.Invalid);
            if (!IsNearCommandCore(entities, issuer, groundPosition, definition.BaseRadiusMeters))
                return new(false, BuildingPlacementFailureReason.TooFarFromBase, buildingId, groundPosition, orientation, bounds, EntityId.Invalid);
        }
        else if (!inBuildArea &&
            (!isFieldDefence || _buildableArea.IsInForeignBase(issuer, site) || !HasTroopsNearby(entities, issuer, groundPosition)))
        {
            return new BuildingPlacementResult(
                false,
                isFieldDefence && !_buildableArea.IsInForeignBase(issuer, site)
                    ? BuildingPlacementFailureReason.TroopsRequired
                    : BuildingPlacementFailureReason.OutsideBuildableArea,
                buildingId,
                groundPosition,
                orientation,
                bounds,
                EntityId.Invalid);
        }

        FortificationKind fortification = definition.Fortification;
        if (fortification != FortificationKind.None &&
            Fortification.CountOwnedBy(entities, issuer) >= Fortification.MaximumPerPlayer)
            return new(false, BuildingPlacementFailureReason.FortificationLimitReached,
                buildingId, groundPosition, orientation, bounds, EntityId.Invalid);

        // Neighbouring segments share an edge, which is not an overlap.
        var occupied = fortification == FortificationKind.None ? bounds : new AxisAlignedBounds(
            bounds.Minimum + new Vector3(SegmentEdgeMeters, 0, SegmentEdgeMeters),
            bounds.Maximum - new Vector3(SegmentEdgeMeters, 0, SegmentEdgeMeters));
        _spatialIndex.QueryAabb(
            occupied,
            _queryBuffer,
            order: SpatialQueryOrder.StableEntityId);

        foreach (AxisAlignedBounds wall in Scenery)
            if (wall.Minimum.X < occupied.Maximum.X && wall.Maximum.X > occupied.Minimum.X &&
                wall.Minimum.Z < occupied.Maximum.Z && wall.Maximum.Z > occupied.Minimum.Z)
                return new(false, BuildingPlacementFailureReason.Obstructed,
                    buildingId, groundPosition, orientation, bounds, EntityId.Invalid);

        if (!inBuildArea)
            foreach (AxisAlignedBounds blocker in Blockers)
                if (blocker.Minimum.X < occupied.Maximum.X && blocker.Maximum.X > occupied.Minimum.X &&
                    blocker.Minimum.Z < occupied.Maximum.Z && blocker.Maximum.Z > occupied.Minimum.Z)
                    return new(false, BuildingPlacementFailureReason.Obstructed,
                        buildingId, groundPosition, orientation, bounds, EntityId.Invalid);

        ReadOnlySpan<EntityId> obstructingEntities = _queryBuffer.Results;
        for (int index = 0; index < obstructingEntities.Length; index++)
        {
            EntityId entity = obstructingEntities[index];
            if (!ignoredEntity.IsValid || entity != ignoredEntity)
            {
                if (entities.TryGetComponent(entity, out AirMovementState flight) && flight.IsAirborne) continue;
                if (IsDisconnectedAdapterAtPort(entities, entity, issuer, definition,
                        groundPosition, orientation, bounds))
                    continue;
                // Mines that the player does not know must not betray themselves here.
                if (Minefield.IsHiddenFrom(entities, entity, issuer)) continue;
                // Two walls may meet at a corner. Only a wall in the same place is in the way.
                if (Fortification.IsOnBorder(fortification) && Fortification.IsOnBorder(Fortification.KindOf(entities, entity)) && entities.TryGetComponent(entity, out WorldTransform wall) &&
                    Vector2.Distance(new(wall.Position.X, wall.Position.Z), new(groundPosition.X, groundPosition.Z)) > 1)
                    continue;
                // Units can stand where a trench is dug, and between wire and mines.
                if (Fortification.IsPassable(fortification) &&
                    entities.TryGetComponent(entity, out SpatialPresence standing) &&
                    standing.Metadata.Mobility == SpatialMobility.Mobile)
                    continue;
                return new BuildingPlacementResult(
                    false,
                    BuildingPlacementFailureReason.Obstructed,
                    buildingId,
                    groundPosition,
                    orientation,
                    bounds,
                    EntityId.Invalid);
            }
        }

        // Reserve one full grid lane around normal newly placed buildings. Existing
        // authored objects keep their original transforms and physical collision.
        if (playerGrid && !definition.RequiresResourceDeposit && !Fortification.IsPassable(fortification) &&
            !HasServiceLane(entities, gridEnvelope!.Value, ignoredEntity, fortification != FortificationKind.None))
            return new(false, BuildingPlacementFailureReason.ServiceLaneUnavailable,
                buildingId, groundPosition, orientation, bounds, EntityId.Invalid)
            { GridEnvelope = gridEnvelope };

        EntityId deposit = EntityId.Invalid;
        if (definition.RequiresResourceDeposit)
        {
            deposit = FindDepositAtPosition(
                entities,
                groundPosition.X,
                groundPosition.Z);

            if (!deposit.IsValid)
            {
                return new BuildingPlacementResult(
                    false,
                    BuildingPlacementFailureReason.ResourceDepositRequired,
                    buildingId,
                    groundPosition,
                    orientation,
                    bounds,
                    EntityId.Invalid);
            }
        }

        // Buildings may not strand an existing bay, including a currently occupied
        // extended approach. This does not add lane shapes to navigation blockers.
        foreach (EntityId dock in entities.Query<VehicleDockSlot>())
        {
            var slot = entities.GetComponent<VehicleDockSlot>(dock);
            if (dock != ignoredEntity && slot.Pose.IntersectsLane(bounds))
                return new(false, BuildingPlacementFailureReason.LoadingCorridorUnavailable, buildingId,
                    groundPosition, orientation, bounds, deposit) { LoadingCorridor = slot.Pose.CorridorBounds };
        }
        _spatialIndex.QueryAabb(new AxisAlignedBounds(bounds.Minimum - new Vector3(64, 16, 64), bounds.Maximum + new Vector3(64, 16, 64)), _queryBuffer);
        foreach (EntityId neighbor in _queryBuffer.Results)
        {
            if (neighbor == ignoredEntity || !entities.TryGetComponent(neighbor, out BuildingLoadingDock existingDock) ||
                !entities.TryGetComponent(neighbor, out WorldTransform existingBuilding)) continue;
            var design = WorldTransform.Identity with { Scale = new Vector3(3.4f, 2.5f, 6.8f) };
            if (VehicleDockPose.TryCreate(existingDock, existingBuilding, design, out var existingPose) && existingPose.IntersectsLane(bounds))
                return new(false, BuildingPlacementFailureReason.LoadingCorridorUnavailable, buildingId,
                    groundPosition, orientation, bounds, deposit) { LoadingCorridor = existingPose.CorridorBounds };
        }

        AxisAlignedBounds? loadingCorridor = null;
        if (definition.LoadingDock is BuildingLoadingDock loadingDock)
        {
            var buildingTransform = new WorldTransform(groundPosition + new Vector3(0, definition.Footprint.Height * 0.5f, 0), BuildingFootprint.GetRotation(orientation), Vector3.One);
            var designTruck = WorldTransform.Identity with { Scale = new Vector3(3.4f, 2.5f, 6.8f) };
            if (!VehicleDockPose.TryCreate(loadingDock, buildingTransform, designTruck, out var dockPose))
                return BuildingPlacementResult.Invalid(BuildingPlacementFailureReason.LoadingCorridorUnavailable, buildingId, groundPosition, orientation);
            loadingCorridor = dockPose.CorridorBounds;
            bool clear = dockPose.HasDrivableTerrain(_terrain) && !dockPose.IntersectsLane(bounds);
            if (clear)
            {
                _spatialIndex.QueryAabb(loadingCorridor.Value, _queryBuffer, order: SpatialQueryOrder.StableEntityId);
                foreach (EntityId occupant in _queryBuffer.Results)
                    if (occupant != ignoredEntity && _spatialIndex.TryGetEntry(occupant, out SpatialEntry entry) &&
                        dockPose.IntersectsLane(entry.Bounds)) { clear = false; break; }
            }
            if (!clear)
                return new BuildingPlacementResult(false, BuildingPlacementFailureReason.LoadingCorridorUnavailable,
                    buildingId, groundPosition, orientation, bounds, deposit) { LoadingCorridor = loadingCorridor };
        }

        return new BuildingPlacementResult(
            true,
            BuildingPlacementFailureReason.None,
            buildingId,
            groundPosition,
            orientation,
            bounds,
            deposit) { LoadingCorridor = loadingCorridor, GridEnvelope = gridEnvelope };
    }

    private static bool IsNearCommandCore(EntityRegistry entities, PlayerId issuer, Vector3 position, float meters)
    {
        foreach (EntityId entity in entities.Query<CompletedBuilding, WorldTransform>())
            if (entities.GetComponent<CompletedBuilding>(entity) is { BuildingId: var id, Owner: var owner } && id == BuildingIds.CommandCore && owner == issuer &&
                entities.GetComponent<WorldTransform>(entity).Position is var core && Vector2.Distance(new(core.X, core.Z), new(position.X, position.Z)) <= meters) return true;
        return false;
    }

    private bool HasTroopsNearby(EntityRegistry entities, PlayerId issuer, Vector3 position)
    {
        _spatialIndex.QueryRadius(position, Fortification.TroopRadiusMeters, _queryBuffer,
            new SpatialQueryFilter(Mobility: SpatialMobility.Mobile), SpatialQueryOrder.StableEntityId);
        foreach (EntityId entity in _queryBuffer.Results)
            if (entities.HasComponent<WeaponState>(entity) &&
                entities.TryGetComponent(entity, out ControllableEntity control) && control.Owner == issuer) return true;
        return false;
    }

    private bool HasServiceLane(EntityRegistry entities, AxisAlignedBounds proposed, EntityId ignoredEntity,
        bool isFortification)
    {
        float lane = ConstructionGrid.CellSizeMeters;
        var search = new AxisAlignedBounds(
            new Vector3(proposed.Minimum.X - lane, _terrain.WorldBounds.Minimum.Y, proposed.Minimum.Z - lane),
            new Vector3(proposed.Maximum.X + lane, _terrain.WorldBounds.Maximum.Y, proposed.Maximum.Z + lane));
        _spatialIndex.QueryAabb(search, _queryBuffer, order: SpatialQueryOrder.StableEntityId);
        foreach (EntityId neighbor in _queryBuffer.Results)
        {
            if (neighbor == ignoredEntity) continue;
            bool building = entities.HasComponent<ConstructionSite>(neighbor) ||
                            entities.HasComponent<CompletedBuilding>(neighbor);
            // Segments may touch each other, and nothing needs access to a trench.
            if (entities.TryGetComponent(neighbor, out Fortification segment) &&
                (isFortification || Fortification.IsPassable(segment.Kind))) continue;
            if (!building || !_spatialIndex.TryGetEntry(neighbor, out SpatialEntry entry)) continue;

            // Legacy buildings may have arbitrary pivots; reserve around their actual
            // physical bounds without moving or rounding their existing positions.
            AxisAlignedBounds physical = entry.Bounds;
            float halfX = MathF.Ceiling(
                (physical.Maximum.X - physical.Minimum.X) / lane) * lane * 0.5f;
            float halfZ = MathF.Ceiling(
                (physical.Maximum.Z - physical.Minimum.Z) / lane) * lane * 0.5f;
            float gapX = MathF.Max(
                physical.Center.X - halfX - proposed.Maximum.X,
                proposed.Minimum.X - (physical.Center.X + halfX));
            float gapZ = MathF.Max(
                physical.Center.Z - halfZ - proposed.Maximum.Z,
                proposed.Minimum.Z - (physical.Center.Z + halfZ));
            if (gapX < lane - 0.001f && gapZ < lane - 0.001f)
                return false;
        }
        return true;
    }

    private static bool IsDisconnectedAdapterAtPort(
        EntityRegistry entities, EntityId entity, PlayerId owner, BuildingDefinition definition,
        Vector3 groundPosition, BuildingOrientation orientation, AxisAlignedBounds bounds)
    {
        if (!entities.TryGetComponent(entity, out ConveyorPiece piece) || piece.Owner != owner ||
            piece.Placement.Module is not (ConveyorModule.InputAdapter or ConveyorModule.OutputAdapter) ||
            !piece.Attachment.IsValid || entities.IsAlive(piece.Attachment) ||
            ConveyorGeometry.Overlap(bounds, piece.Placement.Bounds, inset: .0001f))
            return false;

        Vector3 dimensions = ConveyorGeometry.BuildingPortDimensions(definition.Id);
        if (dimensions == default || Vector3.DistanceSquared(dimensions, new Vector3(
                definition.Footprint.Width, definition.Footprint.Height, definition.Footprint.Depth)) > .001f)
            return false;
        bool input = piece.Placement.Module == ConveyorModule.OutputAdapter;
        if (input && definition.Id == BuildingIds.Extractor ||
            !input && (definition.Id == BuildingIds.Barracks || definition.Id == BuildingIds.VehicleFactory || definition.Id == BuildingIds.Helipad))
            return false;

        Quaternion rotation = BuildingFootprint.GetRotation(orientation);
        float sign = input ? -1 : 1;
        Vector3 port = groundPosition + Vector3.Transform(new Vector3(sign * dimensions.X / 2, 5.8f, 0), rotation);
        Vector3 facing = Vector3.Transform(sign * Vector3.UnitX, rotation);
        ConveyorSocket[] sockets = piece.Placement.Sockets;
        ConveyorSocket terminal = input ? sockets[^1] : sockets[0];
        // Only the exact old terminal may touch the replacement footprint. Its attachment remains
        // stale until the player explicitly reconnects it; all support/interior collisions still apply.
        return Vector3.DistanceSquared(port, terminal.Position) < .0004f &&
            Vector3.Dot(facing, terminal.Facing) < -.999f;
    }

    private bool IsWithinWorldBounds(in AxisAlignedBounds bounds)
    {
        AxisAlignedBounds world = _terrain.WorldBounds;
        return bounds.Minimum.X >= world.Minimum.X &&
               bounds.Maximum.X <= world.Maximum.X &&
               bounds.Minimum.Z >= world.Minimum.Z &&
               bounds.Maximum.Z <= world.Maximum.Z;
    }

    private static EntityId FindDepositAtPosition(
        EntityRegistry entities,
        float worldX,
        float worldZ)
    {
        foreach (EntityId entity in
                 entities.Query<ResourceDeposit>(QueryIterationOrder.StableByEntityIndex))
        {
            ResourceDeposit deposit =
                entities.GetComponent<ResourceDeposit>(entity);

            if (!deposit.IsDepleted &&
                worldX >= deposit.Bounds.Minimum.X &&
                worldX <= deposit.Bounds.Maximum.X &&
                worldZ >= deposit.Bounds.Minimum.Z &&
                worldZ <= deposit.Bounds.Maximum.Z)
            {
                return entity;
            }
        }

        return EntityId.Invalid;
    }
}
