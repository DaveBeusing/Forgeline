using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class PlannedOrdersTests
{
    private static readonly SimulationSessionId Session = new(1);

    [Fact]
    public void OrdersStayMarkedUntilResolvedAndFailuresAreSummedUpOnce()
    {
        var orders = new RtsPlannedOrders();
        orders.Track(1, Vector3.One);
        Assert.False(orders.HasMarkers);

        orders.SetPlanning(true);
        for (ulong sequence = 2; sequence <= 4; sequence++)
        {
            orders.Track(sequence, new Vector3(sequence, 0, 0));
            orders.ObserveSubmission(sequence, Receipt(sequence));
        }
        Assert.Equal(3, orders.PendingCount);
        Assert.False(orders.TryTakeSummary(out _));

        orders.SetPlanning(false);
        orders.ObserveResult(Result(2, PlayerCommandFeedbackState.Accepted));
        orders.ObserveResult(Result(3, PlayerCommandFeedbackState.Rejected));
        Assert.False(orders.TryTakeSummary(out _));
        orders.ObserveResult(Result(4, PlayerCommandFeedbackState.Partial));
        Assert.Equal(0, orders.PendingCount);
        Assert.True(orders.TryTakeSummary(out string summary));
        Assert.Equal("1 OF 3 PLANNED ORDERS REJECTED", summary);
        Assert.False(orders.TryTakeSummary(out _));

        // The rejected order stays visible for a moment.
        Assert.True(orders.HasMarkers);
        orders.Advance(TimeSpan.FromSeconds(1));
        Assert.True(orders.HasMarkers);
        orders.Advance(TimeSpan.FromSeconds(10));
        Assert.False(orders.HasMarkers);
    }

    [Fact]
    public void RefusedSubmissionsLeaveThePlanAndResultsMayArriveBeforeTheirReceipt()
    {
        var orders = new RtsPlannedOrders();
        orders.SetPlanning(true);
        orders.Track(1);
        orders.ObserveSubmission(1, Receipt(1) with { Accepted = false });
        orders.Track(2);
        orders.ObserveSubmission(2, null);
        Assert.Equal(0, orders.PendingCount);
        Assert.False(orders.HasMarkers);

        orders.Track(3);
        orders.SetPlanning(false);
        orders.ObserveResult(Result(3, PlayerCommandFeedbackState.Rejected));
        Assert.Equal(1, orders.PendingCount);
        orders.ObserveSubmission(3, Receipt(3));
        Assert.Equal(0, orders.PendingCount);
        Assert.True(orders.TryTakeSummary(out string summary));
        Assert.Equal("1 OF 1 PLANNED ORDERS REJECTED", summary);
    }

    [Fact]
    public void TheNumberOfFollowedOrdersIsBounded()
    {
        var orders = new RtsPlannedOrders();
        orders.SetPlanning(true);
        for (ulong sequence = 1; sequence <= RtsPlannedOrders.Capacity + 20; sequence++) orders.Track(sequence);
        Assert.Equal(RtsPlannedOrders.Capacity, orders.PendingCount);
    }

    [Fact]
    public void InteractionRevisionRisesOnlyWhenARequestChanges()
    {
        var state = new PresentationInteractionState();
        EntityId entity = new(3, 1);
        Assert.Equal(0ul, state.Revision);
        ExpectChange(() => state.SetSelection([entity]));
        ExpectChange(() => state.SetHover(entity, Session));
        ExpectChange(() => state.SetOperationsOpen(true));
        ExpectChange(() => state.SetStrategicOverlay(StrategicOverlayMode.Power));
        ExpectChange(() => state.SetDebugState(true, 4));
        // Without the debug overlay the camera height changes nothing that is extracted.
        state.SetDebugState(false, 4);
        ulong before = state.Revision;
        state.SetDebugState(false, 9);
        Assert.Equal(before, state.Revision);
        state.RequestPlacementPreview(new(1), BuildingIds.PowerPlant, Vector3.One, BuildingOrientation.North);
        Assert.Equal(before + 1, state.Revision);
        ExpectChange(state.ClearPlacementPreview);

        void ExpectChange(Action change)
        {
            ulong revision = state.Revision;
            change();
            Assert.True(state.Revision > revision);
            revision = state.Revision;
            change();
            Assert.Equal(revision, state.Revision);
        }
    }

    [Theory]
    [InlineData(1280, 720, 96u, 1f)]
    [InlineData(1920, 1080, 96u, 1f)]
    [InlineData(1920, 1080, 96u, 2f)]
    [InlineData(2560, 1080, 96u, 1f)]
    [InlineData(3840, 2160, 192u, 1f)]
    public void ThePausedBannerCoversNoOtherHudRegionAndNotTheMiddleOfTheView(int width, int height, uint dpi, float uiScale)
    {
        GameplayHudLayout layout = GameplayHudLayout.Create(width, height, dpi, uiScale);
        HudRect banner = layout.PausedBannerBounds;
        Assert.False(banner.IsEmpty);
        foreach (HudRect other in new[] { layout.TopStatusBar, layout.AlertStack, layout.Minimap, layout.SecondaryView, layout.OnboardingBounds, layout.GameSpeedBounds })
            Assert.False(banner.Intersects(other));
        Assert.True(banner.Bottom < height * .4f);
    }

    private static PlayerCommandSubmissionReceipt Receipt(ulong id) => new(Session, new(id), PlayerCommandKind.Movement,
        default, new(3), new(4), id, true, default);

    private static PlayerCommandResultReadModel Result(ulong id, PlayerCommandFeedbackState state) =>
        new(Session, new(id), PlayerCommandKind.Movement, state, 1, 0, default, default, new(4));
}
