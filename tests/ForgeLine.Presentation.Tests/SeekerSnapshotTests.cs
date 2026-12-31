using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SeekerSnapshotTests
{
    private static readonly PlayerId Player = new(1), Enemy = new(2);

    [Fact]
    public void TheOwnerSeesTheCircleCloseUntilTheMissileLeaves()
    {
        using var field = new Field(Player);
        List<float> progress = [];
        for (int tick = 0; tick < 120 && field.Entities.GetComponentCount<SeekingMissile>() == 0; tick++)
        {
            field.Run(1);
            if (field.Snapshot.Seekers.Locks.SingleOrDefault(view => view.Unit == field.Team) is { Unit.IsValid: true } view) progress.Add(view.Progress);
        }
        Assert.Equal(1, field.Entities.GetComponentCount<SeekingMissile>());
        Assert.True(progress.Count > 20 && progress.SequenceEqual(progress.Order()));
        Assert.InRange(progress[^1], .9f, 1);
    }

    [Fact]
    public void OnlySelectedTeamsGetALineToTheTarget()
    {
        using var field = new Field(Player);
        while (field.Snapshot.Seekers.Locks.Count == 0) field.Run(1);
        field.Run(10);
        (Vector3 Start, Vector4 Color)[] lines = field.Lines();
        Assert.Contains(lines, static line => line.Color == SeekerSnapshot.LockingColor);
        Assert.Contains(lines, static line => line.Color == SeekerSnapshot.LineColor);
        field.Select([]);
        field.Run(1);
        lines = field.Lines();
        Assert.Contains(lines, static line => line.Color == SeekerSnapshot.LockingColor);
        Assert.DoesNotContain(lines, static line => line.Color == SeekerSnapshot.LineColor);
    }

    [Fact]
    public void TheReasonsHaveTheirOwnTexts()
    {
        Assert.Equal("LOCKING ON / LET IT STAND STILL", FireObstacleText.Get(new(FireObstacle.LockingOn)));
        Assert.Equal("TARGET FLIES TOO HIGH / WAIT UNTIL IT COMES LOWER", FireObstacleText.Get(new(FireObstacle.TooHigh)));
    }

    [Fact]
    public void TheOtherSideDoesNotSeeIt()
    {
        using var field = new Field(Enemy);
        for (int tick = 0; tick < 60; tick++)
        {
            field.Run(1);
            Assert.Empty(field.Snapshot.Seekers.Locks);
        }
    }

    private sealed class Field : IDisposable
    {
        private readonly PresentationInteractionState _interaction = new();
        private readonly PresentationSnapshotBuffer _buffer;
        private readonly MatchRuntime _match;
        private PresentationSnapshot? _snapshot;

        /// <summary>A team and a drone of the other side above it. The view belongs to the first player.</summary>
        public Field(PlayerId owner)
        {
            _match = WorldHoverExtractionTests.CreateScenario();
            Vector3 home = Entities.GetComponent<WorldTransform>(_match.GetBase(Player).StartingUnits[0]).Position + new Vector3(0, 0, 14);
            var armed = new List<EntityId>();
            foreach (EntityId unit in Entities.Query<FirePolicyState>(QueryIterationOrder.StableByEntityIndex)) armed.Add(unit);
            foreach (EntityId unit in armed) Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            Team = _match.UnitFactory.Create(_match.Services.UnitDefinitions[UnitIds.AirDefenceTeam], home, owner);
            Entities.SetComponent(Team, new FirePolicyState(FirePolicy.FireAtWill));
            _match.UnitFactory.Create(_match.Services.UnitDefinitions[UnitIds.ReconDrone], home + new Vector3(0, 0, 90), owner == Player ? Enemy : Player);
            Select([Team]);
            _buffer = WorldHoverExtractionTests.Observe(_match, _interaction);
            Run(1);
        }

        public EntityRegistry Entities => _match.Simulation.Entities;
        public EntityId Team { get; }
        public PresentationSnapshot Snapshot => _snapshot!;

        public void Select(EntityId[] units) => _interaction.SetSelection(units);

        public (Vector3 Start, Vector4 Color)[] Lines()
        {
            var world = new RenderWorld();
            Assert.True(world.Update(_buffer));
            var draw = new DebugDraw { Enabled = true };
            Snapshot.Seekers.Draw(draw, world, 1);
            return [.. draw.Lines.ToArray().Select(static line => (line.Start, line.Color))];
        }

        public void Run(int ticks)
        {
            for (int tick = 0; tick < ticks; tick++) _match.Simulation.AdvanceOneTick();
            if (_buffer.TryReadLatest(out PresentationSnapshot latest)) _snapshot = latest;
        }

        public void Dispose() => _match.Dispose();
    }
}
