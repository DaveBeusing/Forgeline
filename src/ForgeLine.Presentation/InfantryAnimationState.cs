using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Presentation.Squads;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum InfantryAction { Idle, Walk, Run, Aim, Fire, Reload, Hit, Suppression, Death, Cover, Pinned, CrouchFire, CrouchWalk,
    Sprint, CrouchRun, Crawl, StepLeft, StepRight, StepBack, TurnLeft, TurnRight, IdleCheck, IdleRadio, IdleKneel,
    ProneFire, LauncherAim, CrouchReload, ProneReload, Signal, HitAhead, HitLeft, HitRight, FallAhead, FallBack, FallLeft, FallRight, BlownAhead, BlownBack }
/// <summary>How low a squad keeps. Every value has its own silhouette, so that the state is readable without a symbol.</summary>
internal enum InfantryPosture { Standing, Cover, Suppressed, Pinned }
/// <summary>How one soldier fights from where he stands, while his squad keeps upright or in cover.</summary>
internal enum SoldierStance { None, Kneels, Lies, Launcher }
/// <param name="Phase">Cycles of a repeating action, otherwise the finished share.</param>
public readonly record struct InfantryAnimationPose(bool IsSpecified, InfantryAction Action, double Phase, bool Loop)
{
    /// <summary>The action that this one replaces. Steps go on, everything else is frozen in the phase in which it ended.</summary>
    public InfantryAction From { get; init; }
    public double FromPhase { get; init; }
    public bool FromLoop { get; init; }
    /// <summary>Remaining share of <see cref="From"/>. 0 shows only <see cref="Action"/>.</summary>
    public double FromShare { get; init; }
    /// <summary>What the arms, the head and the weapon do while the legs follow <see cref="Action"/>.</summary>
    public InfantryAction Upper { get; init; }
    public double UpperPhase { get; init; }
    public bool UpperLoop { get; init; }
    /// <summary>Share of <see cref="Upper"/>. 0 leaves the whole body to <see cref="Action"/>.</summary>
    public double UpperShare { get; init; }
    /// <summary>How far the upper bodies lean ahead (X) and to the left (Y), in radians.</summary>
    public Vector2 Lean { get; init; }
    /// <summary>Rise of the ground per metre to the left (X) and ahead (Y) of the squad.</summary>
    public Vector2 Slope { get; init; }

    /// <summary>Where the single soldiers are. Null shows the whole squad in this pose, as in the reference scenes.</summary>
    internal SquadSoldiers? Soldiers { get; init; }
    /// <summary>The soldiers of the tick before. The picture shows them <see cref="SoldiersShare"/> of the way to <see cref="Soldiers"/>.</summary>
    internal SquadSoldiers? SoldiersBefore { get; init; }
    internal float SoldiersShare { get; init; }

    /// <summary>One soldier in the moment of the picture. Only for squads with <see cref="Soldiers"/>.</summary>
    internal Soldier SoldierAt(int index) => SoldiersBefore is { } before ? SquadSoldiers.Interpolate(before[index], Soldiers![index], SoldiersShare) : Soldiers![index];

    public static InfantryAnimationPose Interpolate(InfantryAnimationPose a, InfantryAnimationPose b, float alpha)
    {
        InfantryAnimationPose pose = InterpolateAction(a, b, alpha);
        return b.Soldiers is null || a.Soldiers is null ? pose
            : pose with { SoldiersBefore = a.Soldiers, SoldiersShare = Math.Clamp(float.IsFinite(alpha) ? alpha : 1, 0, 1) };
    }

    private static InfantryAnimationPose InterpolateAction(in InfantryAnimationPose a, in InfantryAnimationPose b, float alpha)
    {
        if (!a.IsSpecified || !b.IsSpecified) return b;
        alpha = Math.Clamp(float.IsFinite(alpha) ? alpha : 1, 0, 1);
        InfantryAnimationPose pose = b with { Lean = Vector2.Lerp(a.Lean, b.Lean, alpha), Slope = Vector2.Lerp(a.Slope, b.Slope, alpha) };
        if (a.Upper == b.Upper && a.UpperLoop == b.UpperLoop && a.UpperShare > 0)
            pose = pose with { UpperShare = Mix(a.UpperShare, b.UpperShare, alpha), UpperPhase = b.UpperPhase >= a.UpperPhase ? Mix(a.UpperPhase, b.UpperPhase, alpha) : b.UpperPhase };
        // The change to a new action begins with nothing but the old one.
        if (a.Action != b.Action && b.From == a.Action && b.FromShare > 0)
            return pose with { FromShare = Mix(1, b.FromShare, alpha), FromPhase = b.FromPhase >= a.Phase ? Mix(a.Phase, b.FromPhase, alpha) : b.FromPhase };
        if (a.Action != b.Action || a.Loop != b.Loop || b.Phase < a.Phase) return pose;
        pose = pose with { Phase = Mix(a.Phase, b.Phase, alpha) };
        return a.FromShare < b.FromShare ? pose : pose with
        {
            FromShare = Mix(a.FromShare, b.FromShare, alpha),
            FromPhase = a.From == b.From && b.FromPhase >= a.FromPhase ? Mix(a.FromPhase, b.FromPhase, alpha) : b.FromPhase
        };
    }

    private static double Mix(double a, double b, float alpha) => a + (b - a) * alpha;
}
internal readonly record struct InfantryActionInput(bool Enabled, bool Wreck, bool FreshDeath, bool Aiming, bool Reloading,
    double ReloadRemainingSeconds, bool Hit, InfantryPosture Posture)
{
    /// <summary>See <see cref="InfantryAnimationPose.Slope"/>.</summary>
    public Vector2 Slope { get; init; }
    public SoldierStance Stance { get; init; }
    /// <summary>How he staggers when <see cref="Hit"/> is set. Without a direction it is <see cref="InfantryAction.Hit"/>.</summary>
    public InfantryAction Stagger { get; init; } = InfantryAction.Hit;
    /// <summary>Begins to wave his comrades on.</summary>
    public bool Signals { get; init; }
    /// <summary>He works on a field defence.</summary>
    public bool Builds { get; init; }
    /// <summary>The soldiers of this wreck are still lying there.</summary>
    public bool BodiesStay { get; init; }
}
/// <summary>Decides what a squad shows. It only follows copied facts of completed ticks and never changes the simulation.</summary>
internal static class InfantryAnimationState
{
    private const double ShotSeconds = .18, HitSeconds = .3, SignalSeconds = 1.6, BuildSeconds = 2.8;
    // Seconds in which the arms begin or end something of their own.
    private const double ArmSeconds = .2;
    private const float LeanPerAcceleration = .02f, LeanPerSideways = .008f, MostLean = .16f, LeanPerSecond = 1.2f;

