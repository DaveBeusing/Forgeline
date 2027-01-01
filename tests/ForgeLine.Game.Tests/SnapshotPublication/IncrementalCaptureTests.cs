using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests.SnapshotPublication;

/// <summary>Captures that keep what did not change have to give the same answer as captures that start from nothing.</summary>
public sealed class IncrementalCaptureTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ABeltNetworkIsTheSameWhetherItWasFollowedOrCapturedOnce(int seed)
    {
        var random = new Random(seed);
        int cargoRows = 0, accepted = 0;
        var fixture = new ConveyorTestFixture();
        EntityId source = fixture.AddStorage(new(24, 0, 48)), destination = fixture.AddStorage(new(78, 0, 48));
        fixture.Give(source, ResourceIds.Steel, 400);
        var followed = new ConveyorNetworkCapture(fixture.Player);
        Compare();
        List<EntityId> pieces = [.. fixture.Connect(source, destination)];
        for (int step = 0; step < 400; step++)
        {
            switch (random.Next(12))
            {
                case 0:
                    if (pieces.Count > 3 && Remove(pieces[random.Next(pieces.Count)])) accepted++;
                    break;
                case 1:
                    EntityId hurt = fixture.Pieces[random.Next(fixture.Pieces.Length)];
                    fixture.Entities.SetComponent(hurt, new Combat.HealthState(random.Next(0, 101), 100));
                    break;
                case 2:
                    EntityId building = random.Next(2) == 0 ? source : destination;
                    fixture.Entities.SetComponent(building, new Combat.HealthState(random.Next(0, 3) * 500, 1_000));
                    break;
                case 3: fixture.Give(source, ResourceIds.Steel, 5); break;
                default: fixture.Step(random.Next(1, 4)); break;
            }
            pieces = [.. fixture.Pieces];
            Compare();
        }
        Assert.InRange(accepted, 1, 400);
        Assert.InRange(cargoRows, 1, int.MaxValue);

        // Cargo on the belt returns to the payer, so the fixed price check of the fixture does not fit here.
        bool Remove(EntityId target)
        {
            ConveyorPlacement placement = fixture.Entities.GetComponent<ConveyorPiece>(target).Placement;
            var command = new ConveyorConstructionCommand(fixture.Construction, fixture.Player,
                new(ConveyorEdit.Remove, placement.Module, placement.Pivot, placement.Pivot, placement.Orientation, placement.Tier, true, Target: target),
                fixture.Payer, fixture.Simulation.CurrentTick);
            fixture.Simulation.SubmitCommand(command, new SimulationTick(fixture.Simulation.CurrentTick.Value + 1));
            fixture.Step();
            return command.Accepted;
        }

        void Compare()
        {
            followed.Update(fixture.Entities, fixture.Inventories);
            var once = new ConveyorNetworkCapture(fixture.Player);
            once.Update(fixture.Entities, fixture.Inventories);
            Assert.Equal(once.Ports, followed.Ports);
            Assert.Equal(once.Pieces.Select(Text), followed.Pieces.Select(Text));
            foreach (ConveyorOwnedPiece piece in once.Pieces)
            {
                Assert.True(followed.TryGetStatus(piece.Entity, out ConveyorLinkStatus status));
                Assert.Equal(piece.Status, status);
            }
        }

        string Text(ConveyorOwnedPiece piece)
        {
            string cargo = string.Join(',', piece.Cargo ?? []);
            if (cargo.Length > 0) cargoRows++;
            return (piece with { Cargo = null }) + cargo;
        }
    }

    [Fact]
    public void ABeltNetworkWithoutChangesHandsOutTheSameLists()
    {
        var fixture = new ConveyorTestFixture();
        fixture.Connect(fixture.AddStorage(new(24, 0, 48)), fixture.AddStorage(new(78, 0, 48)));
        var capture = new ConveyorNetworkCapture(fixture.Player);
        capture.Update(fixture.Entities, fixture.Inventories);
        IReadOnlyList<ConveyorOwnedPiece> pieces = capture.Pieces;
        IReadOnlyList<ConveyorBuildingPort> ports = capture.Ports;
        Assert.NotEmpty(pieces);
        capture.Update(fixture.Entities, fixture.Inventories);
        Assert.Same(pieces, capture.Pieces);
        Assert.Same(ports, capture.Ports);

        ConveyorOwnedPiece[] before = [.. pieces];
        int support = Array.FindIndex(before, piece => piece.Flow is null);
        fixture.Entities.SetComponent(before[support].Entity, new Combat.HealthState(10, 100));
        capture.Update(fixture.Entities, fixture.Inventories);
        Assert.NotSame(pieces, capture.Pieces);
        Assert.Equal(ConveyorLinkStatus.Critical, capture.Pieces[support].Status);
        Assert.Equal(before, pieces);
    }

    [Fact]
    public void SharedVisibilityCellsFollowEveryDiscoveryAndLoss()
    {
        var random = new Random(5);
        var faction = new FactionId(1);
        var store = new FactionIntelligenceStore();
        var bounds = new AxisAlignedBounds(new(-200, -10, -100), new(300, 10, 250));
        FactionIntelligenceSnapshot? last = null;
        int shared = 0;
        for (uint tick = 1; tick <= 300; tick++)
        {
            store.BeginTick(new(tick));
            // Two of three ticks look at the same place again.
            var place = new Random((int)tick / 3);
            store.MarkVisibleCircle(faction, new(place.Next(-250, 350), 0, place.Next(-150, 300)), place.Next(10, 80));
            FactionIntelligenceSnapshot now = store.Capture(faction, random.Next(20) == 0
                ? new(new(-50, -10, -50), new(50, 10, 50)) : bounds);
            foreach (VisibilityCellSnapshot cell in now.Cells) Assert.Equal(store.GetTerrainState(faction, cell.Cell), cell.State);
            if (last is not null && now.Cells.SequenceEqual(last.Cells)) shared++;
            last = now;
        }
        Assert.InRange(shared, 100, 299);
    }

    [Fact]
    public void ACaptureShowsEveryCellOfItsAreaWhereverItsBordersFall()
    {
        var random = new Random(8);
        var faction = new FactionId(1);
        for (int round = 0; round < 200; round++)
        {
            var store = new FactionIntelligenceStore();
            store.BeginTick(new(1));
            for (int circle = 0; circle < 4; circle++) store.MarkVisibleCircle(faction, new(random.Next(-900, 900), 0, random.Next(-900, 900)), random.Next(10, 700));
            store.BeginTick(new(2));
            store.MarkVisibleCircle(faction, new(random.Next(-900, 900), 0, random.Next(-900, 900)), random.Next(10, 700));
            var minimum = new Vector3(random.Next(-1000, 500), -10, random.Next(-1000, 500));
            FactionIntelligenceSnapshot shown = store.Capture(faction, new AxisAlignedBounds(minimum, minimum + new Vector3(random.Next(1, 900), 20, random.Next(1, 900))));
            Assert.NotEmpty(shown.Cells);
            foreach (VisibilityCellSnapshot cell in shown.Cells) Assert.Equal(store.GetTerrainState(faction, cell.Cell), cell.State);
        }
    }

    [Fact]
    public void EveryInventoryOperationChangesTheRevision()
    {
        var store = new InventoryStore();
        InventoryId first = store.CreateInventory(new(100)), second = store.CreateInventory(new(100));
        ulong before = store.GetRevision(first), other = store.GetRevision(second);
        Changes(() => store.Add(first, ResourceIds.Steel, 50));
        Changes(() => store.Reserve(first, ResourceIds.Steel, 20));
        Changes(() => store.ReleaseReservation(first, ResourceIds.Steel, 5));
        Changes(() => store.ConsumeReserved(first, ResourceIds.Steel, 15));
        Changes(() => store.Remove(first, ResourceIds.Steel, 5));
        Assert.Equal(other, store.GetRevision(second));
        Changes(() => store.Transfer(first, second, ResourceIds.Steel, 10));
        Assert.NotEqual(other, store.GetRevision(second));
        Assert.False(store.Remove(first, ResourceIds.Steel, 1_000).Succeeded);
        Assert.Equal(before, store.GetRevision(first));

        void Changes(Func<InventoryOperationResult> operation)
        {
            Assert.True(operation().Succeeded);
            Assert.NotEqual(before, store.GetRevision(first));
            before = store.GetRevision(first);
        }
    }
}
