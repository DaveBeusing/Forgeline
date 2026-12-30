using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class UiMotionTests
{
    [Fact]
    public void InjectedMonotonicClockCompletesWithoutInputOrSimulationGates()
    {
        var motion = new UiMotionTimeline();
        Assert.Equal(UiMotionView.Settled, motion.Update(TimeSpan.Zero, true, true, false, true));
        var start = motion.Update(TimeSpan.FromMilliseconds(10), true, true, true, true);
        Assert.Equal(new UiMotionView(0, 0, 1), start);
        var middle = motion.Update(TimeSpan.FromMilliseconds(50), false, false, false, true);
        Assert.InRange(middle.Reveal, .01f, .99f);
        Assert.InRange(middle.Focus, middle.Reveal, 1);
        Assert.InRange(middle.Result, .01f, .99f);
        Assert.Equal(UiMotionView.Settled, motion.Update(TimeSpan.FromMilliseconds(230), false, false, false, true));
    }

    [Fact]
    public void NoInterfaceMotionTakesLongerThan150Milliseconds()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(150), UiMotionTimeline.Longest);
        Assert.All(new[] { UiMotionTimeline.RevealDuration, UiMotionTimeline.FocusDuration, UiMotionTimeline.ResultDuration, NotificationSurfaceMotion.Duration,
            OnboardingPresentation.Duration, ObjectActionRingMotion.Duration, OperationsPanelMotion.Duration, MinimapHoverMotion.Duration },
            static duration => Assert.InRange(duration, TimeSpan.FromMilliseconds(1), UiMotionTimeline.Longest));
    }

    [Fact]
    public void TheCornersCloseOnANewTargetOnceAndStandStillWithoutMotion()
    {
        var corners = new TargetLock();
        TimeSpan At(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds);
        corners.Update(default, At(0), true);
        Assert.Equal((1f, false), (corners.Spread, corners.IsMoving));
        corners.Update(new(3, 1), At(16), true);
        Assert.True(corners.IsMoving && corners.Spread > 1.8f);
        float last = corners.Spread;
        for (int t = 32; t < 166; t += 16) { corners.Update(new(3, 1), At(t), true); Assert.InRange(corners.Spread, 1, last); last = corners.Spread; }
        corners.Update(new(3, 1), At(166), true);
        Assert.Equal((1f, false), (corners.Spread, corners.IsMoving));
        corners.Update(new(4, 1), At(182), true); Assert.True(corners.IsMoving);
        corners.Update(new(4, 1), At(198), false); Assert.Equal((1f, false), (corners.Spread, corners.IsMoving));
        corners.Update(new(5, 1), At(214), false); Assert.Equal(1, corners.Spread);
    }

    [Fact]
    public void AFieldLightsUpWhenItsAmountJumpsButNotWithSlowIncome()
    {
        var flash = new ValueFlash(2); var session = new ForgeLine.Simulation.SimulationSessionId(1);
        float Step(int milliseconds, double value, bool animate = true, ulong match = 0)
        { flash.Begin(match == 0 ? session : new(match), TimeSpan.FromMilliseconds(milliseconds), animate); return flash.Light(1, value); }
        Assert.Equal(0, Step(0, 500));
        Assert.Equal(0, Step(16, 504));
        Assert.Equal(1, Step(32, 300));
        Assert.InRange(Step(107, 301), .4f, .6f);
        Assert.Equal(0, Step(182, 302));
        Assert.Equal(0, Step(198, 100, animate: false));
        Assert.Equal(0, Step(1000, 900)); // The picture stood still in between.
        Assert.Equal(0, Step(1016, 100, match: 2));
    }

    [Fact]
    public void ReducedMotionStallsClockRollbackAndCancellationSettleImmediately()
    {
        var motion = new UiMotionTimeline();
        motion.Update(TimeSpan.Zero, false, false, false, true);
        motion.Update(TimeSpan.FromMilliseconds(1), true, true, true, true);
        Assert.Equal(UiMotionView.Settled, motion.Update(TimeSpan.FromMilliseconds(5), false, false, false, false));
        motion.Update(TimeSpan.FromMilliseconds(6), true, true, true, true);
        Assert.Equal(UiMotionView.Settled, motion.Update(TimeSpan.FromSeconds(2), false, false, false, true));
        Assert.Equal(UiMotionView.Settled, motion.Update(TimeSpan.Zero, true, true, true, true));
        motion.Cancel();
        Assert.Equal(UiMotionView.Settled, motion.Update(TimeSpan.FromMilliseconds(1), true, true, true, true));
        Assert.False(new UiFeedbackSettings().Animate(RenderQuality.Low));
        Assert.False(new UiFeedbackSettings(ReducedMotion: true).Animate(RenderQuality.Ultra));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    public void PresentationRateHasTheSameEndState(int fps)
    {
        var motion = new UiMotionTimeline();
        motion.Update(TimeSpan.Zero, false, false, false, true);
        motion.Update(TimeSpan.FromSeconds(1.0 / fps), true, true, true, true);
        UiMotionView view = default;
        for (int i = 2; i <= fps; i++) view = motion.Update(TimeSpan.FromSeconds((double)i / fps), false, false, false, true);
        Assert.Equal(UiMotionView.Settled, view);
    }

    [Fact]
    public void WarmMotionHasNoManagedAllocation()
    {
        var motion = new UiMotionTimeline();
        for (int i = 0; i < 256; i++) motion.Update(TimeSpan.FromMilliseconds(i), i % 7 == 0, i % 3 == 0, i % 19 == 0, true);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 256; i < 512; i++) motion.Update(TimeSpan.FromMilliseconds(i), i % 7 == 0, i % 3 == 0, i % 19 == 0, true);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