    internal static InfantryAnimationPose Advance(InfantryAnimationPose previous, InfantryActionInput input,
        double step, InfantryMotion motion, double shotAge)
    {
        InfantryAnimationPose next = Select(previous, input, step, motion, shotAge);
        if (!next.IsSpecified) return next;
        next = next with { Slope = input.Slope };
        if (!previous.IsSpecified || step <= 0) return next;
        next = next with { Lean = Lean(previous.Lean, next.Action, motion, (float)step) };
        InfantryAction from; double fromPhase, share; bool fromLoop;
        if (next.Action == previous.Action)
            (from, fromPhase, fromLoop, share) = (previous.From, previous.FromPhase, previous.FromLoop, previous.FromShare);
        // A shot and a hit must show at once.
        else if (next.Action is InfantryAction.Fire or InfantryAction.CrouchFire or InfantryAction.ProneFire or InfantryAction.Death || InfantryGaits.IsHit(next.Action))
        {
            // Nobody drops to the ground at once just to shoot from there.
            if (input.Stance == SoldierStance.None || InfantryGaits.Height(previous.Action) == InfantryGaits.Height(next.Action)) return next;
            (from, fromPhase, fromLoop, share) = (previous.Action, previous.Phase, previous.Loop, 1);
        }
        else (from, fromPhase, fromLoop, share) = (previous.Action, previous.Phase, previous.Loop, 1);
        share = Math.Max(0, share - step / InfantryGaits.ChangeSeconds(from, next.Action));
        // Both ways of moving keep the same foot on the ground.
        if (share > 0 && InfantryGaits.IsGait(from) && InfantryGaits.IsGait(next.Action)) fromPhase = next.Phase;
        return next with { From = from, FromPhase = fromPhase, FromLoop = fromLoop, FromShare = share };
    }

