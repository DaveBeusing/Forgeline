using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ArmouredCarrierViewTests
{
    private const int Fast = 17, Careful = 19;
    private static readonly PlayerId Blue = new(1);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheAdvanceSettingIsOfferedForVehiclesWithSideDoors(bool offered)
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: match.Intelligence, weapons: match.Services.Weapons, artilleryWeapons: match.Services.ArtilleryWeapons);
        match.Simulation.RegisterTickObserver(gateway);
        Vector3 place = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position + new Vector3(0, 0, 40);
        Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
        EntityId vehicle = match.UnitFactory.Create(match.Services.UnitDefinitions[offered ? UnitIds.ArmouredCarrier : UnitIds.InfantryFightingVehicle], place, Blue);
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([vehicle]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        match.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot now));
        foreach (int item in (int[])[Fast, Careful])
        {
            PlayerActionDockItemState state = PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, now.PlayerActions!);
            Assert.Equal((offered, offered ? "" : "NO INFANTRY"), (state.CanActivate, state.DisabledReason));
            Assert.Equal(offered ? 1 : 0, now.PlayerActions!.Tactical!.EligibleCount(item));
        }
        if (!offered) return;

        Assert.True(PlayerActionRequestDispatcher.TryDispatch(PlayerActionRequest.SetAdvance([vehicle], AdvanceBehaviour.Careful), Blue, gateway, match.Simulation.CurrentTick, out PlayerCommandSubmissionReceipt receipt));
        Assert.True(receipt.Accepted);
        match.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        Assert.Equal(AdvanceBehaviour.Careful, CoverAdvanceSystem.BehaviourOf(entities, vehicle));
    }
}
