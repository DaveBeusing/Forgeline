using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class HelipadDisplayTests
{
    private static readonly PlayerId Player = new(1), Enemy = new(2);

    [Fact]
    public void TheBuildMenuNamesTheMissingResearch()
    {
        using var session = new ConveyorReferenceScene.Session(null);
        session.Run(2);
        PlayerActionSnapshot actions = session.Capture().PlayerActions!;
        Assert.Equal("Rotor Flight", Find(actions, BuildingIds.Helipad).MissingTechnology);
        Assert.Equal("Rotor Flight", Find(actions, BuildingIds.FieldHelipad).MissingTechnology);
        Assert.Equal(string.Empty, Find(actions, BuildingIds.Barracks).MissingTechnology);
        Assert.Equal("TECH REQUIRED", State(actions).DisabledReason);

        EntityRegistry entities = session.Match.Simulation.Entities;
        entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(Player, TechnologyCapabilityIds.RotorFlight, TechnologyIds.RotorFlight, session.Match.Simulation.CurrentTick));
        session.Run(2);
        actions = session.Capture().PlayerActions!;
        Assert.Equal(string.Empty, Find(actions, BuildingIds.Helipad).MissingTechnology);
        Assert.False(Find(actions, BuildingIds.Helipad).MissingCapability.IsSpecified);
        Assert.NotEqual("TECH REQUIRED", State(actions).DisabledReason);

        static PlayerConstructionActionReadModel Find(PlayerActionSnapshot actions, BuildingId id) => actions.Construction.Single(item => item.BuildingId == id);
        static PlayerActionDockItemState State(PlayerActionSnapshot actions) => PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Construction,
            actions.Construction.ToList().FindIndex(static item => item.BuildingId == BuildingIds.Helipad), actions);
    }

    [Fact]
    public void APlaceInTheWrongStateOfResearchSaysWhatToDo()
    {
        Assert.Equal("TECH REQUIRED", PlayerActionDockHudModel.ResolvePlacementFailureLabel(BuildingPlacementFailureReason.TechnologyRequired));
        // Every reason has its own text.
        string[] texts = [.. Enum.GetValues<BuildingPlacementFailureReason>().Select(PlayerActionDockHudModel.ResolvePlacementFailureLabel)];
        Assert.Equal(texts.Length, texts.Distinct().Count());
        Assert.DoesNotContain("INVALID", texts);
    }

    [Fact]
    public void TheOwnerReadsWhoIsOnThePadAndWhatItWaitsFor()
    {
        var entities = new EntityRegistry();
        EntityId own = Pad(Player), other = Pad(Enemy), guest = Helicopter(Player, new(HelicopterStep.Service, HelicopterWait.Fuel, own, default, default, true, false, false));
        entities.SetComponent(own, entities.GetComponent<Helipad>(own) with { Occupant = guest });
        EntityId waiting = Helicopter(Player, new(HelicopterStep.Queued, HelicopterWait.Pad, default, default, default, true, false, false));
        Helicopter(Enemy, new(HelicopterStep.Queued, HelicopterWait.Pad, default, default, default, true, false, false));

        HelipadView view = Assert.Single(HelipadText.Capture(entities, Player));
        Assert.Equal((own, 1), (view.Pad, view.Waiting));
        Assert.Equal("HELICOPTER IN SERVICE / NO TAKE-OFF WITHOUT FUEL / 1 WAITING FOR A PAD", HelipadText.Describe(view));
        Assert.Equal("PAD FREE / 1 WAITING FOR A PAD", HelipadText.Describe(Assert.Single(HelipadText.Capture(entities, Enemy))));
        Assert.Equal("IN SERVICE / NO TAKE-OFF WITHOUT FUEL", HelipadText.StatusOf(entities, guest));
        Assert.Equal("WAITS FOR A PAD / PADS TAKEN", HelipadText.StatusOf(entities, waiting));
        entities.SetComponent(waiting, default(Helicopter));
        Assert.Equal(string.Empty, HelipadText.StatusOf(entities, waiting));
        Assert.Equal(string.Empty, HelipadText.StatusOf(entities, other));

        EntityId Pad(PlayerId owner)
        {
            EntityId pad = entities.CreateEntity();
            entities.AddComponent(pad, new Helipad(default, owner, EntityId.Invalid));
            return pad;
        }

        EntityId Helicopter(PlayerId owner, Helicopter state)
        {
            EntityId unit = entities.CreateEntity();
            entities.AddComponent(unit, new ControllableEntity(owner, ControllableEntityCategory.Unit));
            entities.AddComponent(unit, state);
            return unit;
        }
    }

    [Theory]
    [InlineData(VisualReferenceSceneKind.HelipadStates)]
    [InlineData(VisualReferenceSceneKind.FieldHelipadStates)]
    public void TheGalleryShowsAModelForEveryState(VisualReferenceSceneKind kind)
    {
        BuildingId building = kind == VisualReferenceSceneKind.HelipadStates ? BuildingIds.Helipad : BuildingIds.FieldHelipad;
        VisualReferenceScene scene = VisualReferenceScene.Create(kind, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()), includeHiddenEnemy: false);
        BuildingFeaturePresentationMetadata[] shown = [.. scene.Snapshot.Instances.ToArray().Select(static item => item.BuildingFeature).Where(item => item.Building == building)];
        Assert.Equal(8, shown.Select(static item => item.State).Distinct().Count());
        // Attached parts come on top of the finished building, so it is enough that each state has something of its own.
        Assert.Equal(8, shown.DistinctBy(static item => item.State).Select(static item => (BuildingPresentationCatalog.ResolveMeshAssetId(item, BuildingAssetLod.Lod0), BuildingPresentationCatalog.ResolveStateAttachmentAssetId(item))).Distinct().Count());
        Assert.All(shown, item => Assert.Contains(building == BuildingIds.Helipad ? "directorate.helipad" : "directorate.field_helipad", BuildingPresentationCatalog.ResolveMeshAssetId(item, BuildingAssetLod.Lod0), StringComparison.Ordinal));
    }

    [Fact]
    public void TheReferenceSceneShowsBothPadsReady()
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.Helipads, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));
        BuildingFeaturePresentationMetadata[] pads = [.. scene.Snapshot.Instances.ToArray().Select(static item => item.BuildingFeature).Where(static item => item.Building == BuildingIds.Helipad || item.Building == BuildingIds.FieldHelipad)];
        Assert.Equal(2, pads.Length);
        Assert.All(pads, static pad => Assert.True(pad.State is BuildingPresentationState.Operational or BuildingPresentationState.Idle, $"{pad.State}"));
        Assert.Equal(2, scene.Snapshot.Helipads.Count);
        Assert.All(scene.Snapshot.Helipads, static pad => Assert.Equal("PAD FREE", HelipadText.Describe(pad)));
    }
}
