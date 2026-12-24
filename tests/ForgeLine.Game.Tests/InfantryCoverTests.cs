using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class InfantryCoverTests
{
    private static readonly PlayerId Blue = new(1);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AnIdleSquadUnderFireRunsIntoCoverOnceAndStays(ulong player)
    {
        using var field = new Field(player);
        EntityId squad = field.Squad();
        field.Run(20);
        Assert.False(field.Entities.HasComponent<CoverReaction>(squad)); // No fire, no move.

        int moves = 0;
        Vector3 start = field.Position(squad);
        float farthest = 0;
        for (int tick = 0; tick < 700; tick++)
        {
            field.Fire(squad);
            field.Run(1);
            farthest = MathF.Max(farthest, Flat(field.Position(squad) - start).Length());
            moves = (int)field.System.Metrics.TotalMoves;
        }

        Assert.Equal(1, moves);
        Assert.Equal(CoverReactionStatus.InCover, field.Entities.GetComponent<CoverReaction>(squad).Status);
        Assert.True(field.Areas.ProtectionAt(field.Position(squad)).DamageMultiplier < 1);
        Assert.InRange(farthest, 1, InfantryCoverSystem.RadiusMeters);
        Assert.False(field.Entities.HasComponent<MovementOrder>(squad));
    }

    [Fact]
    public void OrdersAndTheStaySettingWinOverCover()
    {
        using var field = new Field();
        EntityId squad = field.Squad();
        Vector3 away = field.Position(squad) + new Vector3(0, 0, -60);
        SimulationTick Now() => field.Match.Simulation.CurrentTick;

        field.Submit(new HoldPositionCommand(Blue, [squad], Now()));
        field.FireFor(squad, 60);
        Assert.False(field.Entities.HasComponent<CoverReaction>(squad));

        field.Submit(new StopCombatCommand(Blue, [squad], Now()));
        field.Submit(field.CoverUse(squad, useCover: false));
        field.FireFor(squad, 60);
        Assert.True(field.Entities.HasComponent<StayInPlace>(squad));
        Assert.False(field.Entities.HasComponent<CoverReaction>(squad));

        field.Submit(field.CoverUse(squad, useCover: true));
        field.FireFor(squad, 10);
        Assert.Equal(CoverReactionStatus.Moving, field.Entities.GetComponent<CoverReaction>(squad).Status);

        // A newer move replaces the run and the squad does not turn around while the fire goes on.
        field.Submit(new MoveEntitiesCommand(Blue, [squad], away, Now()));
        field.FireFor(squad, 40);
        Assert.False(field.Entities.HasComponent<CoverReaction>(squad));
        Assert.True(field.TryGetTarget(squad, out Vector3 target));
        Assert.InRange(Flat(target - away).Length(), 0, .1f);
    }

    [Fact]
    public void TheStaySettingEndsARunThatIsUnderWay()
    {
        using var field = new Field();
        EntityId squad = field.Squad();
        field.FireFor(squad, 10);
        Assert.True(field.TryGetTarget(squad, out _));

        field.Submit(field.CoverUse(squad, useCover: false));
        field.FireFor(squad, 10);
        Assert.False(field.TryGetTarget(squad, out _));
        Assert.False(field.Entities.HasComponent<CoverReaction>(squad));
    }

    [Fact]
    public void SquadsTakeDifferentSpots()
    {
        using var field = new Field();
        EntityId[] squads = [field.Squad(), field.Squad(new(3, 0, 0)), field.Squad(new(-3, 0, 0)), field.Squad(new(0, 0, -3))];
        foreach (EntityId squad in squads) field.Fire(squad);
        field.Run(2);

        Vector3[] spots = [.. squads.Select(squad => field.Entities.GetComponent<CoverReaction>(squad).Spot)];
        for (int first = 0; first < spots.Length; first++)
            for (int second = first + 1; second < spots.Length; second++)
                Assert.True(Flat(spots[first] - spots[second]).Length() >= InfantryCoverSystem.SpotSpacingMeters - .01f);
    }

    [Fact]
    public void ASquadDoesNotRunTowardTheFireOrBeyondItsRadius()
    {
        using var field = new Field();
        EntityId towardFire = field.Squad();
        field.FireFor(towardFire, 5, direction: -field.TowardCover);
        Assert.Equal(CoverReactionStatus.NoCover, field.Entities.GetComponent<CoverReaction>(towardFire).Status);
        Assert.False(field.TryGetTarget(towardFire, out _));

        EntityId tooFar = field.Squad(-field.TowardCover * 30);
        field.FireFor(tooFar, 5);
        Assert.False(field.Entities.HasComponent<CoverReaction>(tooFar));
    }

    [Fact]
    public void SearchesPerTickAreLimited()
    {
        using var field = new Field();
        EntityId[] squads = [.. Enumerable.Range(0, InfantryCoverSystem.MaximumSearchesPerTick + 10).Select(_ => field.Squad())];
        foreach (EntityId squad in squads) field.Fire(squad);
        field.Run(1);
        Assert.Equal(InfantryCoverSystem.MaximumSearchesPerTick, field.System.Metrics.Evaluated);
        Assert.Equal(10, squads.Count(squad => !field.Entities.HasComponent<CoverReaction>(squad)));
        field.Run(1);
        Assert.All(squads, squad => Assert.True(field.Entities.HasComponent<CoverReaction>(squad)));
    }

    [Fact]
    public void TheSettingSurvivesSaveAndReplay()
    {
        using var runtime = EngagementPolicyTests.Create();
        var gateway = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands,
            runtime.BattlefieldRuntime.MatchStateEntity, 8, intelligence: runtime.Intelligence,
            weapons: runtime.Services.Weapons, artilleryWeapons: runtime.Services.ArtilleryWeapons);
        runtime.Simulation.RegisterTickObserver(gateway);
        EntityId squad = runtime.GetBase(Blue).StartingUnits.First(unit => runtime.Simulation.Entities.HasComponent<SuppressionProfile>(unit));
        Assert.True(gateway.SubmitCoverUse(Blue, [squad], useCover: false, runtime.Simulation.CurrentTick).Accepted);
        runtime.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
        Assert.True(runtime.Simulation.Entities.HasComponent<StayInPlace>(squad));

        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(
            MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(runtime)));
        using var restored = MatchPersistenceService.Restore(save);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(runtime));
        Assert.True(restored.Simulation.Entities.HasComponent<StayInPlace>(squad));
        string expected = MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256();
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
        Assert.Throws<MatchPersistenceException>(() => MatchPersistenceService.Restore(save with { SchemaVersion = 14 }));
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);

    /// <summary>A real match with squads placed 12 m in front of an authored cover area.</summary>
    private sealed class Field : IDisposable
    {
        private readonly PlayerId _player;
        private readonly EntityId _template;
        private readonly Vector3 _start;
        private bool _templateUsed;

        public Field(ulong player = 1)
        {
            _player = new(player);
            _template = Match.GetBase(_player).StartingUnits.First(unit => Entities.HasComponent<SuppressionProfile>(unit));
            System = Match.Services.InfantryCover;
            Areas = Match.Battlefield.TacticalAreas;
            (_start, TowardCover) = FindStart();
            Run(1); // Tick 0 means "never under fire".
        }

        public MatchRuntime Match { get; } = EngagementPolicyTests.Create();
        public EntityRegistry Entities => Match.Simulation.Entities;
        public InfantryCoverSystem System { get; }
        public TacticalAreaSet Areas { get; }
        public Vector3 TowardCover { get; }

        public EntityId Squad(Vector3 offset = default)
        {
            Vector3 position = _start + offset;
            Assert.True(Match.Terrain.TrySampleHeight(position.X, position.Z, out position.Y));
            EntityId squad = _template;
            if (_templateUsed)
            {
                squad = Entities.CreateEntity();
                Entities.AddComponent(squad, Entities.GetComponent<ControllableEntity>(_template));
                Entities.AddComponent(squad, Entities.GetComponent<Combatant>(_template));
                Entities.AddComponent(squad, Entities.GetComponent<HealthState>(_template));
                Entities.AddComponent(squad, Entities.GetComponent<GroundMovement>(_template));
                Entities.AddComponent(squad, Entities.GetComponent<NavigationAgent>(_template));
                Entities.AddComponent(squad, Entities.GetComponent<SuppressionProfile>(_template));
                Entities.AddComponent(squad, SuppressionState.Clear);
                Entities.AddComponent(squad, new WorldTransform(position, Quaternion.Identity, Vector3.One));
            }
            else
            {
                Entities.SetComponent(squad, Entities.GetComponent<WorldTransform>(squad) with { Position = position });
            }
            _templateUsed = true;
            return squad;
        }

        /// <summary>A light hit: enough to notice the fire, not enough to slow the squad down.</summary>
        public void Fire(EntityId squad, Vector3? direction = null) => Entities.SetComponent(squad,
            new SuppressionState(.05, SuppressionLevel.Normal, Match.Simulation.CurrentTick, Match.Simulation.CurrentTick)
            { FireDirection = direction ?? TowardCover });

        public void FireFor(EntityId squad, int ticks, Vector3? direction = null)
        {
            for (int tick = 0; tick < ticks; tick++) { Fire(squad, direction); Run(1); }
        }

        public PlayerTacticalActionCommand CoverUse(EntityId squad, bool useCover) => PlayerTacticalActionCommand.SetCoverUse(
            _player, [squad], useCover, Match.Simulation.CurrentTick, Match.Intelligence, Match.Services.Weapons, Match.Services.ArtilleryWeapons);

        public bool TryGetTarget(EntityId squad, out Vector3 target)
        {
            bool found = true;
            if (Entities.TryGetComponent(squad, out NavigationPendingPath pending)) target = pending.OriginalOrder.WorldTarget;
            else if (Entities.TryGetComponent(squad, out NavigationRouteState route)) target = route.OriginalOrder.WorldTarget;
            else { found = Entities.TryGetComponent(squad, out MovementOrder order); target = order.WorldTarget; }
            return found;
        }

        public Vector3 Position(EntityId squad) => Entities.GetComponent<WorldTransform>(squad).Position;
        public void Submit(ISimulationCommand command) => Match.Simulation.SubmitCommand(command, Match.Simulation.CurrentTick.Next());
        public void Run(int ticks) => Match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        public void Dispose() => Match.Dispose();

        private (Vector3 Start, Vector3 TowardCover) FindStart()
        {
            NavigationGrid grid = Match.Services.Navigation.World.Grid;
            NavigationCapabilities capabilities = Entities.GetComponent<NavigationAgent>(_template).Capabilities;
            foreach (TacticalAreaDefinition area in Areas.Areas.Where(area => area.InfantryDamageMultiplier < 1))
                foreach (float side in new[] { -1f, 1f })
                {
                    float x = (area.Bounds.Minimum.X + area.Bounds.Maximum.X) / 2;
                    float edge = side < 0 ? area.Bounds.Minimum.Z : area.Bounds.Maximum.Z;
                    var start = new Vector3(x, 0, edge + side * 12);
                    bool clear = true;
                    for (int dx = -12; dx <= 12 && clear; dx += 4)
                        for (int along = -50; along <= 24 && clear; along += 4)
                            clear = grid.TryWorldToCell(start + new Vector3(dx, 0, -side * along), out var cell) && grid.IsTraversable(cell, capabilities) &&
                                (along > 8 || Areas.ProtectionAt(start + new Vector3(dx, 0, -side * along)).DamageMultiplier >= 1);
                    if (clear) return (start, new(0, 0, -side));
                }
            throw new InvalidOperationException("No open ground in front of a cover area.");
        }
    }
}
