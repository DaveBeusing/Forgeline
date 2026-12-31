using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>A unit that breaks the radio links of drones around it. It works only while it stands.</summary>
/// <param name="SwitchTicks">How long the mast needs after the vehicle has stopped or the player has switched it on.</param>
/// <param name="LocatedFromMeters">From how far away the other side notices where the signal comes from.</param>
/// <param name="FuelPerSecond">What the generator burns while it works.</param>
public sealed record JammerSetup(float RadiusMeters, int SwitchTicks, float LocatedFromMeters, double FuelPerSecond)
{
    public bool IsValid => float.IsFinite(RadiusMeters) && RadiusMeters > 0 && SwitchTicks > 0 && float.IsFinite(LocatedFromMeters) &&
        LocatedFromMeters >= RadiusMeters && double.IsFinite(FuelPerSecond) && FuelPerSecond >= 0;
}

public enum JammerStatus : byte
{
    Off = 0,

    /// <summary>Switched on, but the vehicle drives.</summary>
    Moving = 1,

    /// <summary>The mast goes up.</summary>
    Starting = 2,
    Active = 3,
    NoFuel = 4
}

/// <param name="Wanted">What the player has chosen. It stays while the vehicle drives.</param>
/// <param name="ReadyAt">When it works. Only meaningful while it starts.</param>
public readonly record struct Jammer(JammerSetup Setup, bool Wanted, JammerStatus Status, SimulationTick ReadyAt)
{
    /// <summary>The other side knows the place of the signal only within a square of this size.</summary>
    public const float LocatedCellMeters = 40.0f;

    /// <summary>Of ten guided missiles that fly through the signal, about this many lose their way.</summary>
    public const float MissileLossChance = 0.45f;

    public bool IsActive => Status == JammerStatus.Active;

    /// <summary>The result depends only on the missile and its target, so replays match and the missile is asked only once.</summary>
    internal static bool Deflects(EntityId missile, EntityId target)
    {
        uint hash = unchecked((uint)missile.Index * 2654435761u ^ (uint)missile.Generation * 40503u ^ (uint)target.Index * 2246822519u);
        hash = unchecked((hash ^ hash >> 15) * 2246822519u);
        return (hash >> 8) / (float)(1 << 24) < MissileLossChance;
    }
}

/// <summary>Belongs to drones, their teams and guided missiles while a jammer reaches them. It does not matter whose, and more than one changes nothing.</summary>
public readonly record struct Jammed;

