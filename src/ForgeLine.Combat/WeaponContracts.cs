using ForgeLine.Core;
using ForgeLine.Simulation;

namespace ForgeLine.Combat;

public readonly record struct WeaponId(uint Value) : IComparable<WeaponId>
{
    public static WeaponId None => default;

    public bool IsSpecified => Value != 0;

    public int CompareTo(WeaponId other) => Value.CompareTo(other.Value);

    public static bool operator <(WeaponId left, WeaponId right) =>
        left.Value < right.Value;

    public static bool operator <=(WeaponId left, WeaponId right) =>
        left.Value <= right.Value;

    public static bool operator >(WeaponId left, WeaponId right) =>
        left.Value > right.Value;

    public static bool operator >=(WeaponId left, WeaponId right) =>
        left.Value >= right.Value;

    public override string ToString() =>
        Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public enum WeaponDeliveryModel : byte
{
    Hitscan = 0,
    PhysicalProjectile = 1,
    /// <summary>A projectile that its shooter steers until it hits.</summary>
    GuidedMissile = 2,
    /// <summary>Starts a drone that flies to the target by itself. The drone is a unit and can be shot down.</summary>
    AttackDrone = 3,
    /// <summary>A missile that finds its target in the air by itself. The shooter has to hold the target in its seeker first.</summary>
    SeekingMissile = 4
}

public sealed class WeaponDefinition
{
    public WeaponDefinition(
        WeaponId id,
        float rangeMeters,
        int fireIntervalTicks,
        double ammunitionPerShot,
        DamagePayload damage,
        WeaponDeliveryModel deliveryModel,
        int magazineSize = 1,
        int reloadTicks = 0,
        float projectileSpeedMetersPerSecond = 0.0f,
        float projectileRadiusMeters = 0.0f,
        int projectileLifetimeTicks = 0,
        WeaponEffectiveness? effectiveness = null,
        WeaponSuppression? suppression = null,
        float minimumRangeMeters = 0.0f)
    {
        if (!id.IsSpecified)
        {
            throw new ArgumentException(
                "Weapon definitions require a stable identifier.",
                nameof(id));
        }

        if (!float.IsFinite(rangeMeters) || rangeMeters <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(rangeMeters));
        }

        if (!float.IsFinite(minimumRangeMeters) || minimumRangeMeters < 0.0f || minimumRangeMeters >= rangeMeters)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumRangeMeters));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(fireIntervalTicks, 1);

        if (!double.IsFinite(ammunitionPerShot) ||
            ammunitionPerShot <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ammunitionPerShot));
        }

        if (!Enum.IsDefined(deliveryModel))
        {
            throw new ArgumentOutOfRangeException(nameof(deliveryModel));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(magazineSize, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(reloadTicks);

        if (deliveryModel != WeaponDeliveryModel.Hitscan)
        {
            if (!float.IsFinite(projectileSpeedMetersPerSecond) ||
                projectileSpeedMetersPerSecond <= 0.0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(projectileSpeedMetersPerSecond));
            }

            if (!float.IsFinite(projectileRadiusMeters) ||
                projectileRadiusMeters <= 0.0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(projectileRadiusMeters));
            }

            ArgumentOutOfRangeException.ThrowIfLessThan(
                projectileLifetimeTicks,
                1);
        }

        Id = id;
        RangeMeters = rangeMeters;
        MinimumRangeMeters = minimumRangeMeters;
        FireIntervalTicks = fireIntervalTicks;
        AmmunitionPerShot = ammunitionPerShot;
        Damage = damage;
        DeliveryModel = deliveryModel;
        MagazineSize = magazineSize;
        ReloadTicks = reloadTicks;
        ProjectileSpeedMetersPerSecond = projectileSpeedMetersPerSecond;
        ProjectileRadiusMeters = projectileRadiusMeters;
        ProjectileLifetimeTicks = projectileLifetimeTicks;
        Effectiveness = effectiveness ?? WeaponEffectiveness.GeneralPurpose;
        Suppression = suppression;
    }

    public WeaponId Id { get; }

    public float RangeMeters { get; }

    /// <summary>Closer targets cannot be hit.</summary>
    public float MinimumRangeMeters { get; }

    public int FireIntervalTicks { get; }

    public double AmmunitionPerShot { get; }

    public DamagePayload Damage { get; }

    public WeaponDeliveryModel DeliveryModel { get; }

    public int MagazineSize { get; }

    public int ReloadTicks { get; }

    public float ProjectileSpeedMetersPerSecond { get; }

    public float ProjectileRadiusMeters { get; }

    public int ProjectileLifetimeTicks { get; }

    public WeaponEffectiveness Effectiveness { get; }

    /// <summary>Without it, the weapon suppresses only through the damage it does.</summary>
    public WeaponSuppression? Suppression { get; }

    /// <summary>
    /// How well bullets hit something in flight. Without it they never miss, as on the ground. Left out of the
    /// content identity while no weapon has it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AirAccuracy? AirAccuracy { get; init; }

    /// <summary>Shells burst next to targets in flight. Left out of the content identity while no weapon does it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AirBurst? AirBurst { get; init; }

    /// <summary>Shells also hurt enemies on the ground next to what they hit. Left out of the content identity while no weapon does it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AirBurst? GroundBurst { get; init; }

    /// <summary>Range against everything on the ground when it is shorter than the range in the air.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public float? GroundRangeMeters { get; init; }

    /// <summary>How fast the gun turns towards its target. Without it the weapon fires in every direction at once.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public float? TraverseRadiansPerSecond { get; init; }

    /// <summary>
    /// Whom the weapon is for, the most valuable group first. Everybody else comes after them. Left out of the content
    /// identity while no weapon has it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<UnitRole>? PreferredTargets { get; init; }

    /// <summary>
    /// The magazine is a rack that is loaded one round after the other, each in this time, while the rest stays ready to fire.
    /// Without it the whole magazine is changed when it is empty.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? RoundReloadTicks { get; init; }

    /// <summary>An aircraft fires what it carries and gets new rounds only on the ground.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool LoadedOnGround { get; init; }

    /// <summary>The weapon is fixed to the aircraft and only fires ahead.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool FiresAhead { get; init; }

    /// <summary>How far away enemies hear where a single shot came from. Without it nobody takes notice of it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public float? HeardMeters { get; init; }

    /// <summary>Only for <see cref="WeaponDeliveryModel.SeekingMissile"/>. Left out of the content identity while no weapon has it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MissileSeeker? Seeker { get; init; }

    /// <summary>Launchers of one side take different targets and do not send more missiles than a target needs. Left out of the content identity while no weapon does it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SharesTargets { get; init; }

    /// <summary>A gun that is made for the air leaves targets on the ground as soon as something flies in range.</summary>
    public bool Prefers(TargetClass target) => AirBurst is not null && TargetClassRules.IsAir(target);

    /// <summary>A drone flies over everything that stops a shot.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsLineOfFire => DeliveryModel != WeaponDeliveryModel.AttackDrone;

    public float RangeAgainst(TargetClass? target) =>
        GroundRangeMeters is { } ground && !(target is { } known && TargetClassRules.IsAir(known)) ? ground : RangeMeters;
}

