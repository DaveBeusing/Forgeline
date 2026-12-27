using System.Runtime.CompilerServices;
using ForgeLine.Core;

namespace ForgeLine.Presentation;

/// <summary>
/// What a snapshot stores for every instance: 64 bytes. What rarely changes lives in shared feature objects, what
/// changes while something moves or aims in a small object of its own. Neither is changed after publication, so
/// ticks share them. <see cref="RenderInstance"/> is the same content as one flat value.
/// </summary>
internal readonly struct InstanceCore(EntityId entity, in RenderTransform transform, InstanceFeatures features, InstanceMotion? motion)
{
    public readonly EntityId Entity = entity;
    public readonly RenderTransform Transform = transform;
    public readonly InstanceFeatures Features = features;
    public readonly InstanceMotion? Motion = motion;

    public RenderMeshHandle Mesh => Features.Mesh;
    public RenderMaterialHandle Material => Features.Material;
    public RenderVisibilityMask Visibility => Features.Visibility;
    public SelectablePresentationMetadata Selectable => Features.Selectable;
    public InfrastructureFeaturePresentationMetadata InfrastructureFeature => Features.Infrastructure;
    public WorldFeaturePresentationMetadata WorldFeature => Features.Details?.World ?? default;
    public VfxFeaturePresentationMetadata VfxFeature => Features.Details?.Vfx ?? default;
    public DecalFeaturePresentationMetadata DecalFeature => Features.Details?.Decal ?? default;
    public ConveyorFeaturePresentationMetadata ConveyorFeature => Features.Details?.Conveyor ?? default;
    public DecorationRenderMetadata Decoration => Features.Details?.Decoration ?? default;
    public UnitFeaturePresentationMetadata UnitFeature =>
        Motion is null ? Features.Unit : Features.Unit with { AimYawRadians = Motion.UnitAim };
    public BuildingFeaturePresentationMetadata BuildingFeature =>
        Motion is null ? Features.Building : Features.Building with { AimYawRadians = Motion.BuildingAim };

    /// <summary>Reuses the objects of the previous core wherever their content is the same.</summary>
    internal static InstanceCore Create(InstanceDraft instance, in InstanceCore previous, double clockSeconds)
    {
        InstanceFeatures? features = previous.Features;
        if (features is null || !features.Matches(instance)) features = new(instance);
        InstanceMotion? motion = null;
        if (InstanceMotion.IsNeeded(instance))
        {
            motion = previous.Motion;
            if (motion is null || !motion.Matches(instance, clockSeconds)) motion = new(instance, clockSeconds);
        }
        return new(instance.Entity, instance.Transform, features, motion);
    }

    internal RenderInstance ToInstance(double clockSeconds)
    {
        InstanceDetails? details = Features.Details;
        return new(Entity, Transform, Features.Mesh, Features.Material, Features.Visibility, Features.DebugIdentity,
            Features.Selectable, details?.World ?? default, UnitFeature, BuildingFeature, Features.Infrastructure,
            details?.Vfx ?? default, Motion?.PoseAt(clockSeconds) ?? default, details?.Decal ?? default,
            details?.Conveyor ?? default, details?.Field)
        { Decoration = details?.Decoration ?? default };
    }

    /// <summary>Same place, bit for bit. A place that is not a number is equal to itself here.</summary>
    internal bool SameTransform(in InstanceCore other) =>
        Unsafe.As<RenderTransform, TransformBits>(ref Unsafe.AsRef(in Transform)).Equals(
            Unsafe.As<RenderTransform, TransformBits>(ref Unsafe.AsRef(in other.Transform)));

    private readonly record struct TransformBits(ulong A, ulong B, ulong C, ulong D, ulong E);
}

/// <summary>
/// The content of the instance that is being built. One object is filled again and again: a large value with
/// references would be copied with bookkeeping for the garbage collector on every hand-over.
/// </summary>
internal sealed class InstanceDraft
{
    internal EntityId Entity;
    internal RenderTransform Transform;
    internal RenderMeshHandle Mesh;
    internal RenderMaterialHandle Material;
    internal RenderVisibilityMask Visibility;
    internal uint DebugIdentity;
    internal SelectablePresentationMetadata Selectable;
    internal UnitFeaturePresentationMetadata UnitFeature;
    internal BuildingFeaturePresentationMetadata BuildingFeature;
    internal InfrastructureFeaturePresentationMetadata InfrastructureFeature;
    internal MechanicalPose MechanicalPose;
    // Few instances have one of these. They are only looked at when one of them was set.
    internal bool HasDetails;
    internal WorldFeaturePresentationMetadata WorldFeature;
    internal VfxFeaturePresentationMetadata VfxFeature;
    internal DecalFeaturePresentationMetadata DecalFeature;
    internal ConveyorFeaturePresentationMetadata ConveyorFeature;
    internal DecorationRenderMetadata Decoration;
    internal ResourceDepositField? ResourceField;

    internal void Set(in RenderInstance instance)
    {
        Entity = instance.Entity;
        Transform = instance.Transform;
        Mesh = instance.Mesh;
        Material = instance.Material;
        Visibility = instance.Visibility;
        DebugIdentity = instance.DebugIdentity;
        Selectable = instance.Selectable;
        UnitFeature = instance.UnitFeature;
        BuildingFeature = instance.BuildingFeature;
        InfrastructureFeature = instance.InfrastructureFeature;
        MechanicalPose = instance.MechanicalPose;
        WorldFeature = instance.WorldFeature;
        VfxFeature = instance.VfxFeature;
        DecalFeature = instance.DecalFeature;
        ConveyorFeature = instance.ConveyorFeature;
        Decoration = instance.Decoration;
        ResourceField = instance.ResourceField;
        HasDetails = WorldFeature != default || VfxFeature != default || ConveyorFeature != default ||
            DecalFeature != default || Decoration != default || ResourceField is not null;
    }

