using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class JammingSnapshotTests
{
    private static readonly PlayerId Player = new(1), Enemy = new(2);

    [Fact]
    public void TheButtonsSwitchItAndTheOwnerSeesHowFarItReaches()
    {
        using var field = new Field(Player);
        Assert.EndsWith("JAMMER OFF", field.Status(field.Jammer), StringComparison.Ordinal);
        Assert.True(field.Item(34).CanActivate);
        Assert.Equal("ALREADY OFF", field.Item(35).DisabledReason);
        field.SwitchOn();
        Assert.Contains("JAMMER READY IN", field.Status(field.Jammer), StringComparison.Ordinal);
        field.Run(60);
        Assert.EndsWith("JAMMER ACTIVE", field.Status(field.Jammer), StringComparison.Ordinal);
        Assert.Equal("ALREADY ON", field.Item(34).DisabledReason);
        JammerView view = Assert.Single(field.Snapshot.Jamming.Jammers);
        Assert.True(view.Selected && view.Status == JammerStatus.Active);
        Assert.Equal(220, view.RadiusMeters);
        float[] distances = [.. field.Lines().Where(static line => line.Color == JammingSnapshot.FieldColor).Select(line => Vector2.Distance(new(line.Start.X, line.Start.Z), new(view.Place.X, view.Place.Z)))];
        Assert.Contains(distances, static distance => MathF.Abs(distance - 220) < 1);
        // Without the selection only the small sign above the vehicle is left.
        field.Status(field.Team);
        Assert.DoesNotContain(field.Lines(), line => Vector2.Distance(new(line.Start.X, line.Start.Z), new(view.Place.X, view.Place.Z)) > 100);
        Assert.Equal("NO JAMMER", field.Item(34).DisabledReason);
    }

    [Fact]
    public void TheOtherSideOnlySeesWhatItDoesToItsOwnUnits()
    {
        using var field = new Field(Enemy);
        field.SwitchOn();
        field.Run(60);
        Assert.EndsWith("LINK JAMMED", field.Status(field.Team), StringComparison.Ordinal);
        Assert.Empty(field.Snapshot.Jamming.Jammers);
        JammedView view = Assert.Single(field.Snapshot.Jamming.Jammed);
        Assert.True(view.Own && view.Unit == field.Team);
        (Vector3 Start, Vector4 Color)[] lines = field.Lines();
        Assert.NotEmpty(lines);
        Assert.All(lines, line => Assert.True(line.Color == JammingSnapshot.BrokenColor && Vector3.Distance(line.Start, view.Place) < 10));
        // It knows of a signal and not whose it is or where exactly.
        IntelligenceContact contact = Assert.Single(field.Snapshot.Intelligence!.Contacts, static known => known.IsHeard);
        Assert.False(contact.IsAir);
        Assert.Equal(IntelligenceState.Detected, contact.State);
    }

    [Fact]
    public void BrokenLinksHaveTheirOwnReasons()
    {
        Assert.Equal("RADIO LINK JAMMED / LEAVE THE AREA OR DESTROY THE JAMMER", FireObstacleText.Get(new(FireObstacle.Jammed)));
        Assert.Equal("MISSILE LOST / JAMMED", FireObstacleText.Of(MissileLoss.Jammed));
    }

    [Fact]
    public void TheReferenceSceneShowsTwoDronesWithoutALink()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.Jamming, terrain);
        Assert.Equal(JammerStatus.Active, Assert.Single(scene.Snapshot.Jamming.Jammers).Status);
        Assert.Contains(scene.Snapshot.Jamming.Jammed, static view => view.Own);
        Assert.Contains(scene.Snapshot.Jamming.Jammed, static view => !view.Own);
        Assert.Equal(2, scene.Snapshot.Instances.ToArray().Count(static instance => instance.UnitFeature.Unit == UnitIds.ReconDrone));
        Assert.Equal(scene.Fingerprint, VisualReferenceScene.Create(VisualReferenceSceneKind.Jamming, terrain).Fingerprint);
    }

    private sealed class Field : IDisposable
    {
        private readonly PresentationInteractionState _interaction = new();
        private readonly PresentationSnapshotBuffer _buffer;
        private readonly MatchRuntime _match;
        private readonly PlayerId _owner;
        private PresentationSnapshot? _snapshot;

        /// <summary>The jammer of one side and a recon team of the other one or the same, 90 m apart. The view belongs to the first player.</summary>
        public Field(PlayerId owner)
        {
            _match = WorldHoverExtractionTests.CreateScenario();
            _owner = owner;
            Vector3 home = Entities.GetComponent<WorldTransform>(_match.GetBase(Player).StartingUnits[0]).Position + new Vector3(0, 0, 14);
            Team = _match.UnitFactory.Create(_match.Services.UnitDefinitions[UnitIds.ReconTeam], home, Player);
            Jammer = _match.UnitFactory.Create(_match.Services.UnitDefinitions[UnitIds.JammingVehicle], home + new Vector3(60, 0, 70), owner);
            var armed = new List<EntityId>();
            foreach (EntityId unit in Entities.Query<FirePolicyState>(QueryIterationOrder.StableByEntityIndex)) armed.Add(unit);
            foreach (EntityId unit in armed) Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            // Nobody looks, so that only the signal is left.
            if (owner == Enemy)
            {
                var looking = new List<EntityId>();
                foreach (EntityId unit in Entities.Query<VisualSensorState>(QueryIterationOrder.StableByEntityIndex)) looking.Add(unit);
                foreach (EntityId unit in looking) Entities.SetComponent(unit, new VisualSensorState(Entities.GetComponent<VisualSensorState>(unit).Faction, 1));
            }

            _interaction.SetSelection([Team]);
            _buffer = WorldHoverExtractionTests.Observe(_match, _interaction);
            Run(1);
        }

        public EntityRegistry Entities => _match.Simulation.Entities;
        public EntityId Team { get; }
        public EntityId Jammer { get; }
        public PresentationSnapshot Snapshot => _snapshot!;

        public void SwitchOn()
        {
            _match.Simulation.SubmitCommand(new SwitchJammerCommand(_owner, [Jammer], on: true, _match.Simulation.CurrentTick), _match.Simulation.CurrentTick.Next());
            Run(2);
        }

        public PlayerActionDockItemState Item(int index) => PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, index, Snapshot.PlayerActions);

        public (Vector3 Start, Vector4 Color)[] Lines()
        {
            var world = new RenderWorld();
            Assert.True(world.Update(_buffer));
            var draw = new DebugDraw { Enabled = true };
            Snapshot.Jamming.Draw(draw, world, 1, _match.Terrain);
            return [.. draw.Lines.ToArray().Select(static line => (line.Start, line.Color))];
        }

        public string Status(EntityId unit)
        {
            _interaction.SetSelection([unit]);
            Run(1);
            return Assert.Single(Snapshot.SelectedOrders!.Orders.ToArray()).Status;
        }

        public void Run(int ticks)
        {
            for (int tick = 0; tick < ticks; tick++) _match.Simulation.AdvanceOneTick();
            if (_buffer.TryReadLatest(out PresentationSnapshot latest)) _snapshot = latest;
        }

        public void Dispose() => _match.Dispose();
    }
}
