using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class AirSupplyViewTests
{
    private const int Ammunition = 46, Steel = 49, Once = 50, Repeat = 51, First = 52, Later = 53, Limit = 54;

    [Fact]
    public void TheRingSetsHowHelicoptersDeliver()
    {
        using var scene = new AirLiftViewTests.Scene();
        EntityId unit = scene.Unit(UnitIds.TransportHelicopter, new(0, 0, 30)), tank = scene.Unit(UnitIds.MainBattleTank, new(0, 0, 60)), squad = scene.Unit(UnitIds.RifleSquad, new(-14, 0, 30));
        scene.Interaction.SetSelection([tank]);
        for (int item = Ammunition; item <= Limit; item++) Assert.Equal((false, "NO TRANSPORT HELICOPTER"), scene.Button(item));
        scene.Interaction.SetSelection([unit]);
        for (int item = Ammunition; item <= Steel; item++) Assert.True(scene.Button(item).Enabled);
        Assert.Equal((true, false, true, false, true), (scene.Button(Once).Enabled, scene.Button(Repeat).Enabled, scene.Button(First).Enabled, scene.Button(Later).Enabled, scene.Button(Limit).Enabled));
        scene.Send(PlayerActionRequest.SetAirCargo([unit], AirCargoSetting.Once, 1));
        scene.Send(PlayerActionRequest.SetAirCargo([unit], AirCargoSetting.Priority, 1));
        Assert.Equal((false, true, false, true), (scene.Button(Once).Enabled, scene.Button(Repeat).Enabled, scene.Button(First).Enabled, scene.Button(Later).Enabled));

        // Every press goes on to the next value and in the end back to the first.
        var seen = new List<int>();
        for (int press = 0; press <= AirSupplyRules.StockLimits.Length; press++)
        {
            int now = scene.Snapshot().PlayerActions!.Tactical!.CargoLimit;
            seen.Add(now);
            scene.Send(PlayerActionRequest.SetAirCargo([unit], AirCargoSetting.KeepsBack, AirCargoText.NextLimit(now)));
        }

        Assert.Equal([0, 100, 200, 400, 0], seen);
        scene.Interaction.SetSelection([unit, squad]);
        scene.Send(PlayerActionRequest.BoardVehicles([unit, squad]));
        scene.Until(() => scene.Entities.HasComponent<Passenger>(squad), 60);
        scene.Interaction.SetSelection([unit]);
        Assert.Equal((false, "SQUADS INSIDE"), scene.Button(Ammunition));
    }

    [Theory]
    [InlineData(CargoLoad.Ammunition, WorldVisualId.PropCrate)]
    [InlineData(CargoLoad.Fuel, WorldVisualId.PropDrum)]
    public void ALoadHangsBelowTheHelicopterAndThenLiesOnTheGround(CargoLoad load, WorldVisualId goods)
    {
        using var scene = new AirLiftViewTests.Scene();
        EntityId unit = scene.Unit(UnitIds.TransportHelicopter, new(0, 0, 30));
        scene.Interaction.SetSelection([unit]);
        scene.Send(PlayerActionRequest.SetAirCargo([unit], AirCargoSetting.Once, 1));
        Vector3 goal = scene.Ground(scene.Home + new Vector3(80, 0, 160));
        PresentationSnapshot snapshot = scene.Snapshot();
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = goal, InitialDistance = 60 });
        Vector2 point = camera.WorldToScreen(goal, 1600, 900).Position;
        var targeting = new RtsTacticalTargetingController();
        targeting.Begin(PlayerActionRequest.BeginDeliveryTargeting([unit], load), snapshot.SessionId);
        Assert.Equal((TacticalTargetingMode.Deliver, load), (targeting.Mode, targeting.Load));
        var input = new InputState();
        input.Apply(PlatformInputEvent.PointerMoved((int)point.X, (int)point.Y));
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)point.X, (int)point.Y));
        targeting.Update(input, camera, scene.Match.Terrain, snapshot, 1600, 900, FormationTemplate.Compact);
        Assert.True(targeting.TryTakeRequest(out PlayerActionRequest request));
        Assert.Equal((PlayerActionRequestKind.SubmitLift, LiftTask.Deliver, load), (request.Kind, request.Lift, request.Load));
        scene.Send(request);

        var words = new HashSet<string>();
        bool ropeGrew = false;
        float before = 0;
        scene.Until(() =>
        {
            words.Add(LiftText.StageOf(scene.Entities, unit));
            float rope = scene.Find(unit)?.UnitFeature.Sling.Length() ?? 0;
            ropeGrew |= before > 0 && rope > before;
            before = rope;
            return scene.Entities.HasComponent<SlungLoad>(unit);
        }, 60);
        Assert.True(ropeGrew);
        scene.Until(() => scene.Entities.GetComponent<AirMovementState>(unit).Velocity.Length() > 15, 30);
        scene.Match.Simulation.AdvanceOneTick();
        RenderInstance flying = Goods(scene, goods, 45);
        Vector3 sling = scene.Find(unit)!.Value.UnitFeature.Sling, belly = scene.Find(unit)!.Value.Transform.Position - Vector3.UnitY * UnitFeaturePresentationMetadata.SlingMeters;
        Assert.InRange(Vector3.Distance(flying.Transform.Position + Vector3.UnitY * flying.Transform.Scale.Y * .5f, belly + sling), 0, .1f);
        Vector3 speed = scene.Entities.GetComponent<AirMovementState>(unit).Velocity;
        Assert.True(speed.X * sling.X + speed.Z * sling.Z < 0);

        float lowest = float.MaxValue;
        scene.Until(() =>
        {
            words.Add(LiftText.StageOf(scene.Entities, unit));
            foreach (RenderInstance item in scene.Snapshot().Instances.ToArray())
                if (item.WorldFeature.Visual == goods && item.Entity.Index >= 0xC000_0000u && scene.Match.Terrain.TrySampleHeight(item.Transform.Position.X, item.Transform.Position.Z, out float ground))
                    lowest = MathF.Min(lowest, item.Transform.Position.Y - item.Transform.Scale.Y * .5f - ground);
            return scene.Entities.GetComponentCount<SupplyCrate>() == 1;
        }, 90);
        Assert.InRange(lowest, -.3f, .6f);
        Assert.Superset(new HashSet<string> { "FETCHES A LOAD", "HOOKS UP THE LOAD", "SETS DOWN THE LOAD" }, words);
        scene.Match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        Assert.Equal(Vector3.Zero, scene.Find(unit)?.UnitFeature.Sling ?? default);

        SupplyCrateView crate = Assert.Single(scene.Snapshot().Crates.Crates);
        Assert.Equal(AirSupplyRules.LoadQuantity, load == CargoLoad.Fuel ? crate.Fuel : crate.Ammunition, 0);
        Assert.True(scene.Snapshot().Crates.ShowsRange);
        RenderInstance lying = scene.Find(crate.Crate)!.Value;
        Assert.Equal((goods, RenderVisibilityMask.World), (lying.WorldFeature.Visual, lying.Visibility));
        Assert.False(lying.Selectable.IsSelectable);
        Assert.Contains("96", AirCargoText.Describe(crate), StringComparison.Ordinal);
        var draw = new DebugDraw { Enabled = true };
        scene.Snapshot().Crates.Draw(draw);
        Assert.Single(draw.Labels.ToArray());
        Assert.NotEmpty(draw.Lines.ToArray());
        scene.Interaction.SetSelection([]);
        scene.Match.Simulation.AdvanceOneTick();
        Assert.False(scene.Snapshot().Crates.ShowsRange);
    }

    [Theory]
    [InlineData(VisualReferenceSceneKind.HelicopterLoad)]
    [InlineData(VisualReferenceSceneKind.HelicopterCrates)]
    public void ScenesShowTheLoadsOfAMatch(VisualReferenceSceneKind kind)
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(kind, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));
        bool shows = kind == VisualReferenceSceneKind.HelicopterCrates;
        RenderInstance[] flyers = [.. scene.Snapshot.Instances.ToArray().Where(static item => item.UnitFeature.Unit == UnitIds.TransportHelicopter)];
        Assert.Contains(flyers, static item => item.UnitFeature.Sling.Length() > 5);
        Assert.Equal(shows, scene.Overlay is not null);
        Assert.Equal(shows ? 1 : 0, scene.Snapshot.Crates.Crates.Count);
    }

    [Fact]
    public void EveryTextAboutLoadsHasWordsInBothLanguages()
    {
        var before = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            foreach (string culture in (string[])["en", "de"])
            {
                System.Globalization.CultureInfo.CurrentUICulture = new(culture);
                string[] items = [.. Enum.GetValues<CargoLoad>().Select(AirCargoText.NameOf), "FLY ONCE", "KEEP FLYING", "LOAD FIRST", "LOAD AFTER OTHERS",
                    .. AirSupplyRules.StockLimits.Select(static limit => AirCargoText.LimitOf((int)limit))];
                foreach (string label in items.Concat(items.Select(static item => "Ring." + item)).Concat(["FETCHES A LOAD", "HOOKS UP THE LOAD", "SETS DOWN THE LOAD", "NOTHING IN STOCK", "ROUTE ENDED BY AIR DEFENCE",
                    "ROUTE WAITS FOR STOCK", "ROUTE WAITS UNTIL THE PLACE IS SAFE", "SQUADS INSIDE", "ENEMIES TAKE IT"])) Assert.NotEqual(label, HudText.Get(label));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = before; }
    }

    private static RenderInstance Goods(AirLiftViewTests.Scene scene, WorldVisualId visual, float reach)
    {
        EntityId[] loaded = [.. scene.Entities.Query<SlungLoad>(QueryIterationOrder.StableByEntityIndex)];
        Vector3 place = scene.Entities.GetComponent<WorldTransform>(Assert.Single(loaded)).Position;
        return Assert.Single(scene.Snapshot().Instances.ToArray(), item => item.WorldFeature.Visual == visual && item.Entity.Index >= 0xC000_0000u && Vector3.Distance(item.Transform.Position, place) < reach);
    }
}