/// <summary>Switches jammers and marks everything whose link they break.</summary>
/// <remarks>It runs before the drones and the weapons, which then only look at the mark.</remarks>
public sealed class JammingSystem(InventoryStore inventories) : ISimulationSystem
{
    private readonly InventoryStore _inventories = inventories ?? throw new ArgumentNullException(nameof(inventories));
    private readonly List<EntityId> _units = [];
    private readonly List<(Vector2 Place, float Radius)> _fields = [];

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<Jammer>() + entities.GetComponentCount<Jammed>() == 0) return;
        _fields.Clear();
        Collect<Jammer>(entities);
        foreach (EntityId unit in _units) Switch(context, unit, entities.GetComponent<Jammer>(unit));
        Mark<DroneLink>(entities);
        Mark<StrikeDrone>(entities);
        Mark<DroneLauncher>(entities);
        Mark<StrikeLauncher>(entities);
        Mark<GuidedMissile>(entities);
    }

    private void Switch(SimulationContext context, EntityId unit, Jammer jammer)
    {
        EntityRegistry entities = context.Entities;
        Jammer before = jammer;
        bool gone = entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted || !entities.HasComponent<WorldTransform>(unit);
        if (gone || !jammer.Wanted) jammer = jammer with { Status = JammerStatus.Off };
        else if (ReconnaissanceSystem.IsMoving(entities, unit)) jammer = jammer with { Status = JammerStatus.Moving };
        else if (!Burn(context, unit, jammer.IsActive ? jammer.Setup.FuelPerSecond : 0)) jammer = jammer with { Status = JammerStatus.NoFuel };
        else if (jammer.Status is not (JammerStatus.Starting or JammerStatus.Active))
            jammer = jammer with { Status = JammerStatus.Starting, ReadyAt = new(context.Tick.Value + (ulong)jammer.Setup.SwitchTicks) };
        else if (jammer.Status == JammerStatus.Starting && context.Tick >= jammer.ReadyAt) jammer = jammer with { Status = JammerStatus.Active };
        if (jammer != before) entities.SetComponent(unit, jammer);
        if (!jammer.IsActive) return;
        Vector3 place = entities.GetComponent<WorldTransform>(unit).Position;
        _fields.Add((new(place.X, place.Z), jammer.Setup.RadiusMeters));
    }

    // Without fuel the generator stops. A unit without a tank needs none.
    private bool Burn(SimulationContext context, EntityId unit, double perSecond)
    {
        if (!context.Entities.TryGetComponent(unit, out UnitFuelState fuel) || !_inventories.Contains(fuel.InventoryId)) return true;
        double available = _inventories.GetAvailableQuantity(fuel.InventoryId, ResourceIds.Fuel);
        double burned = Math.Min(available, perSecond * context.TickDuration.TotalSeconds);
        if (burned > 0) _inventories.Remove(fuel.InventoryId, ResourceIds.Fuel, burned);
        return available - burned > 0;
    }

    private void Mark<T>(EntityRegistry entities) where T : struct
    {
        Collect<T>(entities);
        foreach (EntityId unit in _units)
        {
            bool reached = DroneRules.TryPlaceOf(entities, unit, out Vector3 place) && Reaches(new(place.X, place.Z));
            if (reached == entities.HasComponent<Jammed>(unit)) continue;
            if (reached) entities.AddComponent(unit, default(Jammed));
            else entities.RemoveComponent<Jammed>(unit);
        }
    }

    private bool Reaches(Vector2 place)
    {
        foreach ((Vector2 middle, float radius) in _fields)
            if (Vector2.DistanceSquared(middle, place) <= radius * radius) return true;
        return false;
    }

    private void Collect<T>(EntityRegistry entities) where T : struct
    {
        _units.Clear();
        foreach (EntityId unit in entities.Query<T>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
    }
}

/// <summary>Switches the jammers and the radars of launchers among the units on or off. Their orders continue.</summary>
public sealed class SwitchJammerCommand : ISimulationCommand
{
    private readonly EntityId[] _units;

    public SwitchJammerCommand(PlayerId issuer, ReadOnlySpan<EntityId> units, bool on, SimulationTick submittedAtTick)
    {
        TacticalCommandUtilities.ValidateIssuerAndUnits(issuer, units);
        (Issuer, On, SubmittedAtTick, _units) = (issuer, on, submittedAtTick, units.ToArray());
    }

    public PlayerId Issuer { get; }

    public ReadOnlySpan<EntityId> Units => _units;

    public bool On { get; }

    public SimulationTick SubmittedAtTick { get; }

    public SimulationTick ExecutedAtTick { get; private set; } = SimulationTick.Zero;

    public int AcceptedTargetCount { get; private set; }

    public int RejectedTargetCount { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ExecutedAtTick = context.Tick;
        AcceptedTargetCount = RejectedTargetCount = 0;
        foreach (EntityId unit in _units)
        {
            if (!context.Entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != Issuer ||
                !control.IsControllable)
            {
                RejectedTargetCount++;
                continue;
            }

            if (context.Entities.TryGetComponent(unit, out Jammer jammer)) context.Entities.SetComponent(unit, jammer with { Wanted = On });
            else if (context.Entities.TryGetComponent(unit, out LauncherRadar radar)) context.Entities.SetComponent(unit, radar with { On = On });
            else
            {
                RejectedTargetCount++;
                continue;
            }

            AcceptedTargetCount++;
        }
    }
}
