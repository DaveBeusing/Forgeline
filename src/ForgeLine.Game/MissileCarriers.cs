using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>The missiles of a vehicle that loads them one after the other, and what it did since it last changed its position.</summary>
/// <param name="Ready">Missiles that can start at once.</param>
/// <param name="LoadingSince">When it began with the next missile. Only meaningful while it loads.</param>
/// <param name="Fired">Missiles that it launched from here.</param>
/// <param name="FiredAt">When it launched the last one.</param>
/// <param name="Threat">Where the target of the last one was.</param>
/// <param name="Hit">Whether somebody hit it since then.</param>
/// <param name="Place">Where it goes to. Only meaningful while it moves.</param>
public readonly record struct MissileRack(int Ready, bool Loading, SimulationTick LoadingSince, int Fired, SimulationTick FiredAt, Vector3 Threat,
    double Health, bool Hit, bool Moves, Vector3 Place, SimulationTick TriedAt);

/// <summary>
/// Vehicles with a missile rack load while they stand and nothing is left to fire at, and leave their place after they have fired.
/// They look for one that the known enemies cannot see and never drive towards the target. How soon they leave follows the
/// setting for the advance: careful after every missile, balanced when the rack is empty, after a hit or when the target is gone,
/// fast never. Every order of the player comes first.
/// </summary>
public sealed class MissileCarrierSystem(InventoryStore inventories, WeaponCatalog weapons, UnitDefinitionCatalog units, FactionIntelligenceStore intelligence,
    HierarchicalNavigationSystem navigation, ITerrainQuery terrain, TerrainLineOfFirePolicy sight) : ISimulationSystem
{
    /// <summary>Without cover it goes at least this far.</summary>
    public const float LeaveMeters = 90;
    private const float UnknownEnemyMeters = 260, FarthestThreatMeters = 600, StepMeters = 4;
    private const int QuietTicks = 3 * FixedTickClock.DefaultTicksPerSecond, RetryTicks = 20, KnownTicks = 20 * FixedTickClock.DefaultTicksPerSecond;
    private static readonly float[] Lengths = [60, LeaveMeters, 120, 150], ShortLengths = [LeaveMeters, 60, 40], Turns = [0, 30, -30, 60, -60, 90, -90];
    private readonly HashSet<EntityId> _steering = [];
    // How far each kind of unit sees or fires.
    private readonly Dictionary<uint, float> _reach = units.Definitions.ToDictionary(static unit => (uint)unit.Id.Value,
        unit => Math.Max(unit.VisualSensorRangeMeters, unit.HasDirectWeapon ? weapons.GetRequired(unit.WeaponId).RangeMeters : 0));

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public static bool Applies(EntityRegistry entities, EntityId unit) => entities.HasComponent<MissileRack>(unit);

    /// <summary>How much of the next missile is loaded, from 0 to 1. 0 when the vehicle does not load.</summary>
    public static float LoadedShare(EntityRegistry entities, WeaponCatalog weapons, EntityId unit, SimulationTick now)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(weapons);
        return entities.TryGetComponent(unit, out MissileRack rack) && rack.Loading && entities.TryGetComponent(unit, out WeaponState weapon) &&
            weapons.GetRequired(weapon.WeaponId).RoundReloadTicks is { } ticks ? Math.Clamp((now.Value - (float)rack.LoadingSince.Value) / LoadTicks(entities, unit, ticks), 0, 1) : 0;
    }

    private static int LoadTicks(EntityRegistry entities, EntityId unit, int ticks) => UnitExperienceRules.ReloadTicks(ticks, UnitExperienceRules.FactorsOf(entities, unit).ReloadTime);

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        EntityId[] carriers = [.. entities.Query<MissileRack, WeaponState>(QueryIterationOrder.StableByEntityIndex)];
        if (carriers.Length == 0) return;
        _steering.Clear();
        foreach (EntityId missile in entities.Query<GuidedMissile, ProjectileState>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<GuidedMissile>(missile).Loss == MissileLoss.None) _steering.Add(entities.GetComponent<ProjectileState>(missile).Source);
        foreach (EntityId carrier in carriers)
        {
            WeaponState weapon = entities.GetComponent<WeaponState>(carrier);
            if (!weapon.MagazineInitialized || entities.GetComponent<HealthState>(carrier) is not { IsDepleted: false } health) continue;
            MissileRack before = entities.GetComponent<MissileRack>(carrier), rack = Watch(entities, carrier, before, weapon, health, context.Tick);
            rack = Load(context, carrier, rack, weapon);
            rack = Leave(context, carrier, rack, weapon);
            if (rack != before) entities.SetComponent(carrier, rack);
        }
    }

    private static MissileRack Watch(EntityRegistry entities, EntityId carrier, MissileRack rack, in WeaponState weapon, in HealthState health, SimulationTick now)
    {
        if (weapon.MagazineShotsRemaining < rack.Ready)
            rack = rack with
            {
                Fired = rack.Fired + rack.Ready - weapon.MagazineShotsRemaining, FiredAt = now, Loading = false,
                Threat = entities.TryGetComponent(weapon.Target, out WorldTransform target) ? target.Position : rack.Threat
            };
        return rack with { Ready = weapon.MagazineShotsRemaining, Hit = rack.Fired > 0 && (rack.Hit || health.Current < rack.Health), Health = health.Current };
    }

    private MissileRack Load(SimulationContext context, EntityId carrier, MissileRack rack, in WeaponState weapon)
    {
        EntityRegistry entities = context.Entities;
        WeaponDefinition definition = weapons.GetRequired(weapon.WeaponId);
        if (definition.RoundReloadTicks is not { } ticks) return rack;
        double stock = entities.TryGetComponent(carrier, out AmmunitionState ammunition) ? inventories.GetAvailableQuantity(ammunition.InventoryId, ResourceIds.Ammunition) : 0;
        int full = Math.Min(definition.MagazineSize, (int)Math.Floor(stock / definition.AmmunitionPerShot + 1e-6));
        if (rack.Ready >= full || _steering.Contains(carrier) || entities.IsAlive(weapon.Target) && rack.Ready > 0 ||
            entities.TryGetComponent(carrier, out WeaponSetupState setup) && setup.Status != WeaponSetupStatus.Ready) return rack with { Loading = false };
        if (!rack.Loading) return rack with { Loading = true, LoadingSince = context.Tick };
        if (context.Tick.Value < rack.LoadingSince.Value + (ulong)LoadTicks(entities, carrier, ticks)) return rack;
        entities.SetComponent(carrier, weapon with { MagazineShotsRemaining = rack.Ready + 1 });
        return rack with { Ready = rack.Ready + 1, Loading = false };
    }

    private MissileRack Leave(SimulationContext context, EntityId carrier, MissileRack rack, in WeaponState weapon)
    {
        EntityRegistry entities = context.Entities;
        if (TacticalCommandUtilities.TryGetMovementIntent(context, carrier, out MovementOrder move))
        {
            // The player moved it, or it is on its way.
            if (!rack.Moves || move.WorldTarget != rack.Place) return rack with { Moves = false, Fired = 0, Hit = false };
            return rack;
        }
        if (rack.Moves) rack = rack with { Moves = false };
        if (rack.Fired == 0 || _steering.Contains(carrier) || context.Tick.Value < rack.TriedAt.Value + RetryTicks) return rack;
        AdvanceBehaviour behaviour = CoverAdvanceSystem.BehaviourOf(entities, carrier);
        bool hasOrder = entities.TryGetComponent(carrier, out CombatOrderState order);
        if (behaviour == AdvanceBehaviour.Fast || hasOrder && order.Kind == CombatOrderKind.HoldPosition || entities.HasComponent<ProtectOrder>(carrier) ||
            entities.HasComponent<QueuedUnitOrders>(carrier) || entities.HasComponent<ResupplyOrder>(carrier)) return rack;
        bool quiet = !entities.IsAlive(weapon.Target) && context.Tick.Value >= rack.FiredAt.Value + QuietTicks;
        if (behaviour != AdvanceBehaviour.Careful && rack.Ready > 0 && !rack.Hit && !quiet) return rack;
        rack = rack with { TriedAt = context.Tick };
        if (!TryFindPlace(entities, carrier, rack.Threat, out Vector3 place)) return rack;
        PlayerId owner = entities.GetComponent<ControllableEntity>(carrier).Owner;
        if (hasOrder)
        {
            TacticalCommandUtilities.ClearCombatGroupMembership(context, carrier);
            TacticalCommandUtilities.RemoveIfPresent<TacticalCombatState>(context, carrier);
            TacticalCommandUtilities.RemoveIfPresent<CombatOrderState>(context, carrier);
        }
        VehicleDockingService.Put(entities, carrier, new MovementOrder(owner, place, context.Tick, context.Tick, MovementOrderKind.LocalApproach));
        return rack with { Moves = true, Place = place, Fired = 0, Hit = false };
    }

    /// <summary>The nearest place that no known enemy sees, and else one that is simply farther away.</summary>
    internal bool TryFindPlace(EntityRegistry entities, EntityId carrier, Vector3 threat, out Vector3 place)
    {
        Vector3 position = entities.GetComponent<WorldTransform>(carrier).Position;
        Vector2 at = Flat(position), away = at - Flat(threat);
        away = away.LengthSquared() > 1 ? Vector2.Normalize(away) : -Vector2.UnitY;
        (Vector3 Position, float Reach)[] enemies = [.. intelligence.CaptureContacts(entities.GetComponent<Combatant>(carrier).Faction)
            .Where(contact => !contact.IsAir && contact.LastSeenTick.Value + KnownTicks >= intelligence.CurrentTick.Value && Vector2.Distance(Flat(contact.LastKnownPosition), at) < FarthestThreatMeters)
            .Select(contact => (contact.LastKnownPosition, contact.IsIdentified ? _reach.GetValueOrDefault(contact.IdentityKey) : UnknownEnemyMeters))];
        foreach (float length in Lengths)
            foreach (float turn in Turns)
                if (IsFree(entities, carrier, position, away, turn, length, out place) && IsHidden(place, enemies)) return true;
        foreach (float length in ShortLengths)
            foreach (float turn in Turns)
                if (IsFree(entities, carrier, position, away, turn, length, out place)) return true;
        place = default;
        return false;
    }

    private bool IsHidden(Vector3 place, (Vector3 Position, float Reach)[] enemies)
    {
        foreach ((Vector3 enemy, float reach) in enemies)
            if (Vector2.Distance(Flat(enemy), Flat(place)) <= reach && sight.HasLineOfFire(enemy, place)) return false;
        return true;
    }

    private bool IsFree(EntityRegistry entities, EntityId carrier, Vector3 position, Vector2 away, float degrees, float length, out Vector3 end)
    {
        (float sine, float cosine) = MathF.SinCos(degrees * MathF.PI / 180);
        Vector2 way = new(away.X * cosine - away.Y * sine, away.X * sine + away.Y * cosine), goal = Flat(position) + way * length;
        end = default;
        if (!terrain.TrySampleHeight(goal.X, goal.Y, out float height)) return false;
        end = new(goal.X, height, goal.Y);
        NavigationGrid grid = navigation.World.Grid;
        NavigationCapabilities wheels = entities.GetComponent<NavigationAgent>(carrier).Capabilities;
        if (!grid.IsOpenLine(position, end, vehicle: true)) return false;
        for (float done = StepMeters; done <= length; done += StepMeters)
        {
            Vector2 point = Flat(position) + way * done;
            if (!grid.TryWorldToCell(new(point.X, 0, point.Y), out NavigationCellCoordinate cell) || !grid.IsTraversable(cell, wheels)) return false;
        }
        return true;
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
