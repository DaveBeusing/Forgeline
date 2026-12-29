using System.Diagnostics;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class FrameGraphTests
{
    private const long Block = 65536;
    private static readonly GraphicsFrameTargetDescriptor Size =
        new(64, 64, GraphicsFrameTargetFormat.Rgba16Float, GraphicsFrameTargetLifetime.Surface, 1);

    [Fact]
    public void OrderFollowsReadsAndWritesAndNotTheDeclaration()
    {
        var builder = new FrameGraphBuilder();
        var scene = builder.AddTarget("Scene", Size);
        var picture = builder.AddTarget("Picture", Size, external: true);
        builder.AddPass("Present").Reads(picture.Next, FrameTargetUse.Present).UsedOutsideTheFrame();
        builder.AddPass("Interface").Changes(picture, FrameTargetUse.RenderTarget);
        builder.AddPass("Composition").Reads(scene.Next, FrameTargetUse.PixelShaderRead).Writes(picture, FrameTargetUse.RenderTarget);
        builder.AddPass("Effects").Changes(scene, FrameTargetUse.RenderTarget);
        builder.AddPass("Copy").Reads(scene, FrameTargetUse.CopySource).UsedOutsideTheFrame();
        builder.AddPass("World").Writes(scene, FrameTargetUse.RenderTarget);
        Assert.Equal(["World", "Copy", "Effects", "Composition", "Interface", "Present"], Names(builder.Build()));
    }

    [Fact]
    public void PassesWithoutAUserAreDroppedWithEverythingOnlyTheyNeeded()
    {
        var builder = new FrameGraphBuilder();
        var normals = builder.AddTarget("Normals", Size);
        var occlusion = builder.AddTarget("Occlusion", Size);
        var picture = builder.AddTarget("Picture", Size, external: true);
        var first = builder.AddPass("Normals").Writes(normals, FrameTargetUse.RenderTarget);
        builder.AddPass("Occlusion").Reads(normals, FrameTargetUse.PixelShaderRead).Writes(occlusion, FrameTargetUse.RenderTarget);
        builder.AddPass("World").Writes(picture, FrameTargetUse.RenderTarget);
        builder.AddPass("Present").Reads(picture, FrameTargetUse.Present).UsedOutsideTheFrame();
        FrameGraph graph = builder.Build();
        Assert.Equal(["World", "Present"], Names(graph));
        Assert.Equal(-1, graph.PositionOf(first.Index));
        Assert.True(graph.Declares(first.Index, normals.Target));
        Assert.False(graph.Declares(first.Index, picture.Target));
        Assert.Equal(-1, graph.LifetimeOf(normals.Target).First);
        Assert.Equal(0, FrameTargetMemory.Place(graph, [new(Block, Block), new(Block, Block), new(Block, Block)]).TotalBytes);
    }

    [Fact]
    public void WrongDeclarationsAreRejected()
    {
        Rejects("no pass writes it", (builder, target) =>
            builder.AddPass("Reader").Reads(target, FrameTargetUse.PixelShaderRead).UsedOutsideTheFrame());
        Rejects("no pass writes it", (builder, target) =>
        {
            // The second writer is missing.
            builder.AddPass("Writer").Writes(target, FrameTargetUse.RenderTarget);
            builder.AddPass("Reader").Reads(target.Next, FrameTargetUse.PixelShaderRead).UsedOutsideTheFrame();
        });
        Rejects("both write", (builder, target) =>
        {
            builder.AddPass("One").Writes(target, FrameTargetUse.RenderTarget).UsedOutsideTheFrame();
            builder.AddPass("Two").Writes(target, FrameTargetUse.RenderTarget).UsedOutsideTheFrame();
        });
        Rejects("uses the same target twice", (builder, target) =>
            builder.AddPass("Both").Writes(target, FrameTargetUse.RenderTarget).Reads(target, FrameTargetUse.PixelShaderRead));
        Rejects("cannot read with RenderTarget", (builder, target) => builder.AddPass("Reader").Reads(target, FrameTargetUse.RenderTarget));
        Rejects("cannot write with CopySource", (builder, target) => builder.AddPass("Writer").Writes(target, FrameTargetUse.CopySource));
        Rejects("was not declared", (builder, target) =>
            builder.AddPass("Writer").Writes(new(target.Target + 5, 1), FrameTargetUse.RenderTarget).UsedOutsideTheFrame());
        Rejects("wait for each other", (builder, target) =>
        {
            var other = builder.AddTarget("Other", Size);
            builder.AddPass("One").Reads(other, FrameTargetUse.PixelShaderRead).Writes(target, FrameTargetUse.RenderTarget).UsedOutsideTheFrame();
            builder.AddPass("Two").Reads(target, FrameTargetUse.PixelShaderRead).Writes(other, FrameTargetUse.RenderTarget).UsedOutsideTheFrame();
        });

        static void Rejects(string reason, Action<FrameGraphBuilder, FrameTargetContent> declare)
        {
            var builder = new FrameGraphBuilder();
            var target = builder.AddTarget("Target", Size);
            var error = Assert.Throws<InvalidOperationException>(() => { declare(builder, target); builder.Build(); });
            Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AChainOfShortLivedTargetsNeedsTheMemoryOfTwo()
    {
        const int length = 6;
        FrameGraph graph = Chain(length, keep: false);
        var requests = Enumerable.Repeat(new FrameTargetMemory.Request(3 * Block, Block), length).ToArray();
        var memory = FrameTargetMemory.Place(graph, requests);
        Assert.Equal(length * 3 * Block, memory.SeparateBytes);
        Assert.Equal(2 * 3 * Block, memory.TotalBytes);
        for (int i = 0; i + 1 < length; i++) Assert.False(memory.Overlap(i, i + 1));
        Assert.True(memory.Overlap(0, 2));
        Assert.Equal(memory.SeparateBytes, FrameTargetMemory.Place(graph, requests, share: false).TotalBytes);
        Assert.Equal(memory.SeparateBytes, FrameTargetMemory.Place(Chain(length, keep: true), requests).TotalBytes);
    }

    [Fact]
    public void RandomTargetsNeverShareMemoryWhileBothAreNeeded()
    {
        var random = new Random(597);
        for (int round = 0; round < 200; round++)
        {
            var builder = new FrameGraphBuilder();
            int count = random.Next(2, 12);
            var requests = new FrameTargetMemory.Request[count];
            var targets = new FrameTargetContent[count];
            for (int i = 0; i < count; i++)
            {
                targets[i] = builder.AddTarget($"T{i}", Size);
                requests[i] = new(random.Next(1, 40) * 4096, random.Next(2) == 0 ? 4096 : Block);
                var pass = builder.AddPass($"P{i}").Writes(targets[i], FrameTargetUse.RenderTarget).UsedOutsideTheFrame();
                for (int source = 0; source < i; source++)
                    if (random.Next(4) == 0) pass.Reads(targets[source], FrameTargetUse.PixelShaderRead);
            }
            FrameGraph graph = builder.Build();
            var memory = FrameTargetMemory.Place(graph, requests);
            Assert.InRange(memory.TotalBytes, requests.Max(static request => request.Bytes), memory.SeparateBytes + count * Block);
            for (int a = 0; a < count; a++)
            {
                Assert.Equal(0, memory.OffsetOf(a) % requests[a].Alignment);
                Assert.True(memory.OffsetOf(a) + requests[a].Bytes <= memory.TotalBytes);
                for (int b = 0; b < a; b++)
                {
                    var (first, second) = (graph.LifetimeOf(a), graph.LifetimeOf(b));
                    if (first.First <= second.Last && second.First <= first.Last) Assert.False(memory.Overlap(a, b));
                }
            }
        }
    }

    [Fact]
    public void TheGameFrameKeepsItsOrderInEverySetting()
    {
        foreach (bool linear in new[] { false, true })
            foreach (float scale in linear ? new[] { 1f, .75f } : [1f])
                foreach (bool atmosphere in linear ? new[] { false, true } : [false])
                    foreach (bool particles in new[] { false, true })
                        foreach (int shadow in new[] { 0, 1024 })
                        foreach (bool occlusion in linear ? new[] { false, true } : [false])
                        foreach (bool temporal in linear ? new[] { false, true } : [false])
                        foreach (bool reflections in linear ? new[] { false, true } : [false])
                        {
                            var frame = new GameFrame(Key(linear, scale, atmosphere, particles, shadow) with { AmbientOcclusion = occlusion, Temporal = temporal, Reflections = reflections });
                            string[] names = Names(frame.Graph);
                            // The temporal blend already needs the occlusion, the composition otherwise.
                            string[] order = [.. Enum.GetValues<GameFramePass>().OrderBy(pass => temporal && pass is (GameFramePass.OcclusionSearch or
                                GameFramePass.OcclusionSmoothing) ? GameFramePass.Motion : pass).Select(static pass => pass.ToString())];
                            Assert.Equal(order.Where(names.Contains), names);
                            Assert.Equal(shadow > 0, names.Contains(nameof(GameFramePass.Shadows)));
                            Assert.Equal(particles, names.Contains(nameof(GameFramePass.Particles)));
                            Assert.Equal(linear, names.Contains(nameof(GameFramePass.Composition)));
                            Assert.Equal(occlusion, names.Contains(nameof(GameFramePass.OcclusionSearch)));
                            Assert.Equal(occlusion, names.Contains(nameof(GameFramePass.OcclusionSmoothing)));
                            foreach (GameFramePass pass in new[] { GameFramePass.Motion, GameFramePass.TemporalBlend, GameFramePass.CopyTemporalPicture })
                                Assert.Equal(temporal, names.Contains(pass.ToString()));
                            // Whatever mirrors the scene is drawn with the particles.
                            Assert.Equal(reflections && particles, names.Contains(nameof(GameFramePass.CopyReflection)));
                            Assert.Equal(nameof(GameFramePass.Present), names[^1]);
                        }
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(.75f, true)]
    public void OverlayDepthLiesInTheMemoryOfTheShadowMap(float scale, bool shares)
    {
        var frame = new GameFrame(Key(true, scale, true, true, 4096));
        var memory = Place(frame);
        // The smoke always finds a place in the memory of the shadow map.
        Assert.True(memory.TotalBytes < memory.SeparateBytes);
        Assert.True(memory.Overlap(frame.IndexOf(GameFrameTarget.Smoke), frame.IndexOf(GameFrameTarget.Shadows)));
        if (shares)
            Assert.True(memory.Overlap(frame.IndexOf(GameFrameTarget.OverlayDepth), frame.IndexOf(GameFrameTarget.Shadows)));
        TestContext.Current.TestOutputHelper?.WriteLine($"scale {scale}: {memory.TotalBytes} of {memory.SeparateBytes} bytes");
        var kept = Place(new GameFrame(Key(true, scale, true, true, 4096) with { KeepTargets = true }));
        Assert.Equal(kept.SeparateBytes, kept.TotalBytes);
    }

    [Fact]
    public void BuildingTheGameFrameIsCheap()
    {
        GameFrameKey key = Key(true, .75f, true, true, 4096);
        for (int i = 0; i < 200; i++) _ = new GameFrame(key);
        double best = double.MaxValue;
        for (int i = 0; i < 200; i++)
        {
            long started = Stopwatch.GetTimestamp();
            _ = new GameFrame(key);
            best = Math.Min(best, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"build {best:F4} ms");
        Assert.True(best < 1, $"Building took {best:F3} ms.");
    }

    private static GameFrameKey Key(bool linear, float scale, bool atmosphere, bool particles, int shadow) =>
        new(2560, 1440, 3, linear, scale, atmosphere, particles, shadow, false);

    private static FrameTargetMemory Place(GameFrame frame) => FrameTargetMemory.Place(frame.Graph,
        frame.Graph.Targets.Select(static target => new FrameTargetMemory.Request(
            target.Description.PayloadBytes / target.Description.ResourceCount, Block)).ToArray());

    private static FrameGraph Chain(int length, bool keep)
    {
        var builder = new FrameGraphBuilder();
        FrameTargetContent previous = default;
        for (int i = 0; i < length; i++)
        {
            var target = builder.AddTarget($"T{i}", Size, keepAfterFrame: keep);
            var pass = builder.AddPass($"P{i}").Writes(target, FrameTargetUse.RenderTarget);
            if (i > 0) pass.Reads(previous, FrameTargetUse.PixelShaderRead);
            if (i == length - 1) pass.UsedOutsideTheFrame();
            previous = target;
        }
        return builder.Build();
    }

    private static string[] Names(FrameGraph graph) => graph.Order.Select(static pass => pass.Name).ToArray();
}
