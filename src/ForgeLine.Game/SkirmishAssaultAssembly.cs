using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const int AssaultGroupSize = 8;
    private const float AssemblyRadiusMeters = 400.0f;
    private const double DepartureFuel = 0.85;
    private const double AssemblyFuelThreshold = 0.90;

    private const int SurplusInfantryTarget = 10;
    private const double SurplusSteel = 500.0;

    // An idle barracks beside full stores wins nothing. Squads need no scarce truck loads of fuel,
    // so spare steel becomes infantry once the offensive has started.
    private int ResolveOffensiveInfantryTarget(OwnedState owned, SkirmishOpponentConfiguration configuration)
    {
        int target = ResolveInitialInfantryTarget(configuration);
        if (!owned.DeepOffensiveCommitted) return target;

        double steel = 0.0;
        foreach (InventoryId inventory in owned.InventoryIds)
            steel += _inventories.GetAvailableQuantity(inventory, ResourceIds.Steel);
        return steel >= SurplusSteel ? Math.Max(target, SurplusInfantryTarget) : target;
    }

    // Units reaching a defended base one by one are lost one by one. They fill up beside the
    // home depot, which costs no truck load, and leave together once they are strong enough.
    private EntityId[] SelectDepartingUnits(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        EntityId[] units,
        SkirmishOpponentConfiguration configuration,
        bool opening,
        ref SkirmishOpponentState state)
    {
        // The opening attack meets few defenders. Waiting would only cost its surprise.
        if (opening && !configuration.Commander.OpeningWaits || !owned.DeepOffensiveCommitted) return units;

        EntityId[] waiting = units.Where(unit => IsAssembling(context, controller, owned, unit)).ToArray();
        if (waiting.Length == 0) return units;

        EntityId[] ready = waiting.Where(unit =>
            !context.Entities.TryGetComponent(unit, out UnitCombatReadiness readiness) ||
            readiness.Fuel >= DepartureFuel).ToArray();
        int usual = Math.Min(AssaultGroupSize, ResolveOffensiveInfantryTarget(owned, configuration));
        int required = IsMostlyAirborne(owned) ? SmallestAttack(owned, configuration) : usual;
        if (configuration.Commander.GatheredUnits > usual && !IsMostlyAirborne(owned))
        {
            if (state.GatheringSince == 0) state = state with { GatheringSince = context.Tick.Value };
            // After heavy losses the large force may never come together.
            if (context.Tick.Value - state.GatheringSince < configuration.OffensivePatienceTicks) required = configuration.Commander.GatheredUnits;
        }

        if (ready.Length < required)
        {
            // Rifles cannot damage buildings. Heavy units follow squads that are already on the way.
            int advancing = owned.CombatUnits.Count(unit =>
                owned.UnitByEntity.TryGetValue(unit, out UnitId type) && UnitRoles.Is(type, UnitRole.LineInfantry) &&
                HasDeparted(context, controller, unit));
            ready = advancing >= configuration.MinimumAttackUnits
                ? ready.Where(unit => IsSiegeUnit(owned, unit)).ToArray()
                : [];
        }
        else state = state with { GatheringSince = 0 };

        return units.Except(waiting.Except(ready)).ToArray();
    }

    // A squad crosses the map on a fraction of the fuel a tank needs, so one delivery to it moves
    // more of the attack forward. Only heavy units can win the match, so they come first once under way.
    private static BattlefieldSupplyPriority ResolveAssaultSupplyPriority(
        SkirmishOpponentController controller,
        OwnedState owned,
        EntityId unit,
        Vector3 position) =>
        IsSiegeUnit(owned, unit)
            ? owned.DeepOffensiveCommitted && !IsNearHome(controller, position)
                ? BattlefieldSupplyPriority.Critical
                : BattlefieldSupplyPriority.Normal
            : owned.UnitByEntity.TryGetValue(unit, out UnitId type) && UnitRoles.Is(type, UnitRole.LineInfantry)
                ? BattlefieldSupplyPriority.High
                : BattlefieldSupplyPriority.Normal;

    private static bool IsAssembling(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        EntityId unit) =>
        owned.DeepOffensiveCommitted &&
        owned.CombatUnits.Contains(unit) &&
        !owned.FinishingUnits.Contains(unit) &&
        !HasDeparted(context, controller, unit) &&
        context.Entities.TryGetComponent(unit, out WorldTransform transform) &&
        IsNearHome(controller, transform.Position);

    private static bool HasDeparted(SimulationContext context, SkirmishOpponentController controller, EntityId unit) =>
        context.Entities.TryGetComponent(unit, out CombatOrderState order) &&
        (order.Kind == CombatOrderKind.Attack ||
         order.Kind == CombatOrderKind.AttackMove && order.HasDestination && !IsNearHome(controller, order.Destination));

    private static bool IsNearHome(SkirmishOpponentController controller, Vector3 position) =>
        HorizontalDistanceSquared(position, controller.HomePosition) <= AssemblyRadiusMeters * AssemblyRadiusMeters;
}