    private static InfantryAnimationPose Select(InfantryAnimationPose previous, InfantryActionInput input,
        double step, InfantryMotion motion, double shotAge)
    {
        if (!input.Enabled) return default;
        if (input.Wreck)
        {
            if (input.FreshDeath) return new(true, InfantryAction.Death, 0, false);
            if (previous.IsSpecified && previous.Action == InfantryAction.Death && (input.BodiesStay || previous.Phase + step < 1))
                return previous with { Phase = Math.Min(1, previous.Phase + step / FallenSoldiers.FallSeconds) };
            return default;
        }
        // A low squad stays low: hits and reloading would make it stand up.
        bool shooting = shotAge is >= 0 and < ShotSeconds;
        if (InfantryGaits.Select(input.Stance == SoldierStance.None ? input.Posture : InfantryPosture.Cover, motion, previous.IsSpecified ? previous.Action : InfantryAction.Idle) is { } steps)
        {
            bool goesOn = previous.IsSpecified && (steps == previous.Action || InfantryGaits.IsGait(steps) && InfantryGaits.IsGait(previous.Action));
            var pose = new InfantryAnimationPose(true, steps, (goesOn ? previous.Phase : 0) + (previous.IsSpecified ? InfantryGaits.Advance(steps, motion, step) : 0), true);
            return InfantryGaits.LeavesArmsFree(steps) ? WithArms(pose, previous, input, step, shooting, shotAge) : WithoutArms(pose, previous, step);
        }
        InfantryAction action; bool loop = false; double phase;
        bool low = input.Posture != InfantryPosture.Standing || input.Stance != SoldierStance.None, lies = input.Stance == SoldierStance.Lies;
        if (!low && Stagger(previous, input, step) is { } hit) (action, phase) = hit;
        // The launcher has no shots of its own in the simulation, so it only aims.
        else if (input.Stance == SoldierStance.Launcher) { action = InfantryAction.LauncherAim; loop = true; phase = previous.IsSpecified && previous.Action == action ? previous.Phase + (input.Builds ? step / BuildSeconds : step) : 0; }
        else if (shooting) { action = lies ? InfantryAction.ProneFire : low ? InfantryAction.CrouchFire : InfantryAction.Fire; phase = shotAge / ShotSeconds; }
        else if (input.Reloading)
        {
            action = lies || input.Posture == InfantryPosture.Pinned ? InfantryAction.ProneReload : low ? InfantryAction.CrouchReload : InfantryAction.Reload;
            phase = Reload(previous, input, step);
        }
        // The end of a shot is the aim.
        else if (input.Stance != SoldierStance.None) { action = lies ? InfantryAction.ProneFire : InfantryAction.CrouchFire; phase = 1; }
        else
        {
            loop = true;
            action = input.Posture switch
            {
                InfantryPosture.Pinned => InfantryAction.Pinned,
                InfantryPosture.Suppressed => InfantryAction.Suppression,
                InfantryPosture.Cover => InfantryAction.Cover,
                _ => input.Aiming ? InfantryAction.Aim : InfantryAction.Idle
            };
            phase = previous.IsSpecified && previous.Action == action ? previous.Phase + step : 0;
        }
        return WithoutArms(new(true, action, Math.Clamp(phase, 0, loop ? double.MaxValue : 1), loop), previous, step);
    }

