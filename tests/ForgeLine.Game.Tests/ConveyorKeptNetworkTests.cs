using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class ConveyorKeptNetworkTests
{
    [Fact]
    public void AKeptNetworkMovesTheSameCargoAsOneThatIsBuiltAgainInEveryTick()
    {
        string kept = Play(forget: false), again = Play(forget: true);
        Assert.Equal(again, kept);
        // The line really carried cargo and was really interrupted.
        Assert.Contains(nameof(ConveyorLinkStatus.Flowing), kept, StringComparison.Ordinal);
        Assert.Contains(nameof(ConveyorLinkStatus.Destroyed), kept, StringComparison.Ordinal);
        Assert.Contains(nameof(ConveyorLinkStatus.Disconnected), kept, StringComparison.Ordinal);
    }

    private static string Play(bool forget)
    {
        var fixture = new ConveyorTestFixture();
        var history = new List<string>();
        EntityId source = fixture.AddStorage(new Vector3(41, 0, 80)), destination = fixture.AddStorage(new Vector3(103, 0, 80));
        EntityId[] line = fixture.Connect(source, destination);
        foreach (ResourceId resource in ConveyorSimulationSystem.EligibleResources) fixture.Give(source, resource, 90.125);
        Run(25);
        EntityId middle = line[line.Length / 2];
        HealthState whole = fixture.Entities.GetComponent<HealthState>(middle);
        fixture.Entities.SetComponent(middle, new HealthState(0, whole.Maximum));
        Run(10);
        fixture.Entities.SetComponent(middle, whole);
        fixture.SetPower(line[1], .5);
        Run(10);
        // A second line, and a building that loses its ports.
        EntityId otherSource = fixture.AddStorage(new Vector3(41, 0, 160)), otherDestination = fixture.AddStorage(new Vector3(103, 0, 160));
        fixture.Connect(otherSource, otherDestination);
        fixture.Give(otherSource, ResourceIds.Steel, 200);
        Run(10);
        HealthState building = fixture.Entities.GetComponent<HealthState>(destination);
        fixture.Entities.SetComponent(destination, new HealthState(0, building.Maximum));
        Run(10);
        fixture.Entities.SetComponent(destination, building);
        Run(20);
        return string.Join('\n', history);

        void Run(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                if (forget) fixture.Conveyor.ForgetNetwork();
                fixture.Step();
                foreach (EntityId piece in fixture.Carriers)
                {
                    Assert.True(fixture.Conveyor.TryGetObservation(piece, out ConveyorFlowObservation observation));
                    history.Add($"{piece} {fixture.Flow(piece)} {observation} {fixture.Inventories.GetTotalQuantity(fixture.Buffer(piece)):R}");
                }
                foreach (EntityId storage in new[] { source, destination })
                    history.Add(string.Join(' ', ConveyorSimulationSystem.EligibleResources.Select(resource => fixture.Stock(storage, resource).ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
            }
        }
    }
}
