using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public readonly record struct VegetationRenderSettings
{
    public VegetationRenderSettings() { }
    public float Density { get; init; } = 1;
    public float MaximumDistanceMeters { get; init; } = WholeMapMeters;
    internal const float WholeMapMeters = 4000;

    public void Validate()
    {
        if (!float.IsFinite(Density) || Density is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(Density));
        if (!float.IsFinite(MaximumDistanceMeters) || MaximumDistanceMeters is < 100 or > WholeMapMeters)
            throw new ArgumentOutOfRangeException(nameof(MaximumDistanceMeters));
    }

    internal bool Includes(in RenderInstance instance, Vector3 cameraPosition)
    {
        if (instance.WorldFeature.Kind != WorldPresentationKind.Vegetation) return true;
        if (Vector3.DistanceSquared(instance.Transform.Position, cameraPosition) > MaximumDistanceMeters * MaximumDistanceMeters) return false;
        if (Density == 1) return true;
        if (Density == 0) return false;
        if (instance.Decoration.IsSpecified)
        {
            return Rank(instance.Decoration.StableId) < Density;
        }
        return Rank(instance) < Density;
    }

    /// <summary>Stable position of one scattered item in [0, 1), independent of camera and order.</summary>
    internal static double Rank(ulong stableId)
    {
        ulong hash64 = unchecked(stableId + 0x9e3779b97f4a7c15UL);
        hash64 = unchecked((hash64 ^ (hash64 >> 30)) * 0xbf58476d1ce4e5b9UL);
        hash64 = unchecked((hash64 ^ (hash64 >> 27)) * 0x94d049bb133111ebUL);
        hash64 ^= hash64 >> 31;
        return (hash64 >> 11) * (1.0 / 9007199254740992.0);
    }

    /// <summary>Size of an item while the overview fades scenery; everything else keeps its size.</summary>
    internal static float OverviewScale(in RenderInstance instance, float share)
    {
        if (share >= 1) return 1;
        if (instance.Decoration.IsLandmark) return 1;
        if (instance.Decoration.IsSpecified) return RtsOverviewDetail.SceneryScale(share, Rank(instance.Decoration.StableId));
        return instance.WorldFeature.Kind == WorldPresentationKind.Vegetation
            ? RtsOverviewDetail.SceneryScale(share, Rank(instance)) : 1;
    }

    internal static double Rank(in RenderInstance instance)
    {
        uint identity = unchecked(instance.Entity.Index * 0x85ebca6bu ^ instance.DebugIdentity * 0xc2b2ae35u ^ (uint)instance.WorldFeature.Visual);
        uint hash = unchecked(identity * 0x9e3779b9u);
        hash ^= hash >> 16;
        return hash / 4294967296.0;
    }
}