    private static InfantryAnimationPose WithArms(InfantryAnimationPose pose, in InfantryAnimationPose previous, in InfantryActionInput input,
        double step, bool shooting, double shotAge)
    {
        bool low = InfantryGaits.Height(pose.Action) > 0;
        InfantryAction action; double phase; bool loop = false;
        if (!low && Stagger(previous, input, step) is { } hit) (action, phase) = hit;
        else if (shooting) (action, phase) = (low ? InfantryAction.CrouchFire : InfantryAction.Fire, shotAge / ShotSeconds);
        else if (input.Reloading) (action, phase) = (low ? InfantryAction.CrouchReload : InfantryAction.Reload, Reload(previous, input, step));
        // Nobody aims while sprinting. The end of a shot from the knee is the aim of a low squad.
        else if (input.Aiming && pose.Action != InfantryAction.Sprint)
            (action, phase, loop) = low ? (InfantryAction.CrouchFire, 1, false) : (InfantryAction.Aim, (PhaseOf(previous, InfantryAction.Aim) ?? 0) + step, true);
        else if (input.Signals) (action, phase) = (InfantryAction.Signal, 0);
        else if (PhaseOf(previous, InfantryAction.Signal) is { } signal && signal + step / SignalSeconds < 1) (action, phase) = (InfantryAction.Signal, signal + step / SignalSeconds);
        else return WithoutArms(pose, previous, step);
        // Arms that already did this go on. A shot and a hit show at once.
        double share = !previous.IsSpecified || action == InfantryAction.Fire || InfantryGaits.IsHit(action) || shooting || InfantryGaits.IsHit(previous.Action) || previous.Action is InfantryAction.Aim or InfantryAction.Fire or InfantryAction.Reload or InfantryAction.CrouchFire or InfantryAction.CrouchReload
            ? 1 : Math.Min(1, previous.UpperShare + step / ArmSeconds);
        return pose with { Upper = action, UpperPhase = Math.Clamp(phase, 0, loop ? double.MaxValue : 1), UpperLoop = loop, UpperShare = share };
    }

    // The arms return to what the whole body does.
    private static InfantryAnimationPose WithoutArms(InfantryAnimationPose pose, in InfantryAnimationPose previous, double step)
    {
        double share = Math.Max(0, previous.UpperShare - step / ArmSeconds);
        return share <= 0 ? pose : pose with { Upper = previous.Upper, UpperPhase = previous.UpperPhase, UpperLoop = previous.UpperLoop, UpperShare = share };
    }

    /// <summary>How far an action is, no matter whether the whole body or only the arms show it.</summary>
    private static double? PhaseOf(in InfantryAnimationPose pose, InfantryAction action) => !pose.IsSpecified ? null :
        pose.Action == action ? pose.Phase : pose.UpperShare > 0 && pose.Upper == action ? pose.UpperPhase : null;

    /// <summary>The hit that shows now: a new one, or the rest of the last one.</summary>
    private static (InfantryAction Action, double Phase)? Stagger(in InfantryAnimationPose previous, in InfantryActionInput input, double step)
    {
        if (input.Hit) return (input.Stagger, 0);
        if (!previous.IsSpecified) return null;
        InfantryAction action = InfantryGaits.IsHit(previous.Action) ? previous.Action : previous.Upper;
        return InfantryGaits.IsHit(action) && PhaseOf(previous, action) is { } phase && phase + step / HitSeconds < 1 ? (action, phase + step / HitSeconds) : null;
    }

    private static double Reload(in InfantryAnimationPose previous, in InfantryActionInput input, double step) =>
        (PhaseOf(previous, InfantryAction.Reload) ?? PhaseOf(previous, InfantryAction.CrouchReload) ?? PhaseOf(previous, InfantryAction.ProneReload)) is { } phase ? phase + (1 - phase) * step / Math.Max(step, input.ReloadRemainingSeconds + step) : 0;

    /// <summary>
    /// The hill below a squad, see <see cref="InfantryAnimationPose.Slope"/>. Units keep their level pose on a hill, only
    /// the soldiers of a squad stand on their own piece of ground.
    /// </summary>
    internal static Vector2 SlopeAt(ITerrainQuery terrain, in WorldTransform squad)
    {
        const float MostSlope = .6f, OnGround = .3f;
        // The position is the middle of the soldiers. A bridge is level, whatever the ground below it does.
        Vector3 feet = squad.Position - new Vector3(0, squad.Scale.Y * .5f, 0);
        if (!terrain.TrySampleHeight(feet.X, feet.Z, out float height) || MathF.Abs(height - feet.Y) > OnGround ||
            !terrain.TrySampleNormal(feet.X, feet.Z, out Vector3 normal) || !(normal.Y > .1f)) return default;
        Vector3 left = Vector3.Transform(Vector3.UnitX, squad.Rotation), ahead = Vector3.Transform(Vector3.UnitZ, squad.Rotation);
        var slope = new Vector2(-(normal.X * left.X + normal.Z * left.Z), -(normal.X * ahead.X + normal.Z * ahead.Z)) / normal.Y;
        return Vector2.Clamp(slope, new(-MostSlope), new(MostSlope));
    }