public sealed class WeaponCatalog
{
    private readonly Dictionary<WeaponId, WeaponDefinition> _definitions =
        new();

    public int Count => _definitions.Count;

    public IEnumerable<WeaponDefinition> Definitions =>
        _definitions.OrderBy(static pair => pair.Key.Value).Select(static pair => pair.Value);

    public void Add(WeaponDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _definitions.Add(definition.Id, definition);
    }

    public bool TryGet(
        WeaponId id,
        out WeaponDefinition? definition) =>
        _definitions.TryGetValue(id, out definition);

    public WeaponDefinition GetRequired(WeaponId id)
    {
        if (_definitions.TryGetValue(id, out WeaponDefinition? definition))
        {
            return definition;
        }

        throw new KeyNotFoundException(
            $"Unknown weapon definition '{id}'.");
    }
}

public readonly record struct WeaponState
{
    public WeaponState(
        WeaponId weaponId,
        EntityId target,
        bool fireEnabled = true)
    {
        if (!weaponId.IsSpecified)
        {
            throw new ArgumentException(
                "Weapon state requires a stable weapon identifier.",
                nameof(weaponId));
        }

        WeaponId = weaponId;
        Target = target;
        FireEnabled = fireEnabled;
        NextFireTick = SimulationTick.Zero;
        ReloadUntilTick = SimulationTick.Zero;
        MagazineShotsRemaining = 0;
        MagazineInitialized = false;
    }

    public WeaponId WeaponId { get; init; }

    public EntityId Target { get; init; }

    public bool FireEnabled { get; init; }

    public SimulationTick NextFireTick { get; init; }

    public SimulationTick ReloadUntilTick { get; init; }

    public int MagazineShotsRemaining { get; init; }

    public bool MagazineInitialized { get; init; }

    public bool CanAttemptFire(SimulationTick tick) =>
        Target.IsValid &&
        IsReady(tick);

    public bool IsReady(SimulationTick tick) =>
        FireEnabled &&
        tick >= NextFireTick &&
        tick >= ReloadUntilTick;
}

public readonly record struct Combatant
{
    public Combatant(FactionId faction)
    {
        if (!faction.IsSpecified)
        {
            throw new ArgumentException(
                "Combatants require a valid faction.",
                nameof(faction));
        }

        Faction = faction;
    }

    public FactionId Faction { get; }
}
