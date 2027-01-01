using Xunit;

namespace ForgeLine.Presentation.Tests.AssetResidency;

public sealed class DetailPlanTests
{
    // Every level needs a quarter of the one before, like a texture.
    private sealed class Item(long full) : StreamedDetail
    {
        internal override long Bytes(int level) => full >> (2 * level);
        internal override int LevelFor(float size, int bias) => Math.Max(0, (int)MathF.Floor(MathF.Log2(1024 / (size / (1 << bias)))));
    }

    private static Item Create(int resident = 5) => new(1024) { Levels = 6, Resident = resident, Goal = resident };

    [Fact]
    public void TheSizeOnTheScreenDecidesWhileTheBudgetIsLargeEnough()
    {
        Item near = Create(), far = Create(), unseen = Create();
        near.NextSize = 1024; far.NextSize = 200;
        Assert.Equal(0, DetailPlan.Make([unseen, far, near], 1100, 1));
        Assert.Equal((0, 2, 5), (near.Goal, far.Goal, unseen.Goal));
        Assert.True(DetailPlan.Needs(near, 0));
        Assert.False(DetailPlan.Needs(unseen, 0));
        // The sizes belong to one plan only.
        Assert.Equal(0, near.NextSize);
    }

    [Fact]
    public void ATightBudgetMakesEverythingCoarserInsteadOfLeavingOneOut()
    {
        List<StreamedDetail> items = [.. Enumerable.Range(0, 8).Select(_ => { Item item = Create(); item.NextSize = 1024; return item; })];
        int bias = DetailPlan.Make(items, 600, 1);
        Assert.Equal(2, bias);
        Assert.All(items, static item => Assert.Equal(2, item.Goal));
        Assert.True(items.Sum(static item => item.Bytes(item.Goal)) <= 600);
    }

    [Fact]
    public void NothingIsLeftOutEvenWithoutAnyRoom()
    {
        Item item = Create(); item.NextSize = 1024;
        Assert.Equal(DetailPlan.MaximumBias, DetailPlan.Make([item], 0, 1));
        Assert.Equal(item.Coarsest, item.Goal);
    }

    [Fact]
    public void WhatWasSeenLongAgoMakesRoomFirst()
    {
        Item old = Create(), recent = Create(), wanted = Create();
        old.NextSize = 1024;
        DetailPlan.Make([old, recent, wanted], 4096, 1); old.Resident = 0;
        recent.NextSize = 1024;
        DetailPlan.Make([old, recent, wanted], 4096, 2); recent.Resident = 0;
        wanted.NextSize = 1024;
        // Room for two of them.
        Assert.Equal(0, DetailPlan.Make([old, recent, wanted], 2100, 3));
        Assert.Equal((0, 0), (wanted.Goal, recent.Goal));
        Assert.True(old.Goal > 0);
    }

    [Fact]
    public void WhatIsOnItsWayIsNotSentBackWhenItArrives()
    {
        Item loading = Create(), seen = Create(), rest = Create();
        seen.NextSize = 1024;
        // The spare room is full without it, but the budget is not.
        loading.Loading = 0;
        DetailPlan.Make([loading, seen, rest], 2100, 1);
        Assert.Equal((0, 0), (loading.Goal, seen.Goal));
        Assert.Equal(rest.Coarsest, rest.Goal);
    }

    [Fact]
    public void SpareRoomLoadsTheRestBeforeItIsSeen()
    {
        Item seen = Create(), unseen = Create();
        seen.NextSize = 1024;
        DetailPlan.Make([seen, unseen], 4096, 1);
        Assert.Equal(0, unseen.Goal);
        Assert.False(DetailPlan.Needs(unseen, 0));
        // Without spare room it waits.
        Item other = Create(), later = Create();
        other.NextSize = 1024;
        DetailPlan.Make([other, later], 2100, 1);
        Assert.Equal(later.Coarsest, later.Goal);
    }

    [Fact]
    public void TheGroundAlwaysHasItsFullDetail()
    {
        Item ground = Create(), near = Create();
        ground.Pinned = true; near.NextSize = 1024;
        DetailPlan.Make([ground, near], 1200, 1);
        Assert.Equal(0, ground.Goal);
        Assert.True(near.Goal > 0);
    }
}
