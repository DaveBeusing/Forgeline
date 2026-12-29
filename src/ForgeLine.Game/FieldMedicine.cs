using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Treats infantry nearby. This costs nothing, but ends at <see cref="FieldMedicineRules.TreatmentLimit"/>.</summary>
public readonly record struct TreatmentProvider(PlayerId Owner, float RangeMeters);

/// <summary>Sends new soldiers to squads nearby and pays for them from its own stock.</summary>
public readonly record struct ReinforcementProvider(InventoryId InventoryId, PlayerId Owner, float RangeMeters);

/// <summary>A squad walks to a provider and stays there until it is complete again.</summary>
public readonly record struct ReinforceOrder(EntityId Provider, PlayerId Issuer, SimulationTick SubmittedAtTick, SimulationTick StartedAtTick, Vector3 Meeting);

public enum MedicPhase : byte { None, Going, Dragging, Treating }

/// <summary>What a field medic does without an order.</summary>
/// <param name="Follows">The squad next to which the medic stays.</param>
/// <param name="Target">Where the current way of the medic ends. Any other way comes from the player.</param>
public readonly record struct MedicState(EntityId Follows, EntityId Patient, MedicPhase Phase, SimulationTick Since, Vector3 Target);

public static class FieldMedicineRules
{
    /// <summary>Treatment restores a squad up to this share of its full health. The rest are new soldiers.</summary>
    public const double TreatmentLimit = .6;
    /// <summary>Share of the full health that treatment restores in one tick. Half a squad takes 25 seconds.</summary>
    public const double TreatmentPerTick = .001;
    /// <summary>New soldiers take this many times as long as the same share of a new squad.</summary>
    public const double ReinforcementTimeFactor = 3;
    public const float BuildingRangeMeters = 35, VehicleRangeMeters = 15;
    public const float PatientRadiusMeters = 40, HoldRadiusMeters = 20, FollowRadiusMeters = 80;
    public const uint TreatTicks = 4 * FixedTickClock.DefaultTicksPerSecond;

    public static int SoldiersOf(UnitId unit) => unit == UnitIds.FieldMedic ? 1 : unit == UnitIds.AntiTankTeam ? 2 : unit == UnitIds.MachineGunTeam || unit == UnitIds.MortarTeam ? 3 : 4;

    /// <summary>The health of a squad when nobody who still stands is wounded.</summary>
    public static double HealthOfTheStanding(UnitId unit, in HealthState health)
    {
        int soldiers = SoldiersOf(unit);
        double standing = Math.Ceiling(health.Current / health.Maximum * soldiers - 1e-6);
        return Math.Min(health.Maximum, standing / soldiers * health.Maximum);
    }

    /// <summary>Nobody shoots at the unit and it shoots at nobody.</summary>
    public static bool IsCalm(EntityRegistry entities, EntityId unit) =>
        (!entities.TryGetComponent(unit, out SuppressionState suppression) || suppression.Level == SuppressionLevel.Normal) &&
        (!entities.TryGetComponent(unit, out WeaponState weapon) || !weapon.Target.IsValid);

    public static bool IsHurtInfantry(EntityRegistry entities, EntityId unit, out HealthState health)
    {
        health = default;
        return entities.TryGetComponent(unit, out UnitIdentity identity) && UnitIds.IsInfantry(identity.UnitId) && !entities.HasComponent<Passenger>(unit) &&
            entities.TryGetComponent(unit, out health) && !health.IsDepleted && health.Current < health.Maximum;
    }

    internal static bool HasMaterial(InventoryStore inventories, in ReinforcementProvider offer) =>
        inventories.GetAvailableQuantity(offer.InventoryId, ResourceIds.Steel) > 1 && inventories.GetAvailableQuantity(offer.InventoryId, ResourceIds.Electronics) > 1;

