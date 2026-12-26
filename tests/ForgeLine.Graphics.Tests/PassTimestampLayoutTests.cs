using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class PassTimestampLayoutTests
{
    [Fact]
    public void PartsFollowEachOtherAndAddUpToTheFrame()
    {
        var layout = new PassTimestampLayout(2);
        layout.Begin(1);
        Assert.Equal(PassTimestampLayout.SlotsPerFrame, layout.Mark(1, GraphicsTimingPass.Other));
        Assert.Equal(PassTimestampLayout.SlotsPerFrame + 1, layout.Mark(1, GraphicsTimingPass.Objects));
        Assert.Equal(PassTimestampLayout.SlotsPerFrame + 2, layout.Mark(1, GraphicsTimingPass.Vegetation));
        Assert.Equal(PassTimestampLayout.SlotsPerFrame + 3, layout.Mark(1, GraphicsTimingPass.Objects));
        Assert.Equal(PassTimestampLayout.SlotsPerFrame + 4, layout.Close(1));
        Assert.Equal(5, layout.UsedSlots(1));

        Assert.True(layout.TryResolve(1, [100, 110, 140, 200, 205], 1000, 7, out var timings));
        Assert.Equal(7UL, timings.SubmissionFence);
        Assert.Equal(10, timings[GraphicsTimingPass.Other]);
        Assert.Equal(35, timings[GraphicsTimingPass.Objects]);
        Assert.Equal(60, timings[GraphicsTimingPass.Vegetation]);
        Assert.Equal(0, timings[GraphicsTimingPass.Terrain]);
        Assert.Equal(105, timings.TotalMilliseconds);
        Assert.Equal(timings, timings);
        Assert.NotEqual(default, timings);
    }

    [Fact]
    public void RepeatedAndSurplusMarksStayWithTheRunningPart()
    {
        var layout = new PassTimestampLayout(1);
        layout.Begin(0);
        Assert.Equal(0, layout.Mark(0, GraphicsTimingPass.Terrain));
        Assert.Equal(-1, layout.Mark(0, GraphicsTimingPass.Terrain));
        for (int slot = 1; slot < PassTimestampLayout.SlotsPerFrame - 1; slot++)
            Assert.Equal(slot, layout.Mark(0, slot % 2 == 0 ? GraphicsTimingPass.Terrain : GraphicsTimingPass.Objects));
        Assert.Equal(-1, layout.Mark(0, GraphicsTimingPass.Overlay));
        Assert.Equal(PassTimestampLayout.SlotsPerFrame - 1, layout.Close(0));
        Assert.Equal(PassTimestampLayout.SlotsPerFrame, layout.UsedSlots(0));
        Assert.Equal(-1, layout.Mark(0, GraphicsTimingPass.Overlay));
    }

    [Fact]
    public void UnfinishedOrInvalidFramesHaveNoTimes()
    {
        var layout = new PassTimestampLayout(1);
        layout.Begin(0);
        layout.Mark(0, GraphicsTimingPass.Terrain);
        Assert.False(layout.TryResolve(0, [1, 2], 1000, 1, out _));
        layout.Close(0);
        Assert.False(layout.TryResolve(0, [2, 1], 1000, 1, out _));
        Assert.False(layout.TryResolve(0, [1], 1000, 1, out _));
        Assert.False(layout.TryResolve(0, [1, 2], 0, 1, out _));
        Assert.True(layout.TryResolve(0, [1, 2], 1000, 1, out _));
        layout.Discard(0);
        Assert.False(layout.IsClosed(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.Mark(0, (GraphicsTimingPass)99));
    }
}
