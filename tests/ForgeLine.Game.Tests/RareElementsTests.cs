using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>Rare Elements go the way of every other raw resource, from the field to the Command Core.</summary>
public sealed class RareElementsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ATruckBringsRareElementsToTheCommandCoreAndASavedMatchGoesOn()
    {
        var settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 4133, composition: ScenarioRegistry.Default.Resolve(SettledBattlefields.FieldsSplitBasinKey)) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) };
        using var match = MatchRuntime.Create(settings, Token);
        var player = new PlayerId(1);
        var core = match.GetBase(player);
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity);
        match.Simulation.RegisterTickObserver(gateway);
        BattlefieldResourceDepositDefinition deposit = match.Battlefield.Resources.First(static item => item.ResourceId == ResourceIds.RareElements);
        Vector3 yard = match.Battlefield.Sites.Where(static site => ProceduralStrategicLayoutGenerator.IsField(site)).MinBy(site => Vector3.Distance(site.Position, deposit.Center)).Position;
        Build(BuildingIds.PowerPlant, yard);
        Build(BuildingIds.Extractor, deposit.Center);
        Assert.True(ConveyorSimulationSystem.Eligible(ResourceIds.RareElements));
        Assert.Equal(0, match.Inventories.GetQuantity(core.StartingInventory, ResourceIds.RareElements));
        var policy = PlayerActionRequest.SetStockPolicy(core.CommandCore, ResourceIds.RareElements, 50, 50, 50, LogisticsStockPriority.High, true);
        Assert.True(PlayerActionRequestDispatcher.TryDispatch(policy, player, gateway, match.Simulation.CurrentTick, out var receipt) && receipt.Accepted);
        Assert.True(match.RunUntil(runtime => runtime.Inventories.GetQuantity(core.StartingInventory, ResourceIds.RareElements) > 0, 12_000, Token));

        var save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(match)));
        var replay = MatchPersistenceSerializer.DeserializeReplay(MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(match)));
        using var restored = MatchPersistenceService.Restore(save);
        using var playback = MatchPersistenceService.PlayReplay(replay);
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(playback).ComputeSha256());

        EntityId Build(BuildingId id, Vector3 middle)
        {
            for (int x = -16; x <= 16; x += 2)
                for (int z = -16; z <= 16; z += 2)
                {
                    var placed = match.Services.BuildingPlacement.Evaluate(match.Simulation.Entities, player, id, middle + new Vector3(x, 0, z), BuildingOrientation.North, playerGrid: true);
                    if (!placed.IsValid) continue;
                    Assert.True(gateway.SubmitBuild(player, id, placed.GroundPosition, BuildingOrientation.North, core.CommandCore, match.Simulation.CurrentTick).Accepted);
                    EntityId? made = null;
                    Assert.True(match.RunUntil(_ => (made = Find(id)) is not null, 2_000, Token));
                    return made!.Value;
                }
            throw new InvalidOperationException($"No room for {id}.");
        }

        EntityId? Find(BuildingId id)
        {
            foreach (EntityId entity in match.Simulation.Entities.Query<CompletedBuilding>())
                if (match.Simulation.Entities.GetComponent<CompletedBuilding>(entity) is var building && building.Owner == player && building.BuildingId == id) return entity;
            return null;
        }
    }
}