    /// <summary>The nearest place that can send new soldiers. A place without material only counts if there is no other one.</summary>
    public static bool TryFindReinforcement(EntityRegistry entities, InventoryStore inventories, PlayerId owner, Vector3 position, bool free, out EntityId provider)
    {
        provider = EntityId.Invalid;
        (bool Empty, float Distance) best = (true, float.PositiveInfinity);
        foreach (EntityId candidate in entities.Query<ReinforcementProvider, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            ReinforcementProvider offer = entities.GetComponent<ReinforcementProvider>(candidate);
            if (offer.Owner != owner || !inventories.Contains(offer.InventoryId)) continue;
            bool empty = !free && !HasMaterial(inventories, offer);
            Vector3 way = entities.GetComponent<WorldTransform>(candidate).Position - position;
            (bool, float) rank = (empty, way.X * way.X + way.Z * way.Z);
            if (rank.CompareTo(best) < 0) (best, provider) = (rank, candidate);
        }
        return provider.IsValid;
    }

    /// <summary>Whether the player has any place that sends new soldiers.</summary>
    public static bool CanReinforce(EntityRegistry entities, PlayerId owner)
    {
        foreach (EntityId provider in entities.Query<ReinforcementProvider>())
            if (entities.GetComponent<ReinforcementProvider>(provider).Owner == owner) return true;
        return false;
    }

    /// <summary>Gives the order to every damaged squad among the units. The system then chooses the place.</summary>
    internal static HashSet<EntityId> Reinforce(SimulationContext context, PlayerId owner, ReadOnlySpan<EntityId> units, SimulationTick submittedAt)
    {
        EntityRegistry entities = context.Entities;
        var taken = new HashSet<EntityId>();
        if (!CanReinforce(entities, owner)) return taken;
        foreach (EntityId unit in units)
        {
            if (!entities.IsAlive(unit) || !IsHurtInfantry(entities, unit, out _) || !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != owner) continue;
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            VehicleDockingService.Put(entities, unit, new ReinforceOrder(EntityId.Invalid, owner, submittedAt, default, default));
            taken.Add(unit);
        }
        return taken;
    }
}

public readonly record struct FieldMedicineMetrics(int Treated, int Reinforced, int WithoutMaterial, int MedicsAtWork, double TotalSteel, double TotalElectronics);

/// <summary>Treats infantry, sends new soldiers to squads and lets medics look after the squads around them.</summary>
public sealed class FieldMedicineSystem : ISimulationSystem
{
    private const int RetryTicks = 40, GiveUpTicks = 30 * FixedTickClock.DefaultTicksPerSecond, SearchTicks = 10;
    private const float AtPatientMeters = 6, DragMeters = 14, FollowGapMeters = 16, DragSpeed = 1.6f;
    private readonly InventoryStore _inventories;
    private readonly UnitDefinitionCatalog _definitions;
    private readonly HierarchicalNavigationSystem _navigation;
    private readonly ITerrainQuery _terrain;
    private readonly CoverMap _cover;
    private readonly List<EntityId> _units = [], _treatment = [];
    private readonly HashSet<EntityId> _patients = [], _served = [], _waiting = [];
    private readonly List<CoverSpot> _spots = [];
    private double _steel, _electronics;

    public FieldMedicineSystem(InventoryStore inventories, UnitDefinitionCatalog definitions, HierarchicalNavigationSystem navigation, ITerrainQuery terrain, CoverMap cover)
    {
        ArgumentNullException.ThrowIfNull(inventories);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(cover);
        (_inventories, _definitions, _navigation, _terrain, _cover) = (inventories, definitions, navigation, terrain, cover);
    }

    internal PlayerCostPolicy CostPolicy { get; init; } = PlayerCostPolicy.Normal;

    public SimulationPhase Phase => SimulationPhase.Supply;

