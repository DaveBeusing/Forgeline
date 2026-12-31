using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>Shells of artillery tear holes into runways. The crew of the field fills them one after the other, and engineers nearby help.</summary>
public sealed class RunwayDamageSystem : ISimulationSystem
{
    private const float EdgeMeters = 1, SpacingMeters = 3;

    private readonly InventoryStore _inventories;
    private readonly CombatRuntime _combat;
    private readonly ArtilleryWeaponCatalog _artillery;
    private readonly List<EntityId> _craters = [];

    public RunwayDamageSystem(InventoryStore inventories, CombatRuntime combat, ArtilleryWeaponCatalog artillery)
    {
        ArgumentNullException.ThrowIfNull(inventories);
        ArgumentNullException.ThrowIfNull(combat);
        ArgumentNullException.ThrowIfNull(artillery);
        (_inventories, _combat, _artillery) = (inventories, combat, artillery);
    }

    internal PlayerCostPolicy CostPolicy { get; init; } = PlayerCostPolicy.Normal;

    public SimulationPhase Phase => SimulationPhase.Supply;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<Airfield>() == 0 && entities.GetComponentCount<RunwayCrater>() == 0) return;

        foreach (CombatEvent item in _combat.Events)
            if (item.Type == CombatEventType.Impact && _artillery.TryGet(item.Weapon, out ArtilleryWeaponDefinition? shell) && !shell!.ReachesBehindCover && !shell.LeavesNoHole) Hit(entities, item.Position, context.Tick);

        _craters.Clear();
        foreach (EntityId crater in entities.Query<RunwayCrater>(QueryIterationOrder.StableByEntityIndex)) _craters.Add(crater);
        _craters.Sort((left, right) =>
        {
            int order = entities.GetComponent<RunwayCrater>(left).Since.CompareTo(entities.GetComponent<RunwayCrater>(right).Since);
            return order != 0 ? order : left.Index.CompareTo(right.Index);
        });

        EntityId busy = EntityId.Invalid;
        foreach (EntityId crater in _craters)
        {
            EntityId field = entities.GetComponent<RunwayCrater>(crater).Field;
            if (!entities.IsAlive(field) || !entities.HasComponent<Airfield>(field)) { entities.DestroyEntity(crater); continue; }
            // One hole at a time, the oldest one first.
            if (field == busy || IsUnderFire(entities, field, context.Tick)) continue;
            busy = field;
            Fill(entities, field, crater);
        }
    }

    /// <summary>Makes a hole if the place is on a runway.</summary>
    internal static void Hit(EntityRegistry entities, Vector3 place, SimulationTick tick)
    {
        foreach (EntityId field in entities.Query<Airfield, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            WorldTransform ground = entities.GetComponent<WorldTransform>(field);
            Vector2 local = AirfieldGeometry.ToField(ground, false, place);
            Airfield state = entities.GetComponent<Airfield>(field);
            if (MathF.Abs(local.X - AirfieldGeometry.RunwayX) > AirfieldGeometry.RunwayWidthMeters * 0.5f + EdgeMeters || MathF.Abs(local.Y) > AirfieldGeometry.RunwayMeters * 0.5f + EdgeMeters) continue;
            entities.SetComponent(field, state with { LastHit = tick });
            if (state.Craters >= AirfieldRules.MaximumCraters) return;
            // A second shell in the same hole opens it again.
            foreach (EntityId known in entities.Query<RunwayCrater>())
                if (entities.GetComponent<RunwayCrater>(known) is var hole && hole.Field == field && Vector2.Distance(hole.Place, local) < SpacingMeters)
                {
                    entities.SetComponent(known, hole with { Filled = 0 });
                    return;
                }

            EntityId crater = entities.CreateEntity();
            entities.AddComponent(crater, new RunwayCrater(field, local, 0, tick));
            entities.SetComponent(field, entities.GetComponent<Airfield>(field) with { Craters = state.Craters + 1 });
            return;
        }
    }

    private static bool IsUnderFire(EntityRegistry entities, EntityId field, SimulationTick tick) =>
        entities.GetComponent<Airfield>(field).LastHit is { } hit && tick.Value < hit.Value + (ulong)AirfieldRules.CoverTicks;

    private void Fill(EntityRegistry entities, EntityId field, EntityId crater)
    {
        Airfield state = entities.GetComponent<Airfield>(field);
        RunwayCrater hole = entities.GetComponent<RunwayCrater>(crater);
        double part = (1 + EngineersAt(entities, field, state.Owner)) / (AirfieldRules.FillSeconds * FixedTickClock.DefaultTicksPerSecond), steel = part * AirfieldRules.FillSteel;
        if (!CostPolicy.WaivesMaterials(state.Owner))
        {
            if (!_inventories.Contains(state.InventoryId) || _inventories.GetAvailableQuantity(state.InventoryId, ResourceIds.Steel) < steel) return;
            _inventories.Remove(state.InventoryId, ResourceIds.Steel, steel);
        }

        if (hole.Filled + part < 1)
        {
            entities.SetComponent(crater, hole with { Filled = hole.Filled + part });
            return;
        }

        entities.DestroyEntity(crater);
        entities.SetComponent(field, state with { Craters = state.Craters - 1 });
    }

    private static int EngineersAt(EntityRegistry entities, EntityId field, PlayerId owner)
    {
        Vector3 middle = entities.GetComponent<WorldTransform>(field).Position;
        int count = 0;
        foreach (EntityId unit in entities.Query<UnitIdentity, WorldTransform>())
            if (entities.GetComponent<UnitIdentity>(unit).Roles.Has(UnitRole.Engineer) && entities.TryGetComponent(unit, out ControllableEntity control) && control.Owner == owner && !entities.HasComponent<Passenger>(unit) &&
                entities.GetComponent<WorldTransform>(unit).Position is var place && Vector2.Distance(new(place.X, place.Z), new(middle.X, middle.Z)) <= AirfieldRules.EngineerMeters) count++;
        return Math.Min(count, AirfieldRules.MaximumEngineers);
    }
}