    // Weight goes ahead when a squad speeds up, back when it brakes, and into a curve.
    private static Vector2 Lean(Vector2 lean, InfantryAction action, in InfantryMotion motion, float step)
    {
        Vector2 target = InfantryGaits.IsGait(action) && action != InfantryAction.Crawl
            ? new((float)motion.Acceleration * LeanPerAcceleration, (float)(motion.Turning * motion.Speed) * LeanPerSideways) : Vector2.Zero;
        target = Vector2.Clamp(target, new(-MostLean), new(MostLean));
        return lean + Vector2.Clamp(target - lean, new(-LeanPerSecond * step), new(LeanPerSecond * step));
    }
}
internal static class SkinPresentationBounds
{
    internal static int SelectLod(in RenderInstance instance, float diameter, int previous, float scale)
    {
        var pose = instance.MechanicalPose.Infantry;
        if (instance.UnitFeature.IsWreck && !(pose.IsSpecified && pose.Action == InfantryAction.Death)) return 2;
        return ScreenSpaceLod.Select(diameter, previous, diameterScale: scale);
    }
    /// <summary>
    /// Diameter on screen in pixels below which a squad stands still. All detail levels have the same joints,
    /// so what a squad does stays readable at every playing distance.
    /// </summary>
    internal const float PosedPixels = 3;
    internal static bool ShowsDeath(in RenderInstance instance, float diameter, float scale) =>
        instance.MechanicalPose.Infantry is { IsSpecified: true, Action: InfantryAction.Death } && SimpleInstanceRenderer.MechanicalDetailWeight(diameter, PosedPixels, scale) > 0;
    /// <summary>The detail level that a mesh of a unit is made for.</summary>
    internal static int LevelOf(AssetId mesh) => mesh.Value.EndsWith(".lod2", StringComparison.Ordinal) ? 2 : mesh.Value.EndsWith(".lod1", StringComparison.Ordinal) ? 1 : 0;
    internal static AxisAlignedBounds Resolve(in RenderInstance instance)
    {
        if (instance.ResourceField is { } field)
        {
            var original = PresentationBounds.ResolveAxisAlignedBounds(instance);
            return new(Vector3.Min(original.Minimum, field.Bounds.Minimum), Vector3.Max(original.Maximum, field.Bounds.Maximum));
        }
        if (instance.MechanicalPose.Vehicle.Now is { } body)
        {
            // A vehicle on a slope sticks out above and below its level box.
            AxisAlignedBounds level = PresentationBounds.ResolveAxisAlignedBounds(instance);
            float reach = Vector3.Abs(instance.Transform.Scale).Length() * .5f * MathF.Min(1, MathF.Abs(body.Pitch) + MathF.Abs(body.Roll)) + MathF.Abs(body.Rise);
            return new(level.Minimum - new Vector3(reach), level.Maximum + new Vector3(reach));
        }
        if (instance.MechanicalPose.Aircraft.IsSpecified)
        {
            AxisAlignedBounds level = PresentationBounds.ResolveAxisAlignedBounds(instance);
            var reach = new Vector3(instance.MechanicalPose.Aircraft.Reach(Vector3.Abs(instance.Transform.Scale).Length() * .5f));
            return new(level.Minimum - reach, level.Maximum + reach);
        }
        if (!instance.MechanicalPose.Infantry.IsSpecified) return PresentationBounds.ResolveAxisAlignedBounds(instance);
        float radius = Vector3.Abs(instance.Transform.Scale).Length() * RuntimeSkinData.CullingRadius + (instance.MechanicalPose.Infantry.Soldiers?.Reach ?? 0);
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
