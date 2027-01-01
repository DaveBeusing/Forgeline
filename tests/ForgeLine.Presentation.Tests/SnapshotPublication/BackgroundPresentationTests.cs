using System.Numerics;
using System.Reflection;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests.SnapshotPublication;

public sealed class BackgroundPresentationTests
{
    private static readonly PlayerId Viewer = new(1);
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    [Theory]
    [InlineData(4, false)]
    [InlineData(24, false)]
    [InlineData(24, true)]
    public void ASnapshotPreparedBesideTheTickIsTheSameAsOnePreparedInside(int processors, bool workers)
    {
        using Battle battle = new(workers);
        var direct = new PresentationSnapshotBuffer();
        battle.Match.Simulation.RegisterTickObserver(battle.CreateExtractor(direct));
        var beside = new PresentationSnapshotBuffer();
        using var background = new BackgroundPresentationExtractor(battle.CreateExtractor(beside), processors);
        battle.Match.Simulation.RegisterTickObserver(background);
        battle.Interaction.SetStrategicOverlay(StrategicOverlayMode.All);
        battle.Interaction.SetOperationsOpen(true);
        bool fought = false;
        for (int tick = 0; tick < 140; tick++)
        {
            battle.Match.Simulation.AdvanceOneTick();
            background.WaitUntilPublished();
            PresentationSnapshot expected = Read(direct), actual = Read(beside);
            Assert.Equal(expected.Tick, actual.Tick);
            Assert.Equal(expected.Instances.ToArray().Select(Plain), actual.Instances.ToArray().Select(Plain));
            Assert.Equal(Describe(expected), Describe(actual));
            fought |= battle.Match.Services.CombatRuntime.Events.Count > 0;
        }
        Assert.True(fought);
        Assert.Equal(0, beside.SkippedTicks);
    }

