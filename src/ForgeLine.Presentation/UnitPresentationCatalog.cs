using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public enum UnitPresentationDamageState : byte
{
    Intact = 0,
    Damaged = 1,
    Critical = 2,
    Wreck = 3
}

public enum UnitAssetLod : byte
{
    Lod0 = 0,
    Lod1 = 1,
    Lod2 = 2
}

public enum CrewWeapon : byte
{
    None = 0,
    MachineGun = 1,
    GuidedMissile = 2,
    Mortar = 3,
    AttackDrones = 4,
    /// <summary>A tube on the shoulder that points at the sky.</summary>
    SeekingMissile = 5
}

/// <summary>Everything that the picture, the sound and the interface need to know about one kind of unit.</summary>
public sealed record UnitPresentationDefinition(
    UnitId Unit,
    string MeshAssetId,
    string Lod1AssetId,
    string Lod2AssetId,
    string MaterialAssetId,
    string CollisionAssetId,
    string StrategicSymbolAssetId,
    Vector4 FallbackTint,
    string? TurretMeshAssetId,
    Vector3 TurretPivot,
    float Lod1DistanceMeters,
    float Lod2DistanceMeters,
    IReadOnlyList<string> RequiredSockets)
{
    /// <summary>The icon of its role in lists, on the map and above the unit.</summary>
    public required RtsUiIcon Icon { get; init; }

    /// <summary>The sign of the type on the map. Without it the unit carries the sign of its branch.</summary>
    public RtsUiIcon? Symbol { get; init; }

    /// <summary>At most six letters for narrow places.</summary>
    public required string ShortName { get; init; }

    /// <summary>The place in the bar that counts the selected units.</summary>
    public required UnitGroup Group { get; init; }

    /// <summary>How much larger than its body the unit is for clicks and markers.</summary>
    public required Vector3 ReadabilityScale { get; init; }

    /// <summary>The sounds of the engine, or nothing for soldiers.</summary>
    public WorldAudioCue IdleSound { get; init; }

    public WorldAudioCue MoveSound { get; init; }

    /// <summary>Leaves the marks of tracks and not of tires.</summary>
    public bool IsTracked { get; init; }

    /// <summary>The weapon that a crew on foot carries together.</summary>
    public CrewWeapon CrewWeapon { get; init; }

    /// <summary>How far the gun can rise, in radians.</summary>
    public float HighestGunRadians { get; init; } = 0.55f;

    /// <summary>Where the second gun fires from, measured in metres from the pivot of the turret.</summary>
    public Vector3 SecondMuzzle { get; init; }

    /// <summary>How heavy the vehicle looks, or nothing for soldiers.</summary>
    internal Vehicles.VehicleTraits? Vehicle { get; init; }

    /// <summary>How it hangs in the air, or nothing for everything that has no rotor.</summary>
    internal Vehicles.AircraftTraits? Aircraft { get; init; }

    public string DamagedAssetId { get; } = MeshAssetId + ".damaged";

    public string CriticalAssetId { get; } = MeshAssetId + ".critical";

    public string WreckAssetId { get; } = MeshAssetId + ".wreck";

    internal string FarWreckAssetId { get; } = MeshAssetId + ".wreck.lod1";

    /// <summary>
    /// The looks of a wreck. The first one is a burnt-out shell. Vehicles with a turret also stand with open hatches or lose the
    /// turret, tracked ones lose a track. build/Author-VehicleWrecks.py builds them from the parts of the intact vehicle.
    /// </summary>
    public IReadOnlyList<string> WreckAssetIds => _wrecks ??= !HasArticulatedTurret ? [WreckAssetId] : IsTracked
        ? [WreckAssetId, MeshAssetId + ".wreck_open", MeshAssetId + ".wreck_turret", MeshAssetId + ".wreck_track"]
        : [WreckAssetId, MeshAssetId + ".wreck_open", MeshAssetId + ".wreck_turret"];

    private string[]? _wrecks;

    public bool HasArticulatedTurret =>
        !string.IsNullOrWhiteSpace(
            TurretMeshAssetId);

    public string GetMeshAssetId(UnitAssetLod lod) =>
        lod switch
        {
            UnitAssetLod.Lod0 => MeshAssetId,
            UnitAssetLod.Lod1 => Lod1AssetId,
            UnitAssetLod.Lod2 => Lod2AssetId,
            _ => throw new ArgumentOutOfRangeException(nameof(lod))
        };
}

