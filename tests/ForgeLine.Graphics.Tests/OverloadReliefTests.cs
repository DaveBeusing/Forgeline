using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class OverloadReliefTests
{
    private const double Frame = 1000.0 / 30;

    [Fact]
    public void LongOverloadTakesOnePartAfterTheOtherInAFixedOrder()
    {
        var relief = new OverloadRelief(Frame);
        Run(relief, Frame * 1.5, 3);
        Assert.Equal(ReliefStep.None, relief.Step);
        var seen = new List<ReliefStep>();
        for (int i = 0; i < 400; i++) { Run(relief, Frame * 1.5, .1); if (seen.LastOrDefault() != relief.Step) seen.Add(relief.Step); }
        Assert.Equal([ReliefStep.AirLight, ReliefStep.Reflections, ReliefStep.AmbientOcclusion, ReliefStep.GroundCover, ReliefStep.PlantShadows], seen);
        Assert.Equal(OverloadRelief.Last, relief.Step);
    }

    [Fact]
    public void PartsComeBackOneByOneAfterCalmSeconds()
    {
        var relief = new OverloadRelief(Frame);
        Run(relief, Frame * 1.5, 13);
        Assert.Equal(ReliefStep.AmbientOcclusion, relief.Step);
        Run(relief, Frame * .5, 19);
        Assert.Equal(ReliefStep.AmbientOcclusion, relief.Step);
        Run(relief, Frame * .5, 3);
        Assert.Equal(ReliefStep.Reflections, relief.Step);
        Run(relief, Frame * .5, 45);
        Assert.Equal(ReliefStep.None, relief.Step);
    }

    [Fact]
    public void APartThatIsTooExpensiveDoesNotFlickerInAndOut()
    {
        var relief = new OverloadRelief(Frame);
        int changes = 0;
        ReliefStep before = relief.Step;
        // Without the first part the picture is just calm enough to try again, with it the picture is too slow.
        for (int i = 0; i < 6000; i++)
        {
            Run(relief, relief.Step == ReliefStep.None ? Frame * 1.1 : Frame * .7, .1);
            if (relief.Step != before) { changes++; before = relief.Step; }
        }
        Assert.InRange(changes, 3, 14);
    }

    [Fact]
    public void ShortPeaksAWorldThatCanShrinkAndAPictureInBetweenChangeNothing()
    {
        var relief = new OverloadRelief(Frame);
        for (int i = 0; i < 30; i++) { Run(relief, Frame * 2, 2); Run(relief, Frame * .8, 1); }
        Run(relief, Frame * 2, 30, canShrink: true);
        relief.Observe(double.NaN);
        relief.Observe(-1);
        Assert.Equal(ReliefStep.None, relief.Step);
        Run(relief, Frame * 2, 5);
        Assert.Equal(ReliefStep.AirLight, relief.Step);
        Run(relief, Frame * .9, 60);
        Assert.Equal(ReliefStep.AirLight, relief.Step);
        Assert.Throws<ArgumentOutOfRangeException>(() => new OverloadRelief(0));
    }

    private static void Run(OverloadRelief relief, double milliseconds, double seconds, bool canShrink = false)
    {
        for (double passed = 0; passed < seconds; passed += Math.Max(milliseconds, Frame) / 1000) relief.Observe(milliseconds, canShrink);
    }
}