    internal void ClearDetails()
    {
        if (!HasDetails) return;
        HasDetails = false;
        WorldFeature = default;
        VfxFeature = default;
        DecalFeature = default;
        ConveyorFeature = default;
        Decoration = default;
        ResourceField = null;
    }
}

internal sealed class InstanceFeatures
{
    internal readonly RenderMeshHandle Mesh;
    internal readonly RenderMaterialHandle Material;
    internal readonly RenderVisibilityMask Visibility;
    internal readonly uint DebugIdentity;
    internal readonly SelectablePresentationMetadata Selectable;
    internal readonly UnitFeaturePresentationMetadata Unit;
    internal readonly BuildingFeaturePresentationMetadata Building;
    internal readonly InfrastructureFeaturePresentationMetadata Infrastructure;
    internal readonly InstanceDetails? Details;

    internal InstanceFeatures(InstanceDraft instance)
    {
        Mesh = instance.Mesh;
        Material = instance.Material;
        Visibility = instance.Visibility;
        DebugIdentity = instance.DebugIdentity;
        Selectable = instance.Selectable;
        Unit = instance.UnitFeature with { AimYawRadians = 0 };
        Building = instance.BuildingFeature with { AimYawRadians = 0 };
        Infrastructure = instance.InfrastructureFeature;
        Details = instance.HasDetails ? new(instance) : null;
    }

    internal bool Matches(InstanceDraft instance) =>
        DebugIdentity == instance.DebugIdentity && Mesh == instance.Mesh && Material == instance.Material &&
        Visibility == instance.Visibility && Selectable == instance.Selectable &&
        Unit.Unit == instance.UnitFeature.Unit && Unit.DamageState == instance.UnitFeature.DamageState &&
        Building == instance.BuildingFeature with { AimYawRadians = 0 } &&
        Infrastructure == instance.InfrastructureFeature &&
        (Details is null ? !instance.HasDetails : instance.HasDetails && Details.Matches(instance));
}

/// <summary>Features that only a few kinds of instances have.</summary>
internal sealed class InstanceDetails(InstanceDraft instance)
{
    internal readonly WorldFeaturePresentationMetadata World = instance.WorldFeature;
    internal readonly VfxFeaturePresentationMetadata Vfx = instance.VfxFeature;
    internal readonly DecalFeaturePresentationMetadata Decal = instance.DecalFeature;
    internal readonly ConveyorFeaturePresentationMetadata Conveyor = instance.ConveyorFeature;
    internal readonly DecorationRenderMetadata Decoration = instance.Decoration;
    internal readonly ResourceDepositField? Field = instance.ResourceField;

    internal bool Matches(InstanceDraft instance) =>
        World == instance.WorldFeature && Vfx == instance.VfxFeature && Decal == instance.DecalFeature &&
        Conveyor == instance.ConveyorFeature && Decoration == instance.Decoration &&
        ReferenceEquals(Field, instance.ResourceField);
}

/// <summary>Aim and pose. A pose that only follows the clock of its snapshot is stored without the time, so it can be shared.</summary>
internal sealed class InstanceMotion
{
    internal readonly float UnitAim, BuildingAim;
    private readonly MechanicalPose _pose;
    private readonly bool _followsClock;

    internal InstanceMotion(InstanceDraft instance, double clockSeconds)
    {
        UnitAim = instance.UnitFeature.AimYawRadians;
        BuildingAim = instance.BuildingFeature.AimYawRadians;
        _followsClock = FollowsClock(instance, clockSeconds);
        _pose = _followsClock ? instance.MechanicalPose with { Seconds = 0 } : instance.MechanicalPose;
    }

    internal static bool IsNeeded(InstanceDraft instance) => instance.MechanicalPose.IsSpecified || instance.MechanicalPose != default ||
        instance.UnitFeature.AimYawRadians != 0 || instance.BuildingFeature.AimYawRadians != 0;

    internal bool Matches(InstanceDraft instance, double clockSeconds) =>
        UnitAim.Equals(instance.UnitFeature.AimYawRadians) && BuildingAim.Equals(instance.BuildingFeature.AimYawRadians) &&
        _followsClock == FollowsClock(instance, clockSeconds) &&
        _pose == (_followsClock ? instance.MechanicalPose with { Seconds = 0 } : instance.MechanicalPose);

    /// <summary>The figures of a squad are posed one by one and reach farther than their unposed mesh.</summary>
    internal bool IsInfantry => _pose.Infantry.IsSpecified;
    internal bool IsDying => _pose.Infantry is { IsSpecified: true, Action: InfantryAction.Death };
    internal bool KeepsLow => SkinPresentationBounds.KeepsLow(_pose.Infantry);

    internal MechanicalPose PoseAt(double clockSeconds) => _followsClock ? _pose with { Seconds = clockSeconds } : _pose;

    private static bool FollowsClock(InstanceDraft instance, double clockSeconds) =>
        instance.MechanicalPose.IsSpecified && instance.MechanicalPose.Seconds.Equals(clockSeconds);
}