/// <summary>What a wreck goes through after the hit.</summary>
public enum WreckPhase : byte
{
    /// <summary>Stands in flames.</summary>
    Burning = 0,
    /// <summary>Black and smoking.</summary>
    Smouldering = 1,
    /// <summary>Rusty, without smoke.</summary>
    Cold = 2
}

public readonly record struct UnitFeaturePresentationMetadata(
    UnitId Unit,
    UnitPresentationDamageState DamageState,
    float AimYawRadians = 0.0f)
{
    public static UnitFeaturePresentationMetadata None => default;

    /// <summary>In the air right now. A unit that has landed or fallen is not, but one that still falls is.</summary>
    public bool IsAirborne { get; init; }

    /// <summary>Length of the ropes that hang from it, in meters.</summary>
    public float RopeMeters { get; init; }

    /// <summary>From its belly to the load on its rope, in the world. Zero without one.</summary>
    public System.Numerics.Vector3 Sling { get; init; }

    /// <summary>The rope for loads hangs this far below the middle.</summary>
    internal const float SlingMeters = 1.0f;

    public WreckPhase WreckPhase { get; init; }

    /// <summary>A number that chooses one of the looks of a wreck. Zero is the burnt-out shell.</summary>
    public byte WreckShape { get; init; }

    public bool IsSpecified =>
        Unit.IsSpecified;

    public bool IsWreck =>
        DamageState == UnitPresentationDamageState.Wreck;

    /// <summary>Shot down and still on its way to the ground. It keeps its hull and its rotors until it hits.</summary>
    public bool IsFalling =>
        IsWreck && IsAirborne;

    /// <summary>The state of its model. Everything else counts it as a wreck from the moment it is shot down.</summary>
    public UnitPresentationDamageState Look =>
        IsFalling ? UnitPresentationDamageState.Critical : DamageState;
}

public static partial class UnitPresentationCatalog
{
    private static readonly Dictionary<UnitId, UnitPresentationDefinition> Definitions =
        CreateDefinitions();

    public static UnitPresentationDefinition Get(UnitId unit) =>
        Definitions.TryGetValue(
            unit,
            out UnitPresentationDefinition? definition)
            ? definition
            : throw new KeyNotFoundException(
                $"Unit '{unit}' has no presentation definition.");

    public static bool TryGet(
        UnitId unit,
        [NotNullWhen(true)] out UnitPresentationDefinition? definition) =>
        Definitions.TryGetValue(
            unit,
            out definition);

    public static UnitAssetLod SelectLod(
        in UnitFeaturePresentationMetadata feature,
        float distanceMeters)
    {
        if (!feature.IsSpecified ||
            !float.IsFinite(distanceMeters) ||
            distanceMeters < 0.0f)
        {
            return UnitAssetLod.Lod0;
        }

        UnitPresentationDefinition definition =
            Get(feature.Unit);

        if (distanceMeters >= definition.Lod2DistanceMeters)
        {
            return UnitAssetLod.Lod2;
        }

        return distanceMeters >= definition.Lod1DistanceMeters
            ? UnitAssetLod.Lod1
            : UnitAssetLod.Lod0;
    }

    /// <summary>All units that can be drawn, in the order of their IDs.</summary>
    public static IEnumerable<UnitPresentationDefinition> All => Definitions.Values.OrderBy(static item => item.Unit);

