using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class ResolutionControllerTests
{
    private const double Frame = 1000.0 / 60;

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ASuddenLoadIsBackInTimeWithinASecondWithoutPumping(double fixedMilliseconds)
    {
        var bench = new Bench(new(.5f, 1, Frame)) { Fixed = fixedMilliseconds, PerPicture = 13 - fixedMilliseconds };
        bench.Run(5);
        Assert.Equal(1, bench.Controller.Scale);

        bench.Load = 1.5;
        bench.Run(1);
        Assert.InRange(bench.Last, 0, Frame);
        // From then on the size stays almost the same.
        bench.Run(3);
        (float low, float high, int changes) = bench.Run(20);
        Assert.InRange(high - low, 0, 2 * ResolutionController.Step + .001f);
        Assert.InRange(changes, 0, 10);
        Assert.InRange(bench.Late, 0, 6);

        bench.Load = 1;
        bench.Run(40);
        Assert.InRange(bench.Controller.Scale, .9f, 1);
    }

    [Fact]
    public void SingleSlowPicturesAndOldMeasurementsChangeNothing()
    {
        var bench = new Bench(new(.5f, 1, Frame)) { PerPicture = 12 };
        for (int i = 0; i < 20; i++) { bench.Run(.5); bench.Controller.Observe(60, 1); }
        Assert.Equal(1, bench.Controller.Scale);

        var controller = new ResolutionController(.5f, 1, Frame);
        for (int i = 0; i < 3; i++) controller.Observe(25, 1);
        float lowered = controller.Scale;
        Assert.InRange(lowered, .7f, .8f);
        // The pictures that were already on their way are still slow.
        for (int i = 0; i < 6; i++) controller.Observe(25, 1);
        Assert.Equal(lowered, controller.Scale);
        controller.Observe(double.NaN, lowered); controller.Observe(0, lowered);
        Assert.Equal(lowered, controller.Scale);
    }

    [Fact]
    public void TheSizeStaysBetweenItsLimits()
    {
        var bench = new Bench(new(.67f, .85f, Frame)) { PerPicture = 200 };
        Assert.Equal(.85f, bench.Controller.Scale);
        bench.Run(2);
        Assert.InRange(bench.Controller.Scale, .67f, .69f);
        bench.PerPicture = 1;
        bench.Run(30);
        Assert.Equal(.85f, bench.Controller.Scale);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResolutionController(.8f, .5f, Frame));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResolutionController(.5f, 1, 0));
    }

    // A graphics card whose measurements arrive three pictures later, with a little noise.
    private sealed class Bench(ResolutionController controller)
    {
        private readonly Queue<(double Milliseconds, float Scale)> _running = new();
        private readonly Random _random = new(7);
        internal ResolutionController Controller { get; } = controller;
        internal double Fixed { get; init; }
        internal double PerPicture { get; set; }
        internal double Load { get; set; } = 1;
        internal double Last { get; private set; }
        internal int Late { get; private set; }

        internal (float Low, float High, int Changes) Run(double seconds)
        {
            float low = 1, high = 0;
            int changes = 0;
            Late = 0;
            for (double time = 0; time < seconds; time += Math.Max(Last, Frame) / 1000)
            {
                float scale = Controller.Scale;
                Last = Load * (Fixed + PerPicture * scale * scale) * (.98 + .04 * _random.NextDouble());
                if (Last > Frame) Late++;
                _running.Enqueue((Last, scale));
                if (_running.Count > 3) { var done = _running.Dequeue(); Controller.Observe(done.Milliseconds, done.Scale); }
                if (Controller.Scale != scale) changes++;
                low = Math.Min(low, Controller.Scale); high = Math.Max(high, Controller.Scale);
            }
            return (low, high, changes);
        }
    }
}
