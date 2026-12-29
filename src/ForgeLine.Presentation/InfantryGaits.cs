namespace ForgeLine.Presentation;

/// <summary>How a squad moved during the last tick, seen from the direction in which it looks.</summary>
/// <param name="Heading">Direction of the movement in radians. 0 is ahead, positive is to the left.</param>
/// <param name="Turning">Radians per second, positive to the left.</param>
/// <param name="Acceleration">Metres per second squared ahead.</param>
internal readonly record struct InfantryMotion(double Speed, double Heading = 0, double Turning = 0, double Acceleration = 0);

/// <summary>Which way of moving belongs to a speed, and how far a soldier gets with it.</summary>
internal static class InfantryGaits
{
    internal const double MovingSpeed = .1, RunSpeed = 2.4, SprintSpeed = 5.2, CrouchRunSpeed = 1.7;
    /// <summary>A squad keeps its faster way of moving until it is this much slower, so that it does not change back and forth.</summary>
    private const double Hold = .3;
    private const double SideHeading = 50 * Math.PI / 180, BackHeading = 130 * Math.PI / 180;
    internal const double TurningRate = .3, TurnPerCycle = 1.2, FastestTurn = 3;

    /// <summary>
    /// Metres in one cycle of the clip, 0 if the action has no steps. While a foot stands, the clip moves it back exactly as
    /// fast as the squad moves on. GAITS in tools/blender/infantry_poses.py has the same numbers.
    /// </summary>
    internal static double Stride(InfantryAction action) => action switch
    {
        InfantryAction.Walk => .8 / .6,
        InfantryAction.Run => .94 / .36,
        InfantryAction.Sprint => 1.12 / .27,
        InfantryAction.CrouchWalk => .62 / .6,
        InfantryAction.CrouchRun => .84 / .42,
        InfantryAction.Crawl => .4 / .6,
        InfantryAction.StepLeft or InfantryAction.StepRight => .38 / .6,
        InfantryAction.StepBack => .56 / .62,
        _ => 0
    };

    internal static bool IsGait(InfantryAction action) => Stride(action) > 0;
    internal static bool IsTurn(InfantryAction action) => action is InfantryAction.TurnLeft or InfantryAction.TurnRight;
    /// <summary>The legs are busy, but the upper body can do something else.</summary>
    internal static bool LeavesArmsFree(InfantryAction action) => action != InfantryAction.Crawl && (IsGait(action) || IsTurn(action));

    internal static bool IsHit(InfantryAction action) => action is InfantryAction.Hit or InfantryAction.HitAhead or InfantryAction.HitLeft or InfantryAction.HitRight;
    /// <summary>Ends on the ground and stays there.</summary>
    internal static bool IsFall(InfantryAction action) => action == InfantryAction.Death || action is >= InfantryAction.FallAhead and <= InfantryAction.BlownBack;

    /// <summary>0 stands, 1 kneels or keeps low, 2 lies.</summary>
    internal static int Height(InfantryAction action) => action switch
    {
        InfantryAction.Pinned or InfantryAction.Crawl or InfantryAction.ProneFire or InfantryAction.ProneReload => 2,
        InfantryAction.Cover or InfantryAction.Suppression or InfantryAction.CrouchFire or InfantryAction.CrouchWalk or InfantryAction.CrouchRun or
            InfantryAction.CrouchReload or InfantryAction.LauncherAim => 1,
        _ => 0
    };

    /// <summary>Seconds that a squad needs from one action to the next. Going down is faster than getting up.</summary>
    internal static double ChangeSeconds(InfantryAction from, InfantryAction to) => (Height(from), Height(to)) switch
    {
        (0, 1) => .35,
        (0, 2) => .55,
        (1, 2) => .4,
        (1, 0) => .45,
        (2, 1) => .5,
        (2, 0) => .8,
        _ => IsGait(from) && !IsGait(to) ? .35 : .25
    };

    /// <summary>The steps for a movement, or null if the squad stays where it is.</summary>
    internal static InfantryAction? Select(InfantryPosture posture, in InfantryMotion motion, InfantryAction previous)
    {
        bool moved = IsGait(previous);
        if (motion.Speed <= (moved ? MovingSpeed / 2 : MovingSpeed))
        {
            // Low squads keep their place on the ground and only turn along.
            if (posture != InfantryPosture.Standing || Math.Abs(motion.Turning) <= (IsTurn(previous) ? TurningRate / 2 : TurningRate)) return null;
            return motion.Turning > 0 ? InfantryAction.TurnLeft : InfantryAction.TurnRight;
        }
        if (posture == InfantryPosture.Pinned) return InfantryAction.Crawl;
        if (posture == InfantryPosture.Suppressed)
            return motion.Speed > CrouchRunSpeed - (previous == InfantryAction.CrouchRun ? Hold : 0) ? InfantryAction.CrouchRun : InfantryAction.CrouchWalk;
        if (motion.Speed > SprintSpeed - (previous == InfantryAction.Sprint ? Hold : 0)) return InfantryAction.Sprint;
        if (motion.Speed > RunSpeed - (previous is InfantryAction.Run or InfantryAction.Sprint ? Hold : 0)) return InfantryAction.Run;
        double heading = Math.Abs(motion.Heading);
        return heading > BackHeading ? InfantryAction.StepBack : heading <= SideHeading ? InfantryAction.Walk :
            motion.Heading > 0 ? InfantryAction.StepLeft : InfantryAction.StepRight;
    }

    /// <summary>Cycles of the steps in this time.</summary>
    internal static double Advance(InfantryAction action, in InfantryMotion motion, double seconds) =>
        seconds * (IsTurn(action) ? Math.Min(Math.Abs(motion.Turning) / TurnPerCycle, FastestTurn) : motion.Speed / Stride(action));
}