    public static Vector3 ResolveReadabilityBoundsScale(
        UnitId unit) =>
        TryGet(unit, out UnitPresentationDefinition? definition) ? definition.ReadabilityScale : Vector3.One;

    public static Vector4 ResolveFallbackTint(
        in UnitFeaturePresentationMetadata feature) =>
        ApplyDamageTint(
            feature,
            Get(feature.Unit).FallbackTint);

    public static string ResolveWreckAssetId(in UnitFeaturePresentationMetadata feature) =>
        Get(feature.Unit).WreckAssetIds is { } looks ? looks[feature.WreckShape % looks.Count] : "";

    /// <summary>The same look at a distance. Only the burnt-out shells of vehicles have a smaller form.</summary>
    public static string ResolveWreckAssetId(in UnitFeaturePresentationMetadata feature, UnitAssetLod lod) =>
        lod == UnitAssetLod.Lod2 && Get(feature.Unit) is { Vehicle: not null } definition && feature.WreckShape % definition.WreckAssetIds.Count == 0
            ? definition.FarWreckAssetId : ResolveWreckAssetId(feature);

    /// <summary>The look of a wreck belongs to the unit that was lost, so it is the same in every picture and after loading.</summary>
    public static byte ShapeOf(in UnitWreckPresentationIdentity wreck)
    {
        // Wrecks that belong to a map or a scene keep the shell.
        if (wreck.DestroyedTick == 0) return 0;
        uint value = (uint)wreck.SourceEntity.Index * 2_654_435_761u ^ (uint)wreck.DestroyedTick * 2_246_822_519u;
        value ^= value >> 15;
        // The shell is the rarest one.
        return (byte)(value % 10 == 0 ? 0 : 1 + value / 10 % 3 + 3 * (value / 30 % 4));
    }

    public static string? ResolveStateAttachmentAssetId(in UnitFeaturePresentationMetadata feature, UnitAssetLod lod) =>
        lod == UnitAssetLod.Lod2 && !UnitRoles.IsInfantry(feature.Unit)
            ? null : ResolveStateAttachmentAssetId(feature);

    public static string? ResolveStateAttachmentAssetId(in UnitFeaturePresentationMetadata feature) =>
        TryGet(feature.Unit, out UnitPresentationDefinition? definition) ? feature.Look switch
        {
            UnitPresentationDamageState.Damaged => definition.DamagedAssetId,
            UnitPresentationDamageState.Critical => definition.CriticalAssetId,
            _ => null
        } : null;

    public static Vector4 ApplyDamageTint(
        in UnitFeaturePresentationMetadata feature,
        Vector4 baseTint) =>
        feature.Look switch
        {
            UnitPresentationDamageState.Intact =>
                baseTint,
            UnitPresentationDamageState.Damaged =>
                Vector4.Min(
                    Vector4.One,
                    baseTint *
                    new Vector4(0.78f, 0.72f, 0.68f, 1.0f)),
            UnitPresentationDamageState.Critical =>
                Vector4.Min(
                    Vector4.One,
                    baseTint *
                    new Vector4(0.52f, 0.44f, 0.40f, 1.0f)),
            UnitPresentationDamageState.Wreck =>
                feature.WreckPhase switch
                {
                    // Nearly black, but light enough to tell turret, hatches and wheels apart. Never lighter than a vehicle that still fights.
                    WreckPhase.Burning => Vector4.Min(new Vector4(0.32f, 0.31f, 0.295f, 1.0f), baseTint * new Vector4(0.5f, 0.42f, 0.38f, 1.0f)),
                    WreckPhase.Smouldering => new Vector4(0.6f, 0.59f, 0.57f, 1.0f),
                    // Rust and pale ash after the fire.
                    _ => new Vector4(1.0f, 0.58f, 0.36f, 1.0f)
                },
            _ =>
                baseTint
        };
}