    public FieldMedicineMetrics Metrics { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<TreatmentProvider>() + entities.GetComponentCount<ReinforcementProvider>() + entities.GetComponentCount<MedicState>() == 0) return;
        int treated = 0, reinforced = 0, waiting = 0, working = 0;
        _served.Clear();
        _waiting.Clear();
        RefillVehicles(context);

        Collect<ReinforceOrder>(entities);
        foreach (EntityId unit in _units)
            if (Approach(context, unit, out EntityId provider)) Serve(unit, provider);
        // A retreat to a place with new soldiers ends the same way.
        Collect<RetreatRecoveryState>(entities);
        foreach (EntityId unit in _units)
            if (FieldMedicineRules.IsHurtInfantry(entities, unit, out _))
                Serve(unit, entities.GetComponent<RetreatRecoveryState>(unit).Provider);

        _treatment.Clear();
        foreach (EntityId provider in entities.Query<TreatmentProvider, WorldTransform>(QueryIterationOrder.StableByEntityIndex)) _treatment.Add(provider);
        Collect<UnitIdentity>(entities);
        foreach (EntityId unit in _units)
        {
            if (_served.Contains(unit) || !UnitIds.IsInfantry(entities.GetComponent<UnitIdentity>(unit).UnitId)) continue;
            if (FieldMedicineRules.IsHurtInfantry(entities, unit, out HealthState health) && TryTreat(entities, unit, health, out EntityId provider, out double restored))
            {
                treated++;
                VehicleDockingService.Put(entities, unit, new RepairRecoveryState(provider, RepairRecoveryStatus.Repairing, restored, 0, context.Tick));
            }
            else if (!_waiting.Contains(unit) && entities.HasComponent<RepairRecoveryState>(unit)) entities.RemoveComponent<RepairRecoveryState>(unit);
        }

        Collect<MedicState>(entities);
        _patients.Clear();
        foreach (EntityId medic in _units)
            if (entities.GetComponent<MedicState>(medic).Patient is { IsValid: true } patient) _patients.Add(patient);
        foreach (EntityId medic in _units) if (Care(context, medic)) working++;
        Metrics = new(treated, reinforced, waiting, working, _steel, _electronics);

