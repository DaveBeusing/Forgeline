using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum InfantryAction { Idle, Walk, Run, Aim, Fire, Reload, Hit, Suppression, Death, Cover, Pinned, CrouchFire, CrouchWalk }
/// <summary>How low a squad keeps. Every value has its own silhouette, so that the state is readable without a symbol.</summary>
internal enum InfantryPosture { Standing, Cover, Suppressed, Pinned }
public readonly record struct InfantryAnimationPose(bool IsSpecified, InfantryAction Action, double Phase, bool Loop)
{
    /// <summary>Time in which a squad changes from one action to the next.</summary>
    internal const double BlendSeconds = .25;
    /// <summary>The action that this one replaces, frozen in the phase in which it ended.</summary>
    public InfantryAction From { get; init; }
    public double FromPhase { get; init; }
    public bool FromLoop { get; init; }
    /// <summary>Remaining share of <see cref="From"/>. 0 shows only <see cref="Action"/>.</summary>
    public double FromShare { get; init; }
    public static InfantryAnimationPose Interpolate(InfantryAnimationPose a, InfantryAnimationPose b, float alpha) =>
        a.IsSpecified && b.IsSpecified && a.Action == b.Action && a.Loop == b.Loop && b.Phase >= a.Phase
            ? b with { Phase = Mix(a.Phase, b.Phase, alpha), FromShare = a.FromShare >= b.FromShare ? Mix(a.FromShare, b.FromShare, alpha) : b.FromShare } : b;
    private static double Mix(double a, double b, float alpha) => a + (b - a) * Math.Clamp(float.IsFinite(alpha) ? alpha : 1, 0, 1);
}
internal readonly record struct InfantryActionInput(bool Enabled, bool Wreck, bool FreshDeath, bool Aiming, bool Reloading,
    double ReloadRemainingSeconds, bool Hit, InfantryPosture Posture);
internal static class InfantryAnimationState
{
    internal static InfantryAnimationPose Advance(InfantryAnimationPose previous, InfantryActionInput input,
        double step, double speed, double shotAge)
    {
        InfantryAnimationPose next = Select(previous, input, step, speed, shotAge);
        if (!next.IsSpecified || !previous.IsSpecified || step <= 0) return next;
        if (next.Action == previous.Action)
            return next with { From = previous.From, FromPhase = previous.FromPhase, FromLoop = previous.FromLoop,
                FromShare = Math.Max(0, previous.FromShare - step / InfantryAnimationPose.BlendSeconds) };
        // A shot and a hit must show at once.
        if (next.Action is InfantryAction.Fire or InfantryAction.CrouchFire or InfantryAction.Hit or InfantryAction.Death) return next;
        return next with { From = previous.Action, FromPhase = previous.Phase, FromLoop = previous.Loop,
            FromShare = Math.Max(0, 1 - step / InfantryAnimationPose.BlendSeconds) };
    }

    private static InfantryAnimationPose Select(InfantryAnimationPose previous, InfantryActionInput input,
        double step, double speed, double shotAge)
    {
        if (!input.Enabled) return default;
        if (input.Wreck)
        {
            if (input.FreshDeath) return new(true, InfantryAction.Death, 0, false);
            if (previous.IsSpecified && previous.Action == InfantryAction.Death && previous.Phase + step < 1)
                return previous with { Phase = previous.Phase + step };
            return default;
        }
        InfantryAction action; bool loop = false; double phase;
        // A low squad stays low: hits and reloading would make it stand up.
        bool moving = speed > .05, low = input.Posture > InfantryPosture.Cover || input.Posture == InfantryPosture.Cover && !moving;
        if (!low && input.Hit) { action = InfantryAction.Hit; phase = 0; }
        else if (!low && previous.IsSpecified && previous.Action == InfantryAction.Hit && previous.Phase + step / .3 < 1)
        { action = InfantryAction.Hit; phase = previous.Phase + step / .3; }
        else if (shotAge is >= 0 and < .18) { action = low ? InfantryAction.CrouchFire : InfantryAction.Fire; phase = shotAge / .18; }
        else if (!low && input.Reloading)
        {
            action = InfantryAction.Reload;
            phase = previous.IsSpecified && previous.Action == action
                ? previous.Phase + (1 - previous.Phase) * step / Math.Max(step, input.ReloadRemainingSeconds + step) : 0;
        }
        else
        {
            loop = true;
            action = low ? LowAction(input.Posture, moving) : speed > 3 ? InfantryAction.Run : moving ? InfantryAction.Walk : input.Aiming ? InfantryAction.Aim : InfantryAction.Idle;
            double rate = action is InfantryAction.Walk or InfantryAction.CrouchWalk ? speed / 1.8 : action == InfantryAction.Run ? speed / 3.2 : 1;
            phase = previous.IsSpecified && previous.Action == action ? previous.Phase + step * rate : 0;
        }
        return new(true, action, Math.Clamp(phase, 0, loop ? double.MaxValue : 1), loop);
    }

