using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public enum BuildCommandRejectionReason
{
    None = 0,
    UnknownBuilding = 1,
    InvalidSourceInventory = 2,
    SourceInventoryOwnershipMismatch = 3,
    InsufficientResources = 4,
    PlacementInvalid = 5
}

public readonly record struct BuildCommandMetrics(
    long AcceptedCommands,
    long RejectedCommands,
    BuildCommandRejectionReason LastRejection,
    BuildingPlacementFailureReason LastPlacementFailure,
    EntityId LastCreatedSite);

public readonly record struct BuildCommandResult(
    PlayerId Issuer,
    BuildingId BuildingId,
    bool Accepted,
    BuildCommandRejectionReason RejectionReason,
    BuildingPlacementFailureReason PlacementFailure,
    EntityId CreatedSite,
    SimulationTick ResolvedAtTick)
{
    public PlayerCommandCorrelationId CorrelationId { get; init; }
}

public readonly record struct BuildingConstructionMetrics(
    int ActiveSites,
    long CancelledSites,
    long CompletedBuildings);

public sealed class BuildCommand : ISimulationCommand
{
    public BuildCommand(
        PlayerId issuer,
        BuildingId buildingId,
        Vector3 position,
        BuildingOrientation orientation,
        EntityId sourceInventory,
        SimulationTick submittedAtTick,
        PlayerCommandCorrelationId correlationId = default,
        bool playerGrid = false)
    {
        if (!issuer.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(issuer));
        }

        if (!buildingId.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(buildingId));
        }

        if (!float.IsFinite(position.X) ||
            !float.IsFinite(position.Y) ||
            !float.IsFinite(position.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(position));
        }

        if (!Enum.IsDefined(orientation))
        {
            throw new ArgumentOutOfRangeException(nameof(orientation));
        }

        if (!sourceInventory.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceInventory));
        }

        Issuer = issuer;
        BuildingId = buildingId;
        Position = position;
        Orientation = orientation;
        SourceInventory = sourceInventory;
        SubmittedAtTick = submittedAtTick;
        CorrelationId = correlationId;
        PlayerGrid = playerGrid;
    }

    public PlayerId Issuer { get; }

    public BuildingId BuildingId { get; }

    public Vector3 Position { get; }

    public BuildingOrientation Orientation { get; }

    public EntityId SourceInventory { get; }

    public SimulationTick SubmittedAtTick { get; }

    public PlayerCommandCorrelationId CorrelationId { get; }

    public bool PlayerGrid { get; }

    public EntityId RequestEntity { get; private set; }

    public SimulationTick ExecutedAtTick { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        EntityId request = context.Entities.CreateEntity();
        context.Entities.AddComponent(
            request,
            new BuildingBuildRequest(
                Issuer,
                BuildingId,
                Position,
                Orientation,
                SourceInventory,
                SubmittedAtTick,
                context.Tick,
                CorrelationId,
                PlayerGrid));

        RequestEntity = request;
        ExecutedAtTick = context.Tick;
    }
}

public sealed class CancelConstructionCommand : ISimulationCommand
{
    public CancelConstructionCommand(
        PlayerId issuer,
        EntityId constructionSite,
        SimulationTick submittedAtTick)
    {
        if (!issuer.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(issuer));
        }

        if (!constructionSite.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(constructionSite));
        }

        Issuer = issuer;
        ConstructionSite = constructionSite;
        SubmittedAtTick = submittedAtTick;
    }

    public PlayerId Issuer { get; }

    public EntityId ConstructionSite { get; }

    public SimulationTick SubmittedAtTick { get; }

    public SimulationTick ExecutedAtTick { get; private set; }

    public bool Accepted { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        ExecutedAtTick = context.Tick;

        if (!context.Entities.IsAlive(ConstructionSite) ||
            !context.Entities.TryGetComponent(
                ConstructionSite,
                out ConstructionSite site) ||
            site.Owner != Issuer)
        {
            Accepted = false;
            return;
        }

        if (!context.Entities.HasComponent<ConstructionCancellationRequest>(
                ConstructionSite))
        {
            context.Entities.AddComponent(
                ConstructionSite,
                new ConstructionCancellationRequest(
                    Issuer,
                    SubmittedAtTick,
                    context.Tick));
        }

        Accepted = true;
    }
}

internal readonly record struct BuildingBuildRequest(
    PlayerId Issuer,
    BuildingId BuildingId,
    Vector3 Position,
    BuildingOrientation Orientation,
    EntityId SourceInventory,
    SimulationTick SubmittedAtTick,
    SimulationTick ExecutedAtTick,
    PlayerCommandCorrelationId CorrelationId,
    bool PlayerGrid);

public readonly record struct ConstructionCancellationRequest(
    PlayerId Issuer,
    SimulationTick SubmittedAtTick,
    SimulationTick ExecutedAtTick);

public readonly record struct ConstructionSite
{
    public ConstructionSite(
        BuildingId buildingId,
        PlayerId owner,
        InventoryId sourceInventory,
        SimulationTick startedAtTick,
        uint requiredTicks,
        uint progressTicks,
        ResourceId extractedResourceId = default,
        EntityId resourceDeposit = default)
    {
        if (!buildingId.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(buildingId));
        }

        if (!owner.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }

        if (!sourceInventory.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceInventory));
        }

        ArgumentOutOfRangeException.ThrowIfZero(requiredTicks);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            progressTicks,
            requiredTicks);

        BuildingId = buildingId;
        Owner = owner;
        SourceInventory = sourceInventory;
        StartedAtTick = startedAtTick;
        RequiredTicks = requiredTicks;
        ProgressTicks = progressTicks;
        ExtractedResourceId = extractedResourceId;
        ResourceDeposit = resourceDeposit;
    }

    public BuildingId BuildingId { get; }

    public PlayerId Owner { get; }

    public InventoryId SourceInventory { get; }

    public SimulationTick StartedAtTick { get; }

    public uint RequiredTicks { get; }

    public uint ProgressTicks { get; }

    public ResourceId ExtractedResourceId { get; }

    public EntityId ResourceDeposit { get; }

    /// <summary>The site was started without costs, so nothing is reserved for it.</summary>
    internal bool MaterialsWaived { get; init; }

    public bool IsComplete => ProgressTicks >= RequiredTicks;

    public float Progress =>
        RequiredTicks == 0
            ? 1.0f
            : Math.Clamp((float)ProgressTicks / RequiredTicks, 0.0f, 1.0f);

    public ConstructionSite Advance(bool finish = false)
    {
        uint next = !finish && ProgressTicks < RequiredTicks
            ? ProgressTicks + 1
            : RequiredTicks;

        return new ConstructionSite(
            BuildingId,
            Owner,
            SourceInventory,
            StartedAtTick,
            RequiredTicks,
            next,
            ExtractedResourceId,
            ResourceDeposit)
        {
            MaterialsWaived = MaterialsWaived
        };
    }
}

public readonly record struct CompletedBuilding(
    BuildingId BuildingId,
    PlayerId Owner,
    SimulationTick CompletedAtTick);

// Captured when reservations are consumed, not recalculated from the current recipe.
public readonly record struct PaidBuildingMaterials(BuildingResourceCost[] Costs)
{
    public IReadOnlyList<BuildingResourceCost> Items => Costs ?? [];
}

public readonly record struct CommandFacility;

public readonly record struct ProcessingFacility;