    // The longest stop is longer than a building takes to fall.
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(25)]
    [InlineData(80)]
    public void RandomDelaysNeitherLoseEventsNorChangeTheMatch(int longestStop)
    {
        string undisturbed;
        using (Battle battle = new())
        {
            for (int tick = 0; tick < 200; tick++) battle.Match.Simulation.AdvanceOneTick();
            undisturbed = Fingerprint(battle.Match);
        }

        using Battle watched = new();
        var direct = new PresentationSnapshotBuffer();
        watched.Match.Simulation.RegisterTickObserver(watched.CreateExtractor(direct));
        var beside = new PresentationSnapshotBuffer();
        var random = new Random(592);
        using var entered = new SemaphoreSlim(0);
        using var resume = new SemaphoreSlim(0);
        using var background = new BackgroundPresentationExtractor(watched.CreateExtractor(beside), 24)
        { BeforePreparation = _ => { entered.Release(); resume.Wait(TimeSpan.FromSeconds(30)); } };
        watched.Match.Simulation.RegisterTickObserver(background);
        for (int tick = 0; tick < 200;)
        {
            watched.Match.Simulation.AdvanceOneTick();
            tick++;
            Assert.True(entered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
            // The preparation stands still while the match goes on.
            for (int stop = random.Next(1, longestStop + 1); stop > 0 && tick < 200; stop--, tick++) watched.Match.Simulation.AdvanceOneTick();
            Assert.True(!beside.TryReadLatest(out PresentationSnapshot current) || current.Tick < watched.Match.Simulation.CurrentTick);
            resume.Release(2);
            background.WaitUntilPublished();
            while (entered.Wait(0, TestContext.Current.CancellationToken)) { }
            while (resume.Wait(0, TestContext.Current.CancellationToken)) { }
            Assert.Equal(watched.Match.Simulation.CurrentTick, Read(beside).Tick);
        }

        Assert.Equal(longestStop > 1, beside.SkippedTicks > 0);
        PresentationSnapshot expected = Read(direct), actual = Read(beside);
        Assert.Equal(expected.Tick, actual.Tick);
        // Shots of skipped ticks still leave their marks and effects.
        Assert.Equal(expected.GroundMarks!.Count, actual.GroundMarks!.Count);
        Assert.Equal(expected.VfxMetrics.TotalSpawned, actual.VfxMetrics.TotalSpawned);
        Assert.Equal(JsonSerializer.Serialize(expected.CombatGroups!.Members, Json), JsonSerializer.Serialize(actual.CombatGroups!.Members, Json));
        Assert.Equal(JsonSerializer.Serialize(expected.Conveyors, Json), JsonSerializer.Serialize(actual.Conveyors, Json));
        Assert.Equal(undisturbed, Fingerprint(watched.Match));
    }

    [Fact]
    public void AFailureOfThePreparationReachesTheSimulationThread()
    {
        using Battle battle = new();
        using var background = new BackgroundPresentationExtractor(battle.CreateExtractor(new()))
        { BeforePreparation = tick => { if (tick.Value == 3) throw new InvalidDataException("Broken picture."); } };
        battle.Match.Simulation.RegisterTickObserver(background);
        for (int tick = 0; tick < 2; tick++)
        {
            battle.Match.Simulation.AdvanceOneTick();
            background.WaitUntilPublished();
        }
        battle.Match.Simulation.AdvanceOneTick();

        Assert.Throws<InvalidDataException>(background.WaitUntilPublished);
        Assert.Throws<InvalidDataException>(background.ThrowIfFailed);
        Assert.Throws<InvalidDataException>(battle.Match.Simulation.AdvanceOneTick);
    }

    [Fact]
    public void TheEndOfTheMatchIsKnownBeforeItsPicture()
    {
        using Battle battle = new();
        using var release = new ManualResetEventSlim();
        var buffer = new PresentationSnapshotBuffer();
        var background = new BackgroundPresentationExtractor(battle.CreateExtractor(buffer))
        { BeforePreparation = tick => { if (tick.Value > 1) release.Wait(); } };
        try
        {
            battle.Match.Simulation.RegisterTickObserver(background);
            battle.Match.Simulation.AdvanceOneTick();
            background.WaitUntilPublished();
            Assert.False(background.Completed!.Value.IsMatchComplete);

            battle.Match.Simulation.Entities.DestroyEntity(battle.Match.GetBase(new(2)).CommandCore);
            battle.Match.Simulation.AdvanceOneTick();

            Assert.True(background.Completed!.Value.IsMatchComplete);
            Assert.Equal(1UL, Read(buffer).Tick.Value);
        }
        finally
        {
            release.Set();
            background.Dispose();
        }
    }

    [Fact]
    public void ComponentsOnlyShareObjectsThatNeverChange()
    {
        // The copy of a tick shares what components refer to. A new entry here needs an object without setters.
        Type[] unchanging = [typeof(string), typeof(NavigationPath)];
        using Battle battle = new();
        for (int tick = 0; tick < 60; tick++) battle.Match.Simulation.AdvanceOneTick();
        var types = AppDomain.CurrentDomain.GetAssemblies().Where(assembly => assembly.GetName().Name!.StartsWith("ForgeLine.", StringComparison.Ordinal))
            .SelectMany(assembly => assembly.GetTypes()).Where(type => type.IsValueType).ToLookup(type => type.FullName);
        foreach (ComponentCount store in battle.Match.Simulation.Entities.GetComponentCounts())
            foreach (Type component in types[store.ComponentType])
                Assert.All(References(component), field => Assert.True(unchanging.Contains(field.FieldType), $"{component.Name}.{field.Name} refers to {field.FieldType.Name}."));

        static IEnumerable<FieldInfo> References(Type type)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (!field.FieldType.IsValueType) yield return field;
                else if (!field.FieldType.IsPrimitive && !field.FieldType.IsEnum)
                    foreach (FieldInfo inner in References(field.FieldType)) yield return inner;
        }
    }

    private static PresentationSnapshot Read(PresentationSnapshotBuffer buffer)
    {
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        return snapshot;
    }

    // Both extractors compose equal deposit fields, but each one its own object.
    private static RenderInstance Plain(RenderInstance instance) => instance with { ResourceField = null };

    private static string Describe(PresentationSnapshot snapshot) => JsonSerializer.Serialize(new object?[]
    {
        snapshot.PlayerExperience, snapshot.PlayerActions, snapshot.Alerts, snapshot.Guidance, snapshot.OperationsCauses, snapshot.Operations,
        snapshot.CombatGroups!.Members, snapshot.Conveyors, snapshot.StrategicOverlay, snapshot.GroundMarks!.Chunks.SelectMany(chunk => chunk.Marks.ToArray()), snapshot.DecalMetrics,
        snapshot.VfxMetrics, snapshot.DockingZones!.Strokes.ToArray(), snapshot.SimulationEntityCount,
        snapshot.Changes!.Changed.Length, snapshot.Changes.Removed.Length, snapshot.Changes.KeepsOrder,
        // Older events expire by the clock, so only the new ones belong to the tick.
        snapshot.WorldAudio!.Events.ToArray().Where(item => item.CreatedAt == snapshot.Tick).Select(item => (item.Cue, item.Entity, item.Position))
    }, Json);

    private static string Fingerprint(MatchRuntime match) =>
        MatchAuthoritativeSnapshot.Capture(match).ComputeSha256();

    // Two groups of tanks that stand opposite each other and fire.
    private sealed class Battle : IDisposable
    {
        private readonly PlayerCommandGateway _commands;

        internal Battle(bool workers = false)
        {
            Match = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 592) with
            {
                Participants = CentralDivideScenario.CreateDefaultParticipants(false, false),
                SchedulerOwnership = workers ? MatchSchedulerOwnership.Runtime : MatchSchedulerOwnership.None
            }, TestContext.Current.CancellationToken);
            _commands = new(Match.Simulation, Match.Services.BuildingCommands, Match.BattlefieldRuntime.MatchStateEntity, 32,
                Match.Intelligence, Match.Services.Weapons, Match.Services.ArtilleryWeapons);
            Vector3 core = Match.Simulation.Entities.GetComponent<WorldTransform>(Match.GetBase(Viewer).CommandCore).Position;
            for (int i = 0; i < 6; i++)
            {
                Spawn(Viewer, core + new Vector3(60 + i * 8, 0, 60));
                Spawn(new(2), core + new Vector3(60 + i * 8, 0, 130));
            }
        }

        internal MatchRuntime Match { get; }
        internal PresentationInteractionState Interaction { get; } = new();

        internal PresentationExtractor CreateExtractor(PresentationSnapshotBuffer buffer) =>
            new(buffer, new PresentationExtractionContext(Match, Viewer, Interaction, _commands));

        public void Dispose() => Match.Dispose();

        private void Spawn(PlayerId owner, Vector3 position)
        {
            Vector3 ground = position;
            if (Match.Terrain.TrySampleHeight(position.X, position.Z, out float height)) ground.Y = height;
            Match.UnitFactory.Create(Match.Services.UnitDefinitions[UnitIds.MainBattleTank], ground, owner);
        }
    }
}