    private static InfantryAction LowAction(InfantryPosture posture, bool moving) =>
        posture == InfantryPosture.Pinned ? InfantryAction.Pinned :
        moving ? InfantryAction.CrouchWalk :
        posture == InfantryPosture.Suppressed ? InfantryAction.Suppression : InfantryAction.Cover;
}
internal static class SkinPresentationBounds
{
    internal static int SelectLod(in RenderInstance instance, float diameter, int previous, float scale)
    {
        var pose = instance.MechanicalPose.Infantry;
        if (instance.UnitFeature.IsWreck && !(pose.IsSpecified && pose.Action == InfantryAction.Death)) return 2;
        float threshold = DetailThreshold(instance);
        if (threshold < StandardDetailPixels && (double)diameter * scale >= threshold * (previous == 0 ? 1 : 1 + ScreenSpaceLod.Hysteresis)) return 0;
        return ScreenSpaceLod.Select(diameter, previous, diameterScale: scale);
    }
    private const float StandardDetailPixels = 90, LowPostureDetailPixels = 30;
    /// <summary>
    /// Diameter on screen below which a unit shows its unposed mesh. The reduced meshes only show standing figures,
    /// so squads that keep low stay posed for longer. Otherwise their state would vanish at normal playing distance.
    /// </summary>
    internal static float DetailThreshold(in RenderInstance instance) =>
        KeepsLow(instance.MechanicalPose.Infantry) ? LowPostureDetailPixels : StandardDetailPixels;
    internal static bool KeepsLow(in InfantryAnimationPose pose) => pose is { IsSpecified: true, Action: InfantryAction.Suppression or InfantryAction.Cover or
        InfantryAction.Pinned or InfantryAction.CrouchFire or InfantryAction.CrouchWalk };
    internal static AxisAlignedBounds Resolve(in RenderInstance instance)
    {
        if (instance.ResourceField is { } field)
        {
            var original = PresentationBounds.ResolveAxisAlignedBounds(instance);
            return new(Vector3.Min(original.Minimum, field.Bounds.Minimum), Vector3.Max(original.Maximum, field.Bounds.Maximum));
        }
        if (!instance.MechanicalPose.Infantry.IsSpecified) return PresentationBounds.ResolveAxisAlignedBounds(instance);
        float radius = Vector3.Abs(instance.Transform.Scale).Length() * RuntimeSkinData.CullingRadius;
        return new(instance.Transform.Position - new Vector3(radius), instance.Transform.Position + new Vector3(radius));
    }
    internal static float Radius(in RenderInstance instance)
    {
        if (instance.ResourceField is { } field)
            return MathF.Max(PresentationBounds.ResolveLocalHalfExtents(instance).Length(),
                Vector3.Max(Vector3.Abs(field.Bounds.Minimum - instance.Transform.Position),
                    Vector3.Abs(field.Bounds.Maximum - instance.Transform.Position)).Length());
        return instance.MechanicalPose.Infantry.IsSpecified
            ? Vector3.Abs(instance.Transform.Scale).Length() * RuntimeSkinData.CullingRadius
            : PresentationBounds.ResolveLocalHalfExtents(instance).Length();
    }
    /// <summary>For everything that has neither a field nor a conveyor.</summary>
    internal static float Radius(Vector3 scale, bool posedInfantry, in UnitFeaturePresentationMetadata unit) =>
        posedInfantry ? Vector3.Abs(scale).Length() * RuntimeSkinData.CullingRadius : PresentationBounds.ResolveLocalHalfExtents(scale, unit).Length();
}
