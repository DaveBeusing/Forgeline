using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Combat;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class FlightViewTests
{
    private const int Strike = 61, AttackRun = 62, Patrol = 63, Escort = 64;
    private static readonly PlayerId Blue = new(1);

    [Fact]
    public void AnAttackAlongALineTakesTwoClicksAndTheFlightFollowsThePreview()
    {
        using var scene = new AirLiftViewTests.Scene();
        EntityId tank = scene.Unit(UnitIds.MainBattleTank, new(0, 0, 60));
        EntityId[] units = [Aircraft(scene, new(0, 0, 30)), Aircraft(scene, new(80, 0, 30))];
        scene.Interaction.SetSelection([tank]);
        foreach (int item in (ReadOnlySpan<int>)[Strike, AttackRun, Patrol, Escort]) Assert.Equal((false, "NO AIRCRAFT"), scene.Button(item));
        scene.Interaction.SetSelection(units);
        foreach (int item in (ReadOnlySpan<int>)[Strike, AttackRun, Patrol, Escort]) Assert.True(scene.Button(item).Enabled);

        using var pointer = new Pointer(scene, scene.Ground(scene.Home + new Vector3(150, 0, 200)));
        pointer.Begin(PlayerActionRequest.BeginFlightTargeting(units, FlightOrderKind.AttackRun));
        Vector3 place = pointer.Move(new(0, 0, 0));
        Assert.Equal((FlightOrderKind.AttackRun, null), (pointer.Request!.Value.Kind, pointer.Request.Value.Heading));
        pointer.Click();
        Assert.False(pointer.Targeting.TryTakeRequest(out _));
        // Right after the first click the pointer still shows no direction.
        Assert.False(pointer.View.PointerTargetValid);
        pointer.Click();
        Assert.True(pointer.Targeting.IsActive);
        Vector3 second = pointer.Move(new(30, 0, 0));
        FlightPreviewRequest request = pointer.Request!.Value;
        Assert.True(Vector3.Distance(place, request.Goal) < .1f);
        Assert.Equal(MoveShape.Heading(second - place), request.Heading!.Value, 2);
        FlightForecast shown = Assert.Single(pointer.Preview().Flights);
        Assert.Equal(2, shown.Aircraft.Count);
        Assert.Equal(request.Heading.Value, shown.Heading!.Value, 3);

        pointer.Click();
        Assert.True(pointer.Targeting.TryTakeRequest(out PlayerActionRequest order));
        Assert.Equal((PlayerActionRequestKind.SubmitFlight, FlightOrderKind.AttackRun, request.Heading), (order.Kind, order.Flight, order.FlightHeading));
        Assert.Null(pointer.Request);
        scene.Interaction.SetFlightPreview(null);
        scene.Send(order);
        Assert.Null(scene.Snapshot().Flight);
        AirFlight flight = scene.Entities.GetComponent<AirFlight>(scene.Entities.GetComponent<FlightMember>(units[0]).Flight);
        Assert.InRange((flight.Due.Value - scene.Match.Simulation.CurrentTick.Value) / 20f - shown.Seconds!.Value, -1, 1.5f);
        Assert.All(scene.Snapshot().SelectedOrders!.Orders.ToArray(), static view =>
        {
            Assert.Equal(SelectedUnitOrderKind.Flight, view.Kind);
            Assert.StartsWith("LINE ATTACK / ATTACK IN ", view.Status, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void AStrikeTakesAPlaceAndAnEscortAnOwnUnit()
    {
        using var scene = new AirLiftViewTests.Scene();
        EntityId tank = scene.Unit(UnitIds.MainBattleTank, new(150, 0, 200)), aircraft = Aircraft(scene, new(0, 0, 30));
        scene.Interaction.SetSelection([aircraft]);
        scene.Match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        using var pointer = new Pointer(scene, scene.Entities.GetComponent<WorldTransform>(tank).Position);

        pointer.Begin(PlayerActionRequest.BeginFlightTargeting([aircraft], FlightOrderKind.Escort));
        pointer.Move(new(0, 0, 0));
        Assert.Equal(tank, pointer.Request!.Value.Target);
        Assert.True(Assert.Single(pointer.Preview().Flights).Orbit > 100);
        pointer.Move(new(0, 0, 18));
        Assert.Null(pointer.Request);
        Assert.False(pointer.View.PointerTargetValid);
        pointer.Move(new(0, 0, 0));
        pointer.Click();
        Assert.True(pointer.Targeting.TryTakeRequest(out PlayerActionRequest escort));
        Assert.Equal((FlightOrderKind.Escort, tank), (escort.Flight, escort.TacticalTarget));
        scene.Send(escort);
        Assert.StartsWith("AIR ESCORT / ", scene.Snapshot().SelectedOrders!.Orders[0].Status, StringComparison.Ordinal);

        pointer.Begin(PlayerActionRequest.BeginFlightTargeting([aircraft], FlightOrderKind.Strike));
        Vector3 place = pointer.Move(new(10, 0, 12));
        pointer.Click(shift: true);
        Assert.True(pointer.Targeting.TryTakeRequest(out PlayerActionRequest strike));
        Assert.Equal((FlightOrderKind.Strike, false, null, true), (strike.Flight, strike.TacticalTarget.IsValid, strike.FlightHeading, strike.AppendOrders));
        Assert.True(Vector3.Distance(place, strike.TacticalWorldTarget) < .1f);
    }

    [Fact]
    public void ThePreviewSaysWhatSpeaksAgainstTheFlight()
    {
        var one = new AircraftForecast(new(1, 1), [new(0, 60, 0), new(0, 60, 100), new(0, 60, 200)], [new(0, 60, 200), new(100, 60, 200)], false, false);
        Assert.Equal("Attack in 13 s", Say(new([one], default, 0, 0, 12.2f, null, [])));
        Assert.Equal("Attack in 13 s: known air defence on the way", Say(new([one], default, 0, 0, 12.2f, null, [new(new(0, 0, 100), 50)])));
        Assert.Equal("1 filling up first", Say(new([one with { FillsUpFirst = true }, one], default, 0, 0, null, null, [])));
        Assert.Equal("Too far for the fuel", Say(new([one with { IsOutOfReach = true }], default, 0, 0, 12.2f, null, [])));
        Assert.Equal("There in 13 s: can stay for 2 min", Say(new([one], default, 400, null, 12.2f, 150, [])));

        var draw = new DebugDraw { Enabled = true };
        new FlightPreview(new(FlightOrderKind.Strike, default, default, null), [new([one], default, 0, 0, 12.2f, null, [new(new(0, 0, 100), 50)])]).Draw(draw);
        // Only the part of the way in its reach has the color of danger.
        DebugLine[] way = [.. draw.Lines.ToArray().Where(static line => line.Start.Y == 60 && line.End.Y == 60 && line.Start.X == 0 && line.End.X == 0)];
        Assert.Equal(2, way.Length);
        Assert.NotEqual(way[0].Color, way[1].Color);

        static string Say(FlightForecast flight)
        {
            CultureInfo before = CultureInfo.CurrentUICulture;
            try { CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US"); return new FlightPreview(default, [flight]).Describe(); }
            finally { CultureInfo.CurrentUICulture = before; }
        }
    }

    [Fact]
    public void EveryStepHasWordsInBothLanguages()
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            var entities = new EntityRegistry();
            EntityId unit = entities.CreateEntity(), id = entities.CreateEntity();
            entities.AddComponent(unit, default(FlightMember));
            entities.AddComponent(id, default(AirFlight));
            var texts = new HashSet<string>();
            foreach (FlightOrderKind kind in (ReadOnlySpan<FlightOrderKind>)[FlightOrderKind.Strike, FlightOrderKind.AttackRun, FlightOrderKind.Patrol, FlightOrderKind.Escort])
                foreach (FlightMemberStep step in Enum.GetValues<FlightMemberStep>())
                    foreach (int state in (ReadOnlySpan<int>)[0, 1, 2])
                    {
                        entities.SetComponent(id, default(AirFlight) with { Kind = kind, Due = new(state == 0 ? 0u : 900u) });
                        entities.SetComponent(unit, new FlightMember(id, step, new(900), default, 0, 0, state == 2, false));
                        texts.Add(FlightText.StatusOf(entities, unit, new(300)));
                        texts.Add(FlightText.OrderOf(entities, unit)!.Value.Title);
                    }

            Assert.Contains("ATTACK IN 30 S", texts);
            foreach (string language in (ReadOnlySpan<string>)["en-US", "de-DE"])
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                Assert.All(texts, static text => Assert.NotEqual(text, HudText.Say(text)));
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void TheSceneShowsAStrikeFromTheAirfield()
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.FlightPlan, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));
        Assert.Contains("defence", Assert.Single(scene.Overlay!.Draw.Labels.ToArray(), static label => label.Text.StartsWith("Attack in", StringComparison.Ordinal)).Text, StringComparison.Ordinal);
        Assert.True(scene.Overlay.Draw.Lines.Length > 200);
    }

    internal static EntityId Aircraft(AirLiftViewTests.Scene scene, Vector3 offset)
    {
        UnitDefinition aircraft = scene.Match.Services.UnitDefinitions[UnitIds.ScoutVehicle] with
        {
            RequiredProductionCapability = UnitProductionCapability.Runway,
            Roles = UnitRole.Aircraft,
            Flight = new AirMovement(85, 45, 12, 0.6f, 24, 7, 24, 60, 140, 1),
            FuelCapacity = 240,
            FuelConsumptionPerMeter = 0,
            InitialFuelFraction = 1,
            InitialAmmunitionFraction = 1
        };
        return scene.Match.UnitFactory.Create(aircraft, scene.Ground(scene.Home + offset) + Vector3.UnitY * 60, Blue);
    }

    /// <summary>A mouse over the battlefield with the camera on one place.</summary>
    private sealed class Pointer(AirLiftViewTests.Scene scene, Vector3 middle) : IDisposable
    {
        private readonly RtsCamera _camera = new(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = middle, InitialDistance = 60 });
        private readonly InputState _input = new();
        private Vector2 _point;

        internal RtsTacticalTargetingController Targeting { get; } = new();
        internal TacticalTargetingView View => Targeting.CreateView(scene.Snapshot());
        internal FlightPreviewRequest? Request => FlightPreview.For(View);

        internal void Begin(PlayerActionRequest request)
        {
            scene.Match.Simulation.AdvanceOneTick();
            Targeting.Begin(request, scene.Snapshot().SessionId, _input);
        }

        internal Vector3 Move(Vector3 offset)
        {
            _point = _camera.WorldToScreen(scene.Ground(middle + offset), 1600, 900).Position;
            _input.BeginFrame();
            _input.Apply(PlatformInputEvent.PointerMoved((int)_point.X, (int)_point.Y));
            Update();
            return View.PointerWorldTarget;
        }

        internal void Click(bool shift = false)
        {
            _input.BeginFrame();
            if (shift) _input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.LeftShift));
            _input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)_point.X, (int)_point.Y));
            Update();
            _input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Left, (int)_point.X, (int)_point.Y));
        }

        internal FlightPreview Preview()
        {
            scene.Interaction.SetFlightPreview(Request);
            scene.Match.Simulation.AdvanceOneTick();
            return scene.Snapshot().Flight!;
        }

        public void Dispose() => Targeting.Cancel();

        private void Update() => Targeting.Update(_input, _camera, scene.Match.Terrain, scene.Snapshot(), 1600, 900, FormationTemplate.Compact);
    }
}
