using ForgeLine.Core;

namespace ForgeLine.Presentation;

/// <summary>The corners around an enemy close when the player points at it. The target counts at once; only its frame moves.</summary>
public sealed class TargetLock
{
    private const float Open = 1.9f;
    private EntityId _target;
    private TimeSpan _started, _last;
    private bool _moving;

    /// <summary>1 when the corners stand around the target, more while they close.</summary>
    public float Spread { get; private set; } = 1;
    /// <summary>The corners have not arrived yet, so another frame is needed.</summary>
    public bool IsMoving => _moving;

    public void Update(EntityId target, TimeSpan now, bool animate)
    {
        bool stalled = now < _last || now - _last > TimeSpan.FromMilliseconds(250);
        if (target != _target) { _target = target; _started = now; _moving = target.IsValid && animate && !stalled; }
        _last = now;
        if (stalled || !animate || now - _started >= UiMotionTimeline.Longest) _moving = false;
        Spread = _moving ? Open - (Open - 1) * UiMotionTimeline.SmoothStep(now - _started, UiMotionTimeline.Longest) : 1;
    }
}
