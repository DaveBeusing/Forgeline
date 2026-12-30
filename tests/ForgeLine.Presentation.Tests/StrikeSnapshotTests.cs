using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class StrikeSnapshotTests
{
    private static readonly PlayerId Player = new(1), Enemy = new(2);

    [Fact]
    public void ThePlayerSeesWhereHisDronesGoAndHowManyAreLeft()
    {
        using var field = new Field(Player);
        Assert.EndsWith("DRONES 4/4", field.Status(field.Team), StringComparison.Ordinal);
        Assert.Empty(field.Snapshot.Strikes.Strikes);
        StrikeView strike = field.WaitForStrike();
        Assert.True(strike.Own && strike.Place.HasValue);
        Assert.Equal(field.Target, strike.Target);
        Assert.EndsWith("DRONES 3/4, 1 IN THE AIR", field.Status(field.Team), StringComparison.Ordinal);
        Assert.Contains("TO TARGET", field.Status(strike.Drone), StringComparison.Ordinal);
        // It flies by itself, so its height is not for the player to choose.
        Assert.Equal("NOTHING FLIES", PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, 33, field.Snapshot.PlayerActions).DisabledReason);
        var world = new RenderWorld();
        field.Show(world);
        var draw = new DebugDraw { Enabled = true };
        field.Snapshot.Strikes.Draw(draw, world, 1);
        Assert.NotEmpty(draw.Lines.ToArray());
        Assert.All(draw.Lines.ToArray(), line => Assert.Equal(StrikeSnapshot.OwnColor, line.Color));
    }

    [Fact]
    public void AnOwnTankWarnsOfTheDroneThatComesForItAndNotEarlier()
    {
        using var field = new Field(Enemy);
        StrikeView strike = field.WaitForStrike();
        Assert.False(strike.Own);
        Assert.Equal(field.Target, strike.Target);
        StrikeDrone drone = field.Entities.GetComponent<StrikeDrone>(strike.Drone);
        Assert.True(drone.Warned || drone.Phase == StrikePhase.Dive);
        var world = new RenderWorld();
        field.Show(world);
        var draw = new DebugDraw { Enabled = true };
        field.Snapshot.Strikes.Draw(draw, world, 1);
        Assert.All(draw.Lines.ToArray(), line => Assert.Equal(StrikeSnapshot.WarningColor, line.Color));
        // The enemy team tells nobody how many drones it has.
        Assert.Empty(field.Snapshot.SelectedOrders?.Orders.ToArray() ?? []);
    }

    [Theory]
    [InlineData(FireObstacle.NoDrones, "NO DRONES LEFT / REINFORCE THE TEAM")]
    [InlineData(FireObstacle.DronesInAir, "ALL DRONES IN THE AIR / WAIT")]
    [InlineData(FireObstacle.DroneLimit, "TOO MANY DRONES IN THE AIR / WAIT")]
    public void ATeamThatDoesNotStartADroneSaysWhy(FireObstacle obstacle, string text) => Assert.Equal(text, FireObstacleText.Get(new(obstacle)));

    private sealed class Field : IDisposable
    {
        private readonly PresentationInteractionState _interaction = new();
        private readonly PresentationSnapshotBuffer _buffer;
        private readonly MatchRuntime _match;
        private PresentationSnapshot? _snapshot;

        /// <summary>A drone team of one side and a tank of the other one, 150 m apart. Everybody holds fire at first.</summary>
        public Field(PlayerId attacker)
        {
            _match = WorldHoverExtractionTests.CreateScenario();
            Vector3 home = Entities.GetComponent<WorldTransform>(_match.GetBase(Player).StartingUnits[0]).Position + new Vector3(0, 0, 14);
            Team = _match.UnitFactory.Create(_match.Services.UnitDefinitions[UnitIds.DroneTeam], home, attacker);
            Target = _match.UnitFactory.Create(_match.Services.UnitDefinitions[UnitIds.MainBattleTank], home + new Vector3(110, 0, 100), attacker == Player ? Enemy : Player);
            var armed = new List<EntityId>();
            foreach (EntityId unit in Entities.Query<FirePolicyState>(QueryIterationOrder.StableByEntityIndex)) armed.Add(unit);
            foreach (EntityId unit in armed) Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            _interaction.SetSelection([Team]);
            _buffer = WorldHoverExtractionTests.Observe(_match, _interaction);
            Run(1);
        }

        public EntityRegistry Entities => _match.Simulation.Entities;
        public EntityId Team { get; }
        public EntityId Target { get; }
        public PresentationSnapshot Snapshot => _snapshot!;

        public void Show(RenderWorld world) => Assert.True(world.Update(_buffer));

        public StrikeView WaitForStrike()
        {
            Entities.SetComponent(Team, new FirePolicyState(FirePolicy.FireAtWill));
            for (int tick = 0; tick < 400 && Snapshot.Strikes.Strikes.Count == 0; tick++) Run(1);
            return Assert.Single(Snapshot.Strikes.Strikes);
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