        void Serve(EntityId unit, EntityId provider)
        {
            if (!Reinforce(context, unit, provider, out RepairRecoveryState state)) return;
            VehicleDockingService.Put(entities, unit, state);
            // Without material the squad can at least be treated.
            if (state.Status == RepairRecoveryStatus.NoMaterial) { _waiting.Add(unit); waiting++; }
            else { _served.Add(unit); reinforced++; }
        }
    }

    private void Collect<T>(EntityRegistry entities) where T : struct
    {
        _units.Clear();
        foreach (EntityId unit in entities.Query<T>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
    }

    // A vehicle at a depot takes on replacements again.
    private void RefillVehicles(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        foreach (EntityId vehicle in entities.Query<ReinforcementProvider, UnitIdentity>(QueryIterationOrder.StableByEntityIndex))
        {
            ReinforcementProvider stock = entities.GetComponent<ReinforcementProvider>(vehicle);
            IReadOnlyList<UnitResourceCost> full = _definitions[entities.GetComponent<UnitIdentity>(vehicle).UnitId].ReplacementStock;
            if (full.All(item => _inventories.GetQuantity(stock.InventoryId, item.ResourceId) >= item.Quantity)) continue;
            Vector3 position = entities.GetComponent<WorldTransform>(vehicle).Position;
            foreach (EntityId depot in entities.Query<SupplyProvider, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            {
                SupplyProvider provider = entities.GetComponent<SupplyProvider>(depot);
                if (provider.Owner != stock.Owner || !provider.Enabled || !IsWithin(position, entities.GetComponent<WorldTransform>(depot).Position, provider.ResupplyRangeMeters)) continue;
                foreach (UnitResourceCost item in full)
                {
                    double amount = Math.Min(Math.Min(item.Quantity / 100, item.Quantity - _inventories.GetQuantity(stock.InventoryId, item.ResourceId)), _inventories.GetAvailableQuantity(provider.InventoryId, item.ResourceId));
                    if (amount > 0 && _inventories.Remove(provider.InventoryId, item.ResourceId, amount).Succeeded) _inventories.Add(stock.InventoryId, item.ResourceId, amount);
                }
                break;
            }
        }
    }

    private bool Approach(SimulationContext context, EntityId unit, out EntityId provider)
    {
        EntityRegistry entities = context.Entities;
        ReinforceOrder order = entities.GetComponent<ReinforceOrder>(unit);
        provider = order.Provider;
        bool begun = order.StartedAtTick != default, travels = TacticalCommandUtilities.TryGetMovementIntent(context, unit, out MovementOrder way);
        bool superseded = entities.HasComponent<CombatOrderState>(unit) || begun && (entities.HasComponent<MovementGroupMember>(unit) ||
            travels && (way.SubmittedAtTick != order.SubmittedAtTick || way.WorldTarget != order.Meeting));
        if (superseded || !FieldMedicineRules.IsHurtInfantry(entities, unit, out _))
        {
            if (!superseded && begun) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            entities.RemoveComponent<ReinforceOrder>(unit);
            return false;
        }
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        // The provider can be lost on the way.
        if ((!entities.IsAlive(provider) || !entities.TryGetComponent(provider, out ReinforcementProvider offer)) &&
            (!FieldMedicineRules.TryFindReinforcement(entities, _inventories, order.Issuer, position, CostPolicy.WaivesMaterials(order.Issuer), out provider) || !entities.TryGetComponent(provider, out offer)))
        {
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            entities.RemoveComponent<ReinforceOrder>(unit);
            return false;
        }
        // Another place may still have what this one has run out of.
        if (!CostPolicy.WaivesMaterials(order.Issuer) && !FieldMedicineRules.HasMaterial(_inventories, offer) &&
            FieldMedicineRules.TryFindReinforcement(entities, _inventories, order.Issuer, position, free: false, out EntityId other) &&
            entities.GetComponent<ReinforcementProvider>(other) is var better && FieldMedicineRules.HasMaterial(_inventories, better)) (provider, offer) = (other, better);
        Vector3 place = entities.GetComponent<WorldTransform>(provider).Position;
        if (IsWithin(position, place, offer.RangeMeters * .8f))
        {
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            if (!begun || provider != order.Provider) entities.SetComponent(unit, order with { Provider = provider, StartedAtTick = context.Tick });
            return true;
        }
        if (!begun || provider != order.Provider || !travels && context.Tick.Value >= order.StartedAtTick.Value + RetryTicks)
        {
            Vector3 meeting = OpenPlaceNear(place, position, offer.RangeMeters * .65f);
            VehicleDockingService.Put(entities, unit, new MovementOrder(order.Issuer, meeting, order.SubmittedAtTick, context.Tick));
            entities.SetComponent(unit, order with { Provider = provider, StartedAtTick = context.Tick, Meeting = meeting });
        }
        return false;
    }

    private bool Reinforce(SimulationContext context, EntityId unit, EntityId provider, out RepairRecoveryState state)
    {
        EntityRegistry entities = context.Entities;
        state = default;
        if (!entities.IsAlive(provider) || !entities.TryGetComponent(provider, out ReinforcementProvider offer) || !_inventories.Contains(offer.InventoryId) ||
            !IsWithin(entities.GetComponent<WorldTransform>(unit).Position, entities.GetComponent<WorldTransform>(provider).Position, offer.RangeMeters) ||
            !FieldMedicineRules.IsCalm(entities, unit) || !FieldMedicineRules.IsHurtInfantry(entities, unit, out HealthState health)) return false;
        UnitDefinition definition = _definitions[entities.GetComponent<UnitIdentity>(unit).UnitId];
        double share = Math.Min(1 / (definition.ProductionTicks * FieldMedicineRules.ReinforcementTimeFactor), 1 - health.Current / health.Maximum);
        double steel = CostOf(definition, ResourceIds.Steel) * share, electronics = CostOf(definition, ResourceIds.Electronics) * share;
        if (!CostPolicy.WaivesMaterials(offer.Owner))
        {
            if (_inventories.GetAvailableQuantity(offer.InventoryId, ResourceIds.Steel) < steel || _inventories.GetAvailableQuantity(offer.InventoryId, ResourceIds.Electronics) < electronics)
            {
                state = new(provider, RepairRecoveryStatus.NoMaterial, 0, 0, context.Tick);
                return true;
            }
            _inventories.Remove(offer.InventoryId, ResourceIds.Steel, steel);
            _inventories.Remove(offer.InventoryId, ResourceIds.Electronics, electronics);
            _steel += steel;
            _electronics += electronics;
        }
        else steel = electronics = 0;
        double current = Math.Min(health.Maximum, health.Current + share * health.Maximum);
        if (health.Maximum - current < 1e-6) current = health.Maximum;
        entities.SetComponent(unit, new HealthState(current, health.Maximum));
        UnitExperienceRules.Dilute(entities, unit, health.Current, current);
        state = new(provider, current >= health.Maximum ? RepairRecoveryStatus.FullyRecovered : RepairRecoveryStatus.Repairing, current - health.Current, steel + electronics, context.Tick);
        return true;
    }

    private static double CostOf(UnitDefinition definition, ResourceId resource)
    {
        foreach (UnitResourceCost cost in definition.Costs) if (cost.ResourceId == resource) return cost.Quantity;
        return 0;
    }

    private bool TryTreat(EntityRegistry entities, EntityId unit, in HealthState health, out EntityId provider, out double restored)
    {
        provider = EntityId.Invalid;
        restored = Math.Min(FieldMedicineRules.TreatmentPerTick * health.Maximum, health.Maximum * FieldMedicineRules.TreatmentLimit - health.Current);
        if (restored <= 0 || _treatment.Count == 0 || !FieldMedicineRules.IsCalm(entities, unit) || !entities.TryGetComponent(unit, out ControllableEntity control)) return false;
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        foreach (EntityId candidate in _treatment)
        {
            TreatmentProvider offer = entities.GetComponent<TreatmentProvider>(candidate);
            if (offer.Owner == control.Owner && IsWithin(position, entities.GetComponent<WorldTransform>(candidate).Position, offer.RangeMeters)) { provider = candidate; break; }
        }
        if (!provider.IsValid) return false;
        entities.SetComponent(unit, new HealthState(health.Current + restored, health.Maximum));
        return true;
    }

    private bool Care(SimulationContext context, EntityId medic)
    {
        EntityRegistry entities = context.Entities;
        MedicState state = entities.GetComponent<MedicState>(medic);
        bool travels = TacticalCommandUtilities.TryGetMovementIntent(context, medic, out MovementOrder way);
        bool holds = entities.TryGetComponent(medic, out CombatOrderState order) && order.Kind == CombatOrderKind.HoldPosition;
        // Every order of the player goes first. Afterwards the medic looks for a squad again.
        if (entities.HasComponent<Passenger>(medic) || entities.HasComponent<BoardOrder>(medic) || entities.HasComponent<Garrison>(medic) || entities.HasComponent<GarrisonOrder>(medic) ||
            entities.HasComponent<ReinforceOrder>(medic) || entities.HasComponent<MovementGroupMember>(medic) || entities.HasComponent<QueuedUnitOrders>(medic) || entities.HasComponent<ResupplyOrder>(medic) ||
            !holds && entities.HasComponent<CombatOrderState>(medic) && travels || travels && way.WorldTarget != state.Target)
        {
            if (state != default) entities.SetComponent(medic, default(MedicState));
            return false;
        }
        PlayerId owner = entities.GetComponent<ControllableEntity>(medic).Owner;
        Vector3 position = entities.GetComponent<WorldTransform>(medic).Position;
        float radius = holds ? FieldMedicineRules.HoldRadiusMeters : FieldMedicineRules.PatientRadiusMeters;
        if (state.Patient.IsValid && !(IsPatient(entities, state.Patient, owner) && IsWithin(position, entities.GetComponent<WorldTransform>(state.Patient).Position, radius + 10) &&
            context.Tick.Value < state.Since.Value + GiveUpTicks))
        {
            Stop();
            state = state with { Patient = EntityId.Invalid, Phase = MedicPhase.None, Since = context.Tick, Target = default };
        }
        bool due = (context.Tick.Value + medic.Index) % SearchTicks == 0;
        if (!state.Patient.IsValid && due && Nearest(owner, position, radius, patient: true) is { IsValid: true } found && _patients.Add(found))
            state = state with { Patient = found, Phase = MedicPhase.Going, Since = context.Tick, Target = default };
        if (state.Patient.IsValid) Treat();
        else if (due && !holds) Follow();
        VehicleDockingService.Put(entities, medic, state);
        return state.Patient.IsValid;

        void Treat()
        {
            Vector3 patient = entities.GetComponent<WorldTransform>(state.Patient).Position;
            switch (state.Phase)
            {
                case MedicPhase.Going when IsWithin(position, patient, AtPatientMeters):
                    Stop();
                    if (_cover.ProtectionAt(position).DamageMultiplier >= 1 && TryFindShelter(position, out Vector3 shelter))
                    {
                        state = state with { Phase = MedicPhase.Dragging, Since = context.Tick };
                        Go(shelter);
                        VehicleDockingService.Put(entities, medic, new FormationMovementConstraint(DragSpeed));
                    }
                    else state = state with { Phase = MedicPhase.Treating, Since = context.Tick, Target = default };
                    break;
                case MedicPhase.Going when !travels || !IsWithin(state.Target, patient, 6):
                    Go(OpenPlaceNear(patient, position, 3.5f));
                    break;
                case MedicPhase.Dragging when !travels:
                    Stop();
                    state = state with { Phase = MedicPhase.Treating, Since = context.Tick, Target = default };
                    break;
                case MedicPhase.Treating when context.Tick.Value >= state.Since.Value + FieldMedicineRules.TreatTicks:
                    HealthState health = entities.GetComponent<HealthState>(state.Patient);
                    entities.SetComponent(state.Patient, new HealthState(FieldMedicineRules.HealthOfTheStanding(entities.GetComponent<UnitIdentity>(state.Patient).UnitId, health), health.Maximum));
                    UnitExperienceRules.RecordSupport(entities, medic, state.Patient, UnitExperienceRules.TreatmentPoints, context.Tick);
                    state = state with { Patient = EntityId.Invalid, Phase = MedicPhase.None, Since = context.Tick };
                    break;
            }
        }

        void Follow()
        {
            if (!state.Follows.IsValid || !IsOwnSquad(entities, state.Follows, owner) || !IsWithin(position, entities.GetComponent<WorldTransform>(state.Follows).Position, FieldMedicineRules.FollowRadiusMeters * 3))
                state = state with { Follows = Nearest(owner, position, FieldMedicineRules.FollowRadiusMeters, patient: false), Phase = MedicPhase.None };
            if (!state.Follows.IsValid) return;
            Vector3 squad = entities.GetComponent<WorldTransform>(state.Follows).Position;
            if (!IsWithin(position, squad, FollowGapMeters) && (!travels || !IsWithin(state.Target, squad, FollowGapMeters))) Go(OpenPlaceNear(squad, position, 8));
        }

        void Go(Vector3 target)
        {
            MoveEntitiesCommand.ClearCombatIntent(context, medic);
            VehicleDockingService.Put(entities, medic, new MovementOrder(owner, target, context.Tick, context.Tick));
            state = state with { Target = target };
            travels = true;
        }

        void Stop()
        {
            if (state.Phase == MedicPhase.Dragging) TacticalCommandUtilities.RemoveIfPresent<FormationMovementConstraint>(context, medic);
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, medic);
            travels = false;
        }

        EntityId Nearest(PlayerId side, Vector3 from, float reach, bool patient)
        {
            EntityId best = EntityId.Invalid;
            float shortest = reach * reach;
            foreach (EntityId squad in entities.Query<SuppressionProfile, UnitIdentity>(QueryIterationOrder.StableByEntityIndex))
            {
                if (squad == medic || patient && (_patients.Contains(squad) || !IsPatient(entities, squad, side)) || !patient && !IsOwnSquad(entities, squad, side)) continue;
                float distance = Flat(entities.GetComponent<WorldTransform>(squad).Position - from).LengthSquared();
                if (distance < shortest) (shortest, best) = (distance, squad);
            }
            return best;
        }
    }

    private static bool IsOwnSquad(EntityRegistry entities, EntityId unit, PlayerId owner) =>
        entities.IsAlive(unit) && !entities.HasComponent<MedicState>(unit) && !entities.HasComponent<Passenger>(unit) &&
        entities.TryGetComponent(unit, out ControllableEntity control) && control.Owner == owner &&
        entities.TryGetComponent(unit, out UnitIdentity identity) && UnitIds.IsInfantry(identity.UnitId) && entities.TryGetComponent(unit, out HealthState health) && !health.IsDepleted;

    private static bool IsPatient(EntityRegistry entities, EntityId unit, PlayerId owner) =>
        IsOwnSquad(entities, unit, owner) && !entities.HasComponent<Garrison>(unit) && FieldMedicineRules.IsHurtInfantry(entities, unit, out HealthState health) && FieldMedicineRules.IsCalm(entities, unit) &&
        FieldMedicineRules.HealthOfTheStanding(entities.GetComponent<UnitIdentity>(unit).UnitId, health) - health.Current > health.Maximum * .01;

    private bool TryFindShelter(Vector3 position, out Vector3 shelter)
    {
        shelter = default;
        float shortest = DragMeters * DragMeters;
        _cover.FindSpots(position, DragMeters, _spots);
        foreach (CoverSpot spot in _spots)
        {
            Vector3 place = spot.Position;
            float distance = Flat(place - position).LengthSquared();
            if (distance >= shortest || distance < 4 || !IsOpen(ref place) || !_navigation.World.Grid.IsOpenLine(position, place)) continue;
            (shortest, shelter) = (distance, place);
        }
        return shelter != default;
    }

    private Vector3 OpenPlaceNear(Vector3 middle, Vector3 from, float gap)
    {
        Vector2 toward = Flat(from - middle);
        toward = toward.LengthSquared() < .01f ? Vector2.UnitY : Vector2.Normalize(toward);
        for (int step = 0; step < 8; step++)
        {
            float turn = (step % 2 == 0 ? step / 2 : -(step + 1) / 2) * (MathF.Tau / 8);
            (float sine, float cosine) = MathF.SinCos(turn);
            Vector3 place = middle + new Vector3(toward.X * cosine - toward.Y * sine, 0, toward.X * sine + toward.Y * cosine) * gap;
            if (IsOpen(ref place)) return place;
        }
        return middle;
    }

    private bool IsOpen(ref Vector3 place) => _terrain.TrySampleHeight(place.X, place.Z, out place.Y) &&
        _navigation.World.Grid.IsOpenGround(place, NavigationCapabilities.For(NavigationMovementClass.Infantry));

    private static bool IsWithin(Vector3 left, Vector3 right, float distance) => Flat(left - right).LengthSquared() <= distance * distance;

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
