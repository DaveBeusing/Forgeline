using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class DroneInteractionTests
{
    private const int Drone = 33, Circle = 34, Return = 35, Low = 36, High = 37;
    private static readonly PlayerId Player = new(1);

    [Fact]
    public void ATeamStartsItsDroneAndTheInterfaceFollowsIt()
    {
        using var field = new Field();
        Assert.True(State(field, Drone).CanActivate);
        Assert.Equal("NO DRONE IN THE AIR", State(field, Return).DisabledReason);
        Assert.Equal("NOTHING FLIES", State(field, High).DisabledReason);
        Assert.EndsWith("DRONE READY", Status(field), StringComparison.Ordinal);
        DroneView before = Assert.Single(field.Snapshot.SelectedSight!.Drones);
        Assert.False(before.IsAirborne);
        Assert.Equal((700f, 200f, 60f), (before.RangeMeters, before.SightMeters, before.HeightMeters));

        Vector3 place = field.Ground(field.Team, 60, 90);
        PlayerActionRequest request = Assert.NotNull(field.Click(place, DroneOrderKind.Watch));
        Assert.Equal((PlayerActionRequestKind.SubmitDrone, DroneOrderKind.Watch, EntityId.Invalid), (request.Kind, request.Drone, request.TacticalTarget));
        field.Send(request);
        field.Run(100);
        DroneView flying = Assert.Single(field.Snapshot.SelectedSight!.Drones);
        Assert.True(flying.IsAirborne);
        Assert.InRange(flying.SecondsLeft, 84, 86);
        Assert.InRange(flying.FlightShare, .93f, .96f);
        Assert.Contains("S LEFT", Status(field), StringComparison.Ordinal);
        Assert.True(State(field, Return).CanActivate);

        // Selected alone, the drone shows its task and can fly higher.
        field.Select(flying.Drone);
        field.Run(1);
        SelectedUnitOrderView task = Assert.Single(field.Snapshot.SelectedOrders!.Orders.ToArray());
        Assert.Equal(SelectedUnitOrderKind.Move, task.Kind);
        Assert.StartsWith("WATCH", task.Status, StringComparison.Ordinal);
        Assert.Equal(place.X, task.Target.X, 1f);
        Assert.True(State(field, Low).CanActivate && State(field, High).CanActivate && State(field, Circle).CanActivate);
        field.Send(PlayerActionRequest.SetFlightHeight([flying.Drone], FlightHeight.High));
        field.Run(200);
        Assert.InRange(Assert.Single(field.Snapshot.SelectedSight!.Drones).HeightMeters, 95, 125);
        field.Send(PlayerActionRequest.SendDrone([flying.Drone], DroneOrderKind.Return));
        field.Run(600);
        Assert.False(field.Entities.IsAlive(flying.Drone));
    }

    [Fact]
    public void AClickOnAUnitFollowsItAndCirclesNeverDo()
    {
        using var field = new Field();
        EntityId friend = field.Match.UnitFactory.Create(field.Match.Services.UnitDefinitions[UnitIds.CargoTruck], field.Ground(field.Team, 30, 20), Player);
        field.Run(1);
        Vector3 there = field.Entities.GetComponent<WorldTransform>(friend).Position;
        PlayerActionRequest follow = Assert.NotNull(field.Click(there, DroneOrderKind.Watch));
        Assert.Equal((DroneOrderKind.Follow, friend), (follow.Drone, follow.TacticalTarget));
        PlayerActionRequest circle = Assert.NotNull(field.Click(there, DroneOrderKind.Circle));
        Assert.Equal((DroneOrderKind.Circle, EntityId.Invalid), (circle.Drone, circle.TacticalTarget));
        field.Send(follow);
        field.Run(3);
        field.Select(field.Entities.GetComponent<DroneLauncher>(field.Team).Active);
        field.Run(1);
        SelectedUnitOrderView task = Assert.Single(field.Snapshot.SelectedOrders!.Orders.ToArray());
        Assert.Equal((SelectedUnitOrderKind.Protect, friend), (task.Kind, task.TargetEntity));
    }

    [Fact]
    public void ALostDroneSaysWhyTheButtonIsOff()
    {
        using var field = new Field();
        field.Entities.SetComponent(field.Team, field.Entities.GetComponent<DroneLauncher>(field.Team) with { Stock = 0 });
        // Far away from every place that has a new one.
        field.Entities.SetComponent(field.Team, field.Entities.GetComponent<WorldTransform>(field.Team) with { Position = field.Ground(field.Team, 700, 600) });
        field.Run(1);
        Assert.Equal("DRONE LOST / NEEDS SUPPLY", State(field, Drone).DisabledReason);
        Assert.Contains("DRONE REPLACED 0%", Status(field), StringComparison.Ordinal);
        field.Entities.SetComponent(field.Team, field.Entities.GetComponent<DroneLauncher>(field.Team) with { Stock = 1, ReadyAt = new(field.Match.Simulation.CurrentTick.Value + 100) });
        field.Run(1);
        Assert.Equal("DRONE NOT READY", State(field, Drone).DisabledReason);
        Assert.Contains("DRONE BATTERY 5 S", Status(field), StringComparison.Ordinal);
    }

    [Fact]
    public void UnitsWithoutADroneOfferNone()
    {
        using var field = new Field();
        field.Select(field.Match.GetBase(Player).StartingUnits[0]);
        field.Run(1);
        foreach (int item in new[] { Drone, Circle, Return }) Assert.Equal("NO DRONE", State(field, item).DisabledReason);
        Assert.Empty(field.Snapshot.SelectedSight?.Drones ?? []);
        Assert.Equal(GameplayAction.Drone, GameplayBindingRegistry.TacticalAction(Drone));
        Assert.False(GameplayBindingRegistry.HasTacticalAction(Circle));
    }

    [Fact]
    public void ThePreviewOfAFlightShowsPathAndHeight()
    {
        using var field = new Field();
        field.Send(PlayerActionRequest.SendDrone([field.Team], DroneOrderKind.Watch, field.Ground(field.Team, 40, 60)));
        field.Run(200);
        EntityId drone = field.Entities.GetComponent<DroneLauncher>(field.Team).Active;
        var world = new RenderWorld();
        field.Show(world);
        var preview = new MoveOrderPreview(field.Match.Terrain, [], 2);
        Vector3 target = field.Ground(field.Team, -80, 40);
        Assert.True(preview.Update([drone], world, 1, target, new MoveShape(0), FormationTemplate.Compact));
        MovePreviewSlot slot = Assert.Single(preview.Slots);
        Assert.True(slot.Reachable);
        Assert.Equal((60f, 0f), (slot.HeightMeters, slot.TurningRadiusMeters));
        Assert.Equal(field.Entities.GetComponent<WorldTransform>(drone).Position, Assert.NotNull(slot.From));
        Assert.Contains("60 M HIGH", preview.Hint, StringComparison.Ordinal);
        var draw = new DebugDraw { Enabled = true };
        preview.Draw(draw);
        Assert.Contains(draw.Lines.ToArray(), line => MathF.Abs(MathF.Abs(line.End.Y - line.Start.Y) - 60) < 1.5f && MathF.Abs(line.End.X - line.Start.X) < .1f);
        draw.Clear();
        DroneOverlay.Draw(draw, field.Snapshot.SelectedSight!.Drones, world, 1, field.Match.Terrain);
        DroneOverlay.DrawPreview(draw, field.Snapshot.SelectedSight!.Drones, field.Match.Terrain, target, circle: true);
        Assert.NotEmpty(draw.Lines.ToArray());
        Assert.Equal(190.8f, DroneOverlay.OnTheGround(200, 60), .1f);
    }

    [Fact]
    public void SmokeOfADamagedDroneStaysBehindIt()
    {
        using var field = new Field();
        field.Send(PlayerActionRequest.SendDrone([field.Team], DroneOrderKind.Watch, field.Ground(field.Team, 300, 300)));
        field.Run(260);
        EntityId drone = field.Entities.GetComponent<DroneLauncher>(field.Team).Active;
        HealthState health = field.Entities.GetComponent<HealthState>(drone);
        field.Entities.SetComponent(drone, new HealthState(health.Maximum * .5, health.Maximum));
        field.Run(1);
        RenderInstance smoke = Assert.Single(field.Snapshot.Instances.ToArray(), item => item.VfxFeature.Kind == VfxEffectKind.PersistentLightSmoke);
        Vector3 velocity = field.Entities.GetComponent<AirMovementState>(drone).Velocity;
        Assert.True(velocity.Length() > 10);
        Assert.True(Vector3.Dot(Vector3.Normalize(velocity), Vector3.Normalize(smoke.VfxFeature.SourceVelocity)) < -.99f);
    }

    private static PlayerActionDockItemState State(Field field, int item) =>
        PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, field.Snapshot.PlayerActions);

    private static string Status(Field field) => Assert.Single(field.Snapshot.SelectedOrders!.Orders.ToArray()).Status;

    private sealed class Field : IDisposable
    {
        private readonly PresentationInteractionState _interaction = new();
        private readonly PresentationSnapshotBuffer _buffer;
        private PresentationSnapshot? _snapshot;
        private readonly PlayerCommandGateway _commands;
        private EntityId[] _selected;

        public Field()
        {
            Match = WorldHoverExtractionTests.CreateScenario();
            Vector3 home = Entities.GetComponent<WorldTransform>(Match.GetBase(Player).StartingUnits[0]).Position;
            Team = Match.UnitFactory.Create(Match.Services.UnitDefinitions[UnitIds.ReconTeam], home + new Vector3(0, 0, 14), Player);
            _selected = [Team];
            _interaction.SetSelection(_selected);
            _buffer = WorldHoverExtractionTests.Observe(Match, _interaction);
            _commands = new(Match.Simulation, Match.Services.BuildingCommands, Match.BattlefieldRuntime.MatchStateEntity);
            Run(1);
        }

        public void Show(RenderWorld world) => Assert.True(world.Update(_buffer));

        public MatchRuntime Match { get; }
        public EntityRegistry Entities => Match.Simulation.Entities;
        public EntityId Team { get; }
        public PresentationSnapshot Snapshot => _snapshot!;

        public void Select(EntityId unit) => _interaction.SetSelection(_selected = [unit]);

        public Vector3 Ground(EntityId from, float x, float z)
        {
            Vector3 place = Entities.GetComponent<WorldTransform>(from).Position + new Vector3(x, 0, z);
            return place with { Y = Match.Terrain.TrySampleHeight(place.X, place.Z, out float height) ? height : place.Y };
        }

        public void Run(int ticks)
        {
            for (int tick = 0; tick < ticks; tick++) Match.Simulation.AdvanceOneTick();
            if (_buffer.TryReadLatest(out PresentationSnapshot latest)) _snapshot = latest;
        }

        public void Send(PlayerActionRequest request)
        {
            Assert.True(PlayerActionRequestDispatcher.TryDispatch(request, Player, _commands, Match.Simulation.CurrentTick, out PlayerCommandSubmissionReceipt receipt));
            Assert.Equal(PlayerCommandSubmissionFailure.None, receipt.Failure);
        }

        public PlayerActionRequest? Click(Vector3 at, DroneOrderKind order)
        {
            var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = at, InitialDistance = 60 });
            Vector2 point = camera.WorldToScreen(at, 1600, 900).Position;
            var targeting = new RtsTacticalTargetingController();
            targeting.Begin(PlayerActionRequest.BeginDroneTargeting(_selected, order), Snapshot.SessionId);
            var input = new InputState();
            input.Apply(PlatformInputEvent.PointerMoved((int)point.X, (int)point.Y));
            input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)point.X, (int)point.Y));
            targeting.Update(input, camera, Match.Terrain, Snapshot, 1600, 900, FormationTemplate.Compact);
            return targeting.TryTakeRequest(out PlayerActionRequest taken) ? taken : null;
        }

        public void Dispose() => Match.Dispose();
    }
}
