using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Presentation.Squads;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class StrongholdTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void EverySquadOfEveryHouseHasWindowsOfItsOwn()
    {
        using MatchRuntime match = Town();
        var seen = new HashSet<string>();
        foreach (int index in match.Services.Garrisons.Houses.Order())
        {
            SettlementObject item = match.Battlefield.Settlement.Objects[index];
            string name = SettlementCatalog.Models[item.Model].Name;
            if (!match.Services.Garrisons.TryDescribe(match.Simulation.Entities, GarrisonPlace.OfHouse(index), out Stronghold home) || !seen.Add(name)) continue;
            SolidBox walls = home.Walls;
            float scale = item.ScalePermille * .001f, yaw = SquadMovement.YawOf(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(walls.Ahead.X, walls.Ahead.Y)));
            var taken = new HashSet<Vector3>();
            for (int slot = 0; slot < home.Capacity; slot++)
            {
                var squad = new Vector3(walls.Middle.X, walls.Bottom + 2.5f + home.StoreyOf(slot) * Stronghold.StoreyMeters, walls.Middle.Y);
                SquadPost[] all = SquadPosts.Of(HouseWindows.Of(name), scale, home, slot, squad);
                Assert.All(all, post => Assert.True(MathF.Abs(walls.ToPlan(new(post.Feet.X, post.Feet.Z)).X) <= walls.Half.X + .2f &&
                    MathF.Abs(walls.ToPlan(new(post.Feet.X, post.Feet.Z)).Y) <= walls.Half.Y + .2f && post.Feet.Y > walls.Bottom && post.Feet.Y < walls.Top, name));
                // No other squad of the house looks out of the same window.
                Assert.All(all, post => Assert.True(taken.Add(post.Feet), $"{name} {slot}"));
                SquadPost[] watching = SquadPosts.Choose(all, squad, null), aiming = SquadPosts.Choose(all, squad, yaw);
                Assert.NotEqual(0, watching[0].Number);
                Assert.Equal(watching.Count(post => post.Number != 0), watching.Where(post => post.Number != 0).Distinct().Count());
                if (all.Any(post => Vector2.Dot(post.Out, walls.Ahead) > .9f)) Assert.True(Vector2.Dot(aiming[0].Out, walls.Ahead) > .9f, name);
            }
        }
        Assert.True(seen.Count > 20);
        Assert.Contains(seen, name => HouseWindows.Of(name)?.Roof is not null);
    }

    [Fact]
    public void SoldiersStandAtWindowsAndOnlyIdentifiedOnesAreShownToTheEnemy()
    {
        using MatchRuntime match = Town();
        PresentationSnapshotBuffer own = Watch(match, Blue), foreign = Watch(match, Red);
        EntityRegistry entities = match.Simulation.Entities;
        (GarrisonPlace place, Stronghold home) = match.Services.Garrisons.Houses.Order().Select(house =>
            (GarrisonPlace.OfHouse(house), match.Services.Garrisons.TryDescribe(entities, GarrisonPlace.OfHouse(house), out Stronghold found) ? found : default))
            .First(item => item.Item2.Capacity >= 3);
        EntityId squad = Unit(match, home.Door + home.Outward * 3, Blue);
        entities.AddComponent(squad, new GarrisonOrder(place, Blue, match.Simulation.CurrentTick, default, default));
        match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        Assert.True(entities.HasComponent<Garrison>(squad));

        PresentationSnapshot view = Read(own);
        SquadSoldiers soldiers = Find(view, squad)!.Value.MechanicalPose.Infantry.Soldiers!;
        Assert.All(soldiers.All.ToArray(), soldier => Assert.True(soldier.IsPresent && soldier.Post > 0));
        Assert.InRange(soldiers.Reach, 1, 40);
        StrongholdOccupants inside = Assert.Single(view.Strongholds.Occupied);
        Assert.Equal((place, 1, 0), (inside.View.Place, inside.Own, inside.Enemies));
        Assert.Equal($"SQUADS 1/{home.Capacity}", StrongholdSnapshot.Caption(inside, false));
        Assert.Equal($"ENTER 1/{home.Capacity}", StrongholdSnapshot.Caption(inside, true));
        // The other side does not know that anybody is there.
        Assert.Null(Find(Read(foreign), squad));
        Assert.Empty(Read(foreign).Strongholds.Occupied);

        // Whoever falls inside does not lie in the air.
        HealthState health = entities.GetComponent<HealthState>(squad);
        entities.SetComponent(squad, new HealthState(health.Maximum * .5, health.Maximum));
        entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
        EntityId scout = Unit(match, home.Door + home.Outward * 30, Red);
        entities.SetComponent(scout, new FirePolicyState(FirePolicy.HoldFire));
        match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        view = Read(own);
        Assert.Equal(2, Find(view, squad)!.Value.MechanicalPose.Infantry.Soldiers!.All.ToArray().Count(soldier => soldier.IsPresent));
        Assert.DoesNotContain(view.Instances.ToArray(), item => item.UnitFeature.Unit == UnitIds.RifleSquad && item.Selectable.Category == ControllableEntityCategory.None);
        inside = Assert.Single(Read(foreign).Strongholds.Occupied);
        Assert.Equal((0, 1, "ENEMY SQUADS 1"), (inside.Own, inside.Enemies, StrongholdSnapshot.Caption(inside, true)));
        Assert.NotNull(Find(Read(foreign), squad));

        // Outside they walk again.
        Assert.True(match.Simulation.Entities.HasComponent<Garrison>(squad));
        Vector2 away = home.Door + home.Outward * 20;
        match.Simulation.Entities.AddComponent(squad, new MovementOrder(Blue, new(away.X, 0, away.Y), match.Simulation.CurrentTick, match.Simulation.CurrentTick));
        match.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
        soldiers = Find(Read(own), squad)!.Value.MechanicalPose.Infantry.Soldiers!;
        Assert.Equal(0, soldiers.Reach);
        Assert.All(soldiers.All.ToArray(), soldier => Assert.Equal(0, soldier.Post));
        Assert.Empty(Read(own).Strongholds.Occupied);
    }

    [Fact]
    public void ThePlayerSeesWhatAnAssaultPromisesAndThatTheyFightInside()
    {
        using MatchRuntime match = Town();
        PresentationSnapshotBuffer own = Watch(match, Blue);
        EntityRegistry entities = match.Simulation.Entities;
        (GarrisonPlace place, Stronghold home) = match.Services.Garrisons.Houses.Order().Select(house =>
            (GarrisonPlace.OfHouse(house), match.Services.Garrisons.TryDescribe(entities, GarrisonPlace.OfHouse(house), out Stronghold found) ? found : default))
            .First(item => item.Item2.Capacity >= 3);
        EntityId defender = Unit(match, home.Door + home.Outward * 3, Red);
        entities.AddComponent(defender, new GarrisonOrder(place, Red, match.Simulation.CurrentTick, default, default));
        match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        EntityId[] squads = [.. Enumerable.Range(0, 3).Select(i => Unit(match, home.Door + home.Outward * (12 + 3 * i), Blue))];
        foreach (EntityId unit in (EntityId[])[defender, .. squads]) entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);

        StrongholdSnapshot strongholds = Read(own).Strongholds;
        StrongholdOccupants inside = Assert.Single(strongholds.Occupied);
        AssaultOutlook one = strongholds.ExpectAssault(inside.View, squads[..1])!.Value, all = strongholds.ExpectAssault(inside.View, squads)!.Value;
        Assert.True(all.Chance > .9 && one.Chance is > .2 and < .7 && one.MayBeMore);
        Assert.Equal($"ASSAULT FAVOURABLE {all.Chance * 100:0} %, MAY BE MORE", StrongholdSnapshot.Caption(inside, true, all));
        Assert.Equal("ASSAULT RISKY 20 %", StrongholdSnapshot.Caption(inside, true, new(.2, false)));
        Assert.Equal("ENEMY SQUADS 1", StrongholdSnapshot.Caption(inside, false));
        Assert.Null(strongholds.ExpectAssault(inside.View, [defender]));
        Assert.Null(strongholds.ExpectAssault(strongholds.Places.First(view => view.Place != place), squads));
        // A suppressed squad inside makes it easier.
        entities.SetComponent(defender, new SuppressionState(1, SuppressionLevel.Pinned, match.Simulation.CurrentTick, match.Simulation.CurrentTick));
        match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.True(Read(own).Strongholds.ExpectAssault(inside.View, squads[..1])!.Value.Chance > one.Chance + .1);

        entities.AddComponent(squads[0], new GarrisonOrder(place, Blue, match.Simulation.CurrentTick, default, default) { Assault = true });
        var effects = new HashSet<VfxEffectKind>();
        for (int tick = 0; tick < 400 && effects.Count < 2; tick++)
        {
            match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
            if (!entities.HasComponent<CloseCombat>(defender)) continue;
            Assert.Equal("FIGHT INSIDE", StrongholdSnapshot.Caption(Assert.Single(Read(own).Strongholds.Occupied), true));
            foreach (RenderInstance instance in Read(own).Instances.ToArray())
                if (instance.VfxFeature.IsSpecified && instance.VfxFeature.Kind is VfxEffectKind.ExplosionSmall or VfxEffectKind.MuzzleInfantry) effects.Add(instance.VfxFeature.Kind);
        }
        Assert.Equal(2, effects.Count);
    }

    [Fact]
    public void TheSceneOfTheAssaultShowsTheOutlook() =>
        Assert.Contains(GarrisonReferenceScene.Create(null, VisualReferenceSceneKind.AssaultedHouse).Overlay!.Draw.Labels,
            label => label.Text.StartsWith("ASSAULT ", StringComparison.Ordinal));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void ARightClickOnAHouseSendsInfantryInside(bool infantry, bool control, bool enters)
    {
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = Vector3.Zero, InitialDistance = 120 });
        var walls = new SolidBox(new(0, 0), Vector2.UnitX, new(8, 6), 0, 9);
        var view = new StrongholdView(GarrisonPlace.OfHouse(7), new(walls, new(0, 6), new(0, 1), 2, 2));
        var unit = new EntityId(5, 1);
        var instance = new RenderInstance(unit, new RenderTransform(new(60, 0, 0), Quaternion.Identity, Vector3.One), new RenderMeshHandle(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, 1,
            new(Blue, ControllableEntityCategory.Unit, true), UnitFeature: new(infantry ? UnitIds.RifleSquad : UnitIds.MainBattleTank, UnitPresentationDamageState.Intact, 0));
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new PresentationSnapshot(new(1), TimeSpan.FromMilliseconds(50), 1, [instance]) { Strongholds = new([view], []) });
        Assert.True(world.Update(buffer));
        var controller = new RtsSelectionController(new SelectionFilter(Blue, ControllableEntityCategory.Unit));
        controller.Selection.Add(unit);
        var input = new InputState();
        ScreenProjection roof = camera.WorldToScreen(new(0, 9, 0), 1600, 900);
        int x = (int)roof.Position.X, y = (int)roof.Position.Y;
        if (control) input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.LeftControl));
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.Equal(infantry ? view : null, controller.HoveredStronghold);
        input.BeginFrame();
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.True(controller.TryTakeMovementRequest(out MovementOrderRequest request));
        Assert.Equal(enters ? view.Place : null, request.Shape?.Enter);
        if (enters) Assert.Equal(new(0, 0, 14), request.WorldTarget);
        Assert.True(request.Shape?.Assault != true);

        // With a known enemy inside the same click is an assault.
        buffer.Publish(new PresentationSnapshot(new(2), TimeSpan.FromMilliseconds(50), 1, [instance]) { Strongholds = new([view], [new(view, 0, 1)]) });
        Assert.True(world.Update(buffer));
        input.BeginFrame();
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        input.BeginFrame();
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.True(controller.TryTakeMovementRequest(out request));
        Assert.Equal(enters, request.Shape?.Assault == true);
    }

    private static MatchRuntime Town() => MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026,
        composition: ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey)) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);

    private static PresentationSnapshotBuffer Watch(MatchRuntime match, PlayerId player)
    {
        var snapshots = new PresentationSnapshotBuffer();
        match.Simulation.AttachTickObserver(new PresentationExtractor(snapshots, new PresentationExtractionContext(match, player, new PresentationInteractionState(),
            new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity))));
        return snapshots;
    }

    private static PresentationSnapshot Read(PresentationSnapshotBuffer snapshots)
    {
        Assert.True(snapshots.TryReadLatest(out PresentationSnapshot? snapshot));
        return snapshot!;
    }

    private static RenderInstance? Find(PresentationSnapshot snapshot, EntityId entity)
    {
        foreach (RenderInstance instance in snapshot.Instances.ToArray()) if (instance.Entity == entity) return instance;
        return null;
    }

    private static EntityId Unit(MatchRuntime match, Vector2 place, PlayerId owner)
    {
        Assert.True(match.Terrain.TrySampleHeight(place.X, place.Y, out float height));
        return match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.RifleSquad], new(place.X, height, place.Y), owner);
    }
}
