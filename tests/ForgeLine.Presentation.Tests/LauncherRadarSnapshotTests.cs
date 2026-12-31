using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class LauncherRadarSnapshotTests
{
    private static readonly PlayerId Player = new(1);

    [Fact]
    public void TheButtonsSwitchTheRadarAndTheStatusNamesIt()
    {
        using var field = new Field();
        Assert.EndsWith("RADAR WAITS FOR HALT", field.Status(field.Launcher), StringComparison.Ordinal);
        field.Run(110);
        Assert.EndsWith("RADAR ACTIVE", field.Status(field.Launcher), StringComparison.Ordinal);
        Assert.Equal(("RADAR ON", "RADAR OFF"), (field.Title(38), field.Title(39)));
        Assert.Equal("ALREADY ON", field.Item(38).DisabledReason);
        Assert.True(field.Item(39).CanActivate);
        field.Switch(on: false, field.Launcher);
        Assert.EndsWith("RADAR OFF", field.Status(field.Launcher), StringComparison.Ordinal);
        Assert.Equal("ALREADY OFF", field.Item(39).DisabledReason);
        // A jammer in the same selection gets the same order, so the words change.
        field.Select(field.Launcher, field.Jammer);
        Assert.Equal(("TRANSMITTERS ON", "TRANSMITTERS OFF"), (field.Title(38), field.Title(39)));
        field.Select(field.Jammer);
        Assert.Equal(("JAM RADIO LINKS", "STOP JAMMING"), (field.Title(38), field.Title(39)));
    }

    [Fact]
    public void TheTubesRiseSlowlyAndTheAntennaStopsWithTheRadar()
    {
        using var field = new Field();
        Assert.Equal(0, field.Pose.Elevation);
        for (int tick = 0; tick < 120 && field.Pose.Elevation == 0; tick++) field.Run(1);
        Assert.InRange(field.Pose.Elevation, .01f, .1f);
        field.Run(20);
        Assert.Equal(.45f, field.Pose.Elevation, precision: 3);
        double turned = field.Pose.ActiveSeconds;
        field.Run(20);
        Assert.Equal(turned + 1, field.Pose.ActiveSeconds, precision: 3);
        field.Switch(on: false, field.Launcher);
        turned = field.Pose.ActiveSeconds;
        field.Run(20);
        Assert.Equal(turned, field.Pose.ActiveSeconds);
    }

    [Fact]
    public void TheReasonsHaveTheirOwnTexts()
    {
        Assert.Equal("ITS RADAR IS OFF / SWITCH IT ON", FireObstacleText.Get(new(FireObstacle.RadarOff)));
        Assert.Equal("OTHERS ALREADY FIRE AT IT / ORDER IT TO ATTACK", FireObstacleText.Get(new(FireObstacle.Covered)));
    }

    private sealed class Field : IDisposable
    {
        private readonly PresentationInteractionState _interaction = new();
        private readonly PresentationSnapshotBuffer _buffer;
        private readonly MatchRuntime _match;
        private PresentationSnapshot? _snapshot;

        public Field()
        {
            _match = WorldHoverExtractionTests.CreateScenario();
            Vector3 home = Entities.GetComponent<WorldTransform>(_match.GetBase(Player).StartingUnits[0]).Position + new Vector3(0, 0, 14);
            Launcher = _match.UnitFactory.Create(_match.Services.UnitDefinitions[UnitIds.AirDefenceLauncher], home, Player);
            Jammer = _match.UnitFactory.Create(_match.Services.UnitDefinitions[UnitIds.JammingVehicle], home + new Vector3(12, 0, 0), Player);
            _interaction.SetSelection([Launcher]);
            _buffer = WorldHoverExtractionTests.Observe(_match, _interaction);
            Run(1);
        }

        public EntityRegistry Entities => _match.Simulation.Entities;
        public EntityId Launcher { get; }
        public EntityId Jammer { get; }
        public PresentationSnapshot Snapshot => _snapshot!;
        public MechanicalPose Pose => Snapshot.Instances.ToArray().Single(instance => instance.Entity == Launcher).MechanicalPose;

        public void Switch(bool on, params EntityId[] units)
        {
            _match.Simulation.SubmitCommand(new SwitchJammerCommand(Player, units, on, _match.Simulation.CurrentTick), _match.Simulation.CurrentTick.Next());
            Run(2);
        }

        public void Select(params EntityId[] units)
        {
            _interaction.SetSelection(units);
            Run(1);
        }

        public PlayerActionDockItemState Item(int index) => PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, index, Snapshot.PlayerActions);

        public string Title(int index) => PlayerActionDockHudModel.ResolveItemTitle(PlayerActionPanelMode.Tactical, index, Snapshot.PlayerActions);

        public string Status(EntityId unit)
        {
            Select(unit);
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
