using System.Numerics;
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

public sealed class AirLiftViewTests
{
    private const int Land = 41, Rope = 42, PickUp = 43, PressOn = 44, BreakOff = 45;
    private static readonly PlayerId Blue = new(1);

    [Fact]
    public void OrdersShowTheirPlaceBeforeTheClickAndTheHelicopterTakesIt()
    {
        using var scene = new Scene();
        EntityId first = scene.Unit(UnitIds.TransportHelicopter, new(0, 0, 30)), second = scene.Unit(UnitIds.TransportHelicopter, new(30, 0, 30)), tank = scene.Unit(UnitIds.MainBattleTank, new(0, 0, 60));
        EntityId squad = scene.Unit(UnitIds.RifleSquad, new(-14, 0, 30));
        scene.Interaction.SetSelection([tank]);
        Assert.Equal((false, "NO TRANSPORT HELICOPTER"), scene.Button(Land));
        scene.Interaction.SetSelection([first, second]);
        Assert.True(scene.Button(Land).Enabled);
        Assert.Equal((false, "NOBODY INSIDE"), scene.Button(Rope));
        Assert.True(scene.Button(PickUp).Enabled);
        Assert.Equal((false, "ALREADY SET"), scene.Button(BreakOff));
        scene.Send(PlayerActionRequest.SetLiftRisk([first, second], pressesOn: true));
        Assert.Equal((false, "ALREADY SET"), scene.Button(PressOn));
        Assert.True(scene.Button(BreakOff).Enabled);

        Vector3 goal = scene.Ground(scene.Home + new Vector3(80, 0, 90));
        PresentationSnapshot snapshot = scene.Snapshot();
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = goal, InitialDistance = 60 });
        Vector2 point = camera.WorldToScreen(goal, 1600, 900).Position;
        var targeting = new RtsTacticalTargetingController();
        targeting.Begin(PlayerActionRequest.BeginLiftTargeting([first, second], LiftTask.Land), snapshot.SessionId);
        Assert.Equal(TacticalTargetingMode.Land, targeting.Mode);
        var input = new InputState();
        input.Apply(PlatformInputEvent.PointerMoved((int)point.X, (int)point.Y));
        targeting.Update(input, camera, scene.Match.Terrain, snapshot, 1600, 900, FormationTemplate.Compact);
        Assert.Null(snapshot.Lift);
        scene.Interaction.SetLiftPreview(LiftPreview.For(targeting.CreateView(snapshot)));
        scene.Match.Simulation.AdvanceOneTick();
        LiftPreview preview = scene.Snapshot().Lift!;
        Assert.Equal(2, preview.Choices.Count);
        Assert.All(preview.Choices, choice => Assert.True(choice.Place.HasValue && !choice.IsDangerous && choice.HoverHeight is null));
        Assert.True(Vector3.Distance(preview.Choices[0].Place!.Value, preview.Choices[1].Place!.Value) >= preview.Choices[0].Room * 2 - .1f);
        var draw = new DebugDraw { Enabled = true };
        preview.Draw(draw);
        Assert.NotEmpty(draw.Lines.ToArray());

        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)point.X, (int)point.Y));
        targeting.Update(input, camera, scene.Match.Terrain, snapshot, 1600, 900, FormationTemplate.Compact);
        Assert.True(targeting.TryTakeRequest(out PlayerActionRequest request));
        Assert.Equal((PlayerActionRequestKind.SubmitLift, LiftTask.Land), (request.Kind, request.Lift));
        Assert.Null(LiftPreview.For(targeting.CreateView(snapshot)));
        scene.Interaction.SetLiftPreview(null);
        scene.Send(request);
        scene.Match.Simulation.RunTicks(5, TestContext.Current.CancellationToken);
        Assert.Null(scene.Snapshot().Lift);
        foreach (LiftChoice choice in preview.Choices) Assert.Equal(choice.Place, scene.Entities.GetComponent<LiftOrder>(choice.Unit).Place);
        SelectedUnitOrderView[] shown = scene.Snapshot().SelectedOrders!.Orders.ToArray();
        Assert.All(shown, view => Assert.Equal((SelectedUnitOrderKind.Lift, "LAND / ON ITS WAY"), (view.Kind, view.Status)));
        Assert.True(scene.Entities.IsAlive(squad));
    }

    [Fact]
    public void SoldiersSlideDownTheRopesOneAfterTheOther()
    {
        using var scene = new Scene();
        EntityId lifter = scene.Unit(UnitIds.TransportHelicopter, new(0, 0, 30)), squad = scene.Unit(UnitIds.RifleSquad, new(-14, 0, 30));
        scene.Interaction.SetSelection([lifter, squad]);
        scene.Send(PlayerActionRequest.BoardVehicles([lifter, squad]));
        scene.Until(() => scene.Entities.HasComponent<Passenger>(squad), 60);
        Assert.True(scene.Button(Rope).Enabled);
        scene.Send(PlayerActionRequest.SubmitLift([lifter], LiftTask.Rope, scene.Ground(scene.Home + new Vector3(70, 0, 90))));
        float longest = 0;
        scene.Until(() =>
        {
            if (scene.Find(lifter) is { } up) longest = MathF.Max(longest, up.UnitFeature.RopeMeters);
            return !scene.Entities.HasComponent<Passenger>(squad);
        }, 90);

        // The squad is on the ground at once, and its soldiers follow on the ropes.
        float top = 0;
        int onRopes = 0, together = 0;
        for (int tick = 0; tick < 160; tick++)
        {
            scene.Match.Simulation.AdvanceOneTick();
            if (scene.Find(lifter) is { } up) longest = MathF.Max(longest, up.UnitFeature.RopeMeters);
            if (scene.Find(squad) is not { } view || view.MechanicalPose.Infantry.Soldiers is not { } soldiers) continue;
            Soldier[] present = [.. soldiers.All.ToArray().Where(soldier => soldier.IsPresent)];
            if (soldiers.OnRopes)
            {
                onRopes++;
                top = MathF.Max(top, present.Max(soldier => soldier.Rise));
                Assert.True(soldiers.Reach >= present.Max(soldier => soldier.Rise));
                if (present.Length > 1 && present.Max(soldier => soldier.Rise) - present.Min(soldier => soldier.Rise) > 2) together++;
            }
            else if (present.Length == SquadSoldiers.Count) Assert.All(present, soldier => Assert.InRange(soldier.Rise, -2, 2));
        }

        Assert.InRange(longest, AirLiftRules.RopeMeters - 3, AirLiftRules.RopeMeters + 3);
        Assert.InRange(top, AirLiftRules.RopeMeters - 6, AirLiftRules.RopeMeters + 2);
        Assert.InRange(onRopes, 40, 110);
        Assert.True(together > 10);
        Assert.False(scene.Find(squad)!.Value.MechanicalPose.Infantry.Soldiers!.OnRopes);
        Assert.Equal(0, scene.Find(lifter)?.UnitFeature.RopeMeters ?? 0);
    }

    [Theory]
    [InlineData(VisualReferenceSceneKind.HelicopterLanding, 2)]
    [InlineData(VisualReferenceSceneKind.HelicopterRopes, 2)]
    [InlineData(VisualReferenceSceneKind.HelicopterPlaces, 3)]
    public void ScenesShowTheOrdersOfAMatch(VisualReferenceSceneKind kind, int helicopters)
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(kind, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));
        RenderInstance[] flyers = [.. scene.Snapshot.Instances.ToArray().Where(static item => item.UnitFeature.Unit == UnitIds.TransportHelicopter)];
        Assert.Equal(helicopters, flyers.Length);
        Assert.All(flyers, item => Assert.Equal(kind == VisualReferenceSceneKind.HelicopterRopes, item.UnitFeature.RopeMeters > 20));
        SquadSoldiers[] squads = [.. scene.Snapshot.Instances.ToArray().Select(static item => item.MechanicalPose.Infantry.Soldiers).OfType<SquadSoldiers>()];
        Assert.Equal(kind == VisualReferenceSceneKind.HelicopterRopes, squads.Any(static squad => squad.OnRopes));
        Assert.Equal(kind == VisualReferenceSceneKind.HelicopterPlaces, scene.Overlay is not null);
    }

    [Fact]
    public void FlaresOfAnAircraftAreSeenOnce()
    {
        using var scene = new Scene();
        EntityId lifter = scene.Unit(UnitIds.TransportHelicopter, new(0, 0, 30));
        scene.Match.Simulation.RunTicks(4, TestContext.Current.CancellationToken);
        FlareLauncher flares = scene.Entities.GetComponent<FlareLauncher>(lifter);
        scene.Entities.SetComponent(lifter, flares with { Charges = flares.Charges - 1, LastUseTick = scene.Match.Simulation.CurrentTick });
        scene.Match.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        Assert.Single(scene.Snapshot().Instances.ToArray(), item => item.VfxFeature.Kind == VfxEffectKind.Flares);
    }

    [Fact]
    public void EveryReasonToTurnBackHasWordsInBothLanguages()
    {
        foreach (string culture in (string[])["en", "de"])
        {
            var before = System.Globalization.CultureInfo.CurrentUICulture;
            try
            {
                System.Globalization.CultureInfo.CurrentUICulture = new(culture);
                foreach (string label in (string[])["TURNED BACK UNDER FIRE", "NO PLACE TO LAND", "NOT ENOUGH FUEL", "NOBODY TO CARRY", "FETCHES SQUADS", "SQUADS GET IN", "GOES DOWN", "SQUADS GET OUT",
                    "NO PLACE FOR ALL HERE", "UNDER ENEMY FIRE", "LAND", "ROPE DOWN", "PICK UP"]) Assert.NotEqual(label, HudText.Get(label));
                Assert.DoesNotContain("Missile", FireObstacleText.Of(MissileLoss.Flares), StringComparison.Ordinal);
            }
            finally { System.Globalization.CultureInfo.CurrentUICulture = before; }
        }
    }

    private sealed class Scene : IDisposable
    {
        private readonly PresentationSnapshotBuffer _buffer;
        private readonly PlayerCommandGateway _gateway;

        public Scene()
        {
            Match = WorldHoverExtractionTests.CreateScenario();
            Home = Entities.GetComponent<WorldTransform>(Match.GetBase(Blue).StartingUnits[0]).Position;
            _gateway = new(Match.Simulation, Match.Services.BuildingCommands, Match.BattlefieldRuntime.MatchStateEntity, 8,
                intelligence: Match.Intelligence, weapons: Match.Services.Weapons, artilleryWeapons: Match.Services.ArtilleryWeapons);
            Match.Simulation.RegisterTickObserver(_gateway);
            _buffer = WorldHoverExtractionTests.Observe(Match, Interaction);
        }

        public MatchRuntime Match { get; }
        public EntityRegistry Entities => Match.Simulation.Entities;
        public Vector3 Home { get; }
        public PresentationInteractionState Interaction { get; } = new();

        public Vector3 Ground(Vector3 place)
        {
            Assert.True(Match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            return place;
        }

        public EntityId Unit(UnitId kind, Vector3 offset) => Match.UnitFactory.Create(Match.Services.UnitDefinitions[kind], Ground(Home + offset), Blue);

        public PresentationSnapshot Snapshot()
        {
            Assert.True(_buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }

        public RenderInstance? Find(EntityId entity) => Snapshot().Instances.ToArray().Where(item => item.Entity == entity).Select(item => (RenderInstance?)item).FirstOrDefault();

        public (bool Enabled, string? Reason) Button(int index)
        {
            Match.Simulation.AdvanceOneTick();
            PlayerActionDockItemState state = PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, index, Snapshot().PlayerActions);
            return (state.CanActivate, state.DisabledReason);
        }

        public void Send(PlayerActionRequest request)
        {
            Assert.True(PlayerActionRequestDispatcher.TryDispatch(request, Blue, _gateway, Match.Simulation.CurrentTick, out PlayerCommandSubmissionReceipt receipt));
            Assert.True(receipt.Accepted);
            Match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        }

        public void Until(Func<bool> done, int seconds)
        {
            for (int tick = 0; tick < seconds * 20; tick++)
            {
                if (done()) return;
                Match.Simulation.AdvanceOneTick();
            }

            string state = "";
            foreach (EntityId unit in Entities.Query<AirLifter>()) state += $"\n{Entities.GetComponent<WorldTransform>(unit).Position} {Entities.GetComponent<Helicopter>(unit)} {Entities.GetComponent<AirMovementState>(unit)} {(Entities.TryGetComponent(unit, out LiftOrder lift) ? lift : null)}";
            foreach (EntityId unit in Entities.Query<BoardOrder>()) state += $"\n{Entities.GetComponent<BoardOrder>(unit)} {Entities.GetComponent<WorldTransform>(unit).Position} {Entities.GetComponent<GroundMovementState>(unit)} {(Entities.TryGetComponent(unit, out NavigationFailureState f) ? f : null)} {(Entities.TryGetComponent(unit, out MovementOrder m) ? m : null)}";
            foreach (EntityId unit in Entities.Query<SpatialPresence, WorldTransform>()) if (Vector3.Distance(Entities.GetComponent<WorldTransform>(unit).Position, new(381, 6, 1552)) < 14) state += $"\n{unit} {Entities.GetComponent<WorldTransform>(unit)} {Entities.GetComponent<SpatialPresence>(unit)}";
            Assert.Fail("It did not happen in time." + state);
        }

        public void Dispose() => Match.Dispose();
    }
}
