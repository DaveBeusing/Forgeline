using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>
/// The unit a factory keeps building while it has nothing else to do. Every unit is a normal order at the full price.
/// While material is missing the factory waits: it holds nothing back and other orders go ahead.
/// </summary>
/// <param name="Request">The order that the factory placed for itself last. Cancelling it ends the repeat order.</param>
/// <param name="NextAtTick">Keeps the build time between two units when a rule waives it.</param>
public readonly record struct RepeatOrder(UnitId UnitId, PlayerId Owner, EntityId Request, SimulationTick NextAtTick)
{
    /// <summary>The most units one input may order.</summary>
    public const int MaximumBatch = 10;

    public static UnitId Of(EntityRegistry entities, EntityId facility) =>
        entities.TryGetComponent(facility, out RepeatOrder order) ? order.UnitId : UnitId.None;

    /// <summary>Starts, changes or, without a unit, ends the repeat order. Orders that already stand in the queue stay there.</summary>
    internal static bool Set(EntityRegistry entities, PlayerId issuer, EntityId facility, UnitId unit)
    {
        if (!entities.TryGetComponent(facility, out UnitProductionFacility state) || state.Owner != issuer) return false;
        if (!unit.IsSpecified) { if (entities.HasComponent<RepeatOrder>(facility)) entities.RemoveComponent<RepeatOrder>(facility); return true; }
        var order = new RepeatOrder(unit, issuer, EntityId.Invalid, SimulationTick.Zero);
        if (entities.HasComponent<RepeatOrder>(facility)) entities.SetComponent(facility, order); else entities.AddComponent(facility, order);
        return true;
    }
}

public sealed partial class UnitProductionSystem
{
    /// <summary>Places the next order of the repeat order once the queue is empty and everything for it is in stock.</summary>
    private bool TryRepeat(SimulationContext context, EntityId facilityEntity, ref UnitProductionFacility facility, out EntityId request, out UnitDefinition? unit)
    {
        request = EntityId.Invalid;
        unit = null;
        EntityRegistry entities = context.Entities;
        if (!entities.TryGetComponent(facilityEntity, out RepeatOrder order)) return false;
        if (order.Owner != facility.Owner || !_units.TryGet(order.UnitId, out unit) || !facility.Supports(unit.RequiredProductionCapability) ||
            !TechnologyStateQueries.IsCapabilityUnlocked(entities, facility.Owner, unit.RequiredTechnologyCapability))
        {
            entities.RemoveComponent<RepeatOrder>(facilityEntity);
            return false;
        }

        if (context.Tick < order.NextAtTick) return false;
        if (!CostPolicy.WaivesMaterials(facility.Owner) && !InputsAvailable(facility.InputInventory, unit))
        {
            facility.ClearActive(UnitProductionStatus.NoInput, UnitProductionBlockReason.NoInput);
            return false;
        }

        request = entities.CreateEntity();
        entities.AddComponent(request, new UnitProductionRequest(facilityEntity, unit.Id, Economy.ProductionPriority.Normal, context.Tick));
        entities.SetComponent(facilityEntity, order with { Request = request, NextAtTick = new(context.Tick.Value + unit.ProductionTicks) });
        return true;
    }

    private static void EndRepeat(EntityRegistry entities, EntityId facility, EntityId cancelled)
    {
        if (entities.TryGetComponent(facility, out RepeatOrder order) && order.Request == cancelled) entities.RemoveComponent<RepeatOrder>(facility);
    }
}
