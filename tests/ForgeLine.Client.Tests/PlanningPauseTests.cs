using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Presentation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class PlanningPauseTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly PlayerId Player = new(1);

    [Fact]
    public void OrdersOfEveryKindTakeEffectInOrderOnTheFirstTickAfterThePause()
    {
        using var match = new Match();
        SimulationTick paused = match.PauseForPlanning();
        ClientSubmissionCompletion[] completions = match.SubmitPlan(paused);

        Assert.All(completions, completion => Assert.True(completion.Accepted));
        Assert.All(completions, completion => Assert.Equal(paused.Next(), completion.Receipt!.Value.TargetTick));
        Assert.Equal(paused, match.Host.CurrentTick);
        Assert.False(match.Host.CommandResults.TryRead(out _));

        Assert.True(match.Host.PlanningPause.TrySetPaused(false));
        Assert.True(match.Host.WaitForTickAtLeast(paused.Next(), Timeout));
        foreach (ClientSubmissionCompletion completion in completions)
        {
            Assert.True(match.Host.CommandResults.TryRead(out var result));
            Assert.Equal(completion.Receipt!.Value.CorrelationId, result.CorrelationId);
            Assert.Equal(paused.Next(), result.ResolvedAtTick);
            // Only the last order names a unit of the opponent.
            Assert.Equal(completion == completions[^1] ? PlayerCommandFeedbackState.Rejected : PlayerCommandFeedbackState.Accepted,
                result.State);
        }
        Assert.False(match.Host.CommandResults.TryRead(out _));
        match.Host.Dispose();
        EntityRegistry entities = match.Runtime.Simulation.Entities;
        Assert.Equal(match.Rally, entities.GetComponent<UnitProductionRallyPoint>(match.Factory).WorldPosition);
        Assert.Equal(ProductionPriority.High, entities.GetComponent<UnitProductionRequest>(match.Request).Priority);
        Assert.Equal(1, entities.GetComponentCount<ConstructionSite>());
    }

    [Fact]
    public void SavingAPlanAndReplayingItReproduceTheSameState()
    {
        using var match = new Match();
        SimulationTick paused = match.PauseForPlanning();
        match.SubmitPlan(paused);

        // The menu takes the pause over before the client captures a save.
        Assert.True(match.Host.MenuPause.TrySetPaused(true));
        Assert.True(match.Host.PlanningPause.TrySetPaused(false));
        Assert.True(match.Host.WaitForSettledPause(Timeout));
        Assert.Equal(paused, match.Host.CurrentTick);
        MatchSaveData planned = MatchPersistenceService.CaptureSave(match.Runtime);
        using MatchRuntime restored = MatchPersistenceService.Restore(MatchPersistenceSerializer.DeserializeSave(
            MatchPersistenceSerializer.SerializeSave(planned)), match.Resolve);
        Assert.Equal(planned.StateSha256, Hash(restored));

        match.Host.Dispose();
        foreach (MatchRuntime runtime in new[] { match.Runtime, restored })
        {
            runtime.Simulation.ExecuteControlCommand(
                new SetMatchPausedCommand(runtime.BattlefieldRuntime.MatchStateEntity, false));
            runtime.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        }
        string expected = Hash(match.Runtime);
        Assert.Equal(expected, Hash(restored));
        using MatchRuntime replayed = MatchPersistenceService.PlayReplay(MatchPersistenceSerializer.DeserializeReplay(
            MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(match.Runtime))), match.Resolve);
        Assert.Equal(expected, Hash(replayed));
    }

    [Fact]
    public void ThePausedTickIsExtractedAgainOnlyWhenThePlayerChangedSomething()
    {
        using var match = new Match();
        SimulationTick paused = match.PauseForPlanning();
        EntityId unit = match.Runtime.GetBase(Player).StartingUnits[0];
        PresentationSnapshot before = match.WaitForSnapshot(snapshot => snapshot.PlayerActions?.IsPlanning == true);
        Assert.Null(before.PlayerActions!.Tactical);
        int recorded = match.Runtime.Replay.CaptureCommands().Count;

        match.Interaction.SetSelection([unit]);
        PresentationSnapshot selected = match.WaitForSnapshot(snapshot => snapshot.PlayerActions?.Tactical is not null);
        Assert.Equal(paused, selected.Tick);
        Assert.NotSame(before, selected);

        // Repeating the same request every frame must not extract anything.
        for (int frame = 0; frame < 10; frame++)
        {
            match.Interaction.SetSelection([unit]);
            match.Interaction.SetHover(EntityId.Invalid, SimulationSessionId.None);
            Thread.Sleep(20);
        }
        Assert.True(match.Snapshots.TryReadLatest(out var latest));
        Assert.Same(selected, latest);

        // Each accepted order refreshes the panel, which stays usable.
        match.Submit(gateway => gateway.SubmitMovement(Player, [unit], match.Destination, paused, FormationTemplate.Compact));
        PresentationSnapshot planned = match.WaitForSnapshot(snapshot => !ReferenceEquals(snapshot, selected));
        Assert.Equal(0, planned.PlayerActions!.PendingCommandCount);

        // The regular menu does not extract the match.
        Assert.True(match.Host.MenuPause.TrySetPaused(true));
        Assert.True(match.Host.PlanningPause.TrySetPaused(false));
        Assert.True(match.Host.WaitForSettledPause(Timeout));
        match.Interaction.SetSelection([]);
        Thread.Sleep(100);
        Assert.True(match.Snapshots.TryReadLatest(out latest));
        Assert.Same(planned, latest);
        Assert.Equal(paused, match.Host.CurrentTick);
        // Only the order itself was recorded.
        Assert.Equal(recorded + 1, match.Runtime.Replay.CaptureCommands().Count);
    }

    [Fact]
    public void AFullCommandBoundaryRefusesFurtherPlannedOrders()
    {
        using var match = new Match(maximumOutstanding: 3);
        SimulationTick paused = match.PauseForPlanning();
        EntityId unit = match.Runtime.GetBase(Player).StartingUnits[0];
        ClientSubmissionCompletion Move() => match.Submit(gateway =>
            gateway.SubmitMovement(Player, [unit], match.Destination, paused, FormationTemplate.Compact));
        for (int order = 0; order < 3; order++) Assert.True(Move().Accepted);

        ClientSubmissionCompletion refused = Move();
        Assert.False(refused.Accepted);
        Assert.Equal(PlayerCommandSubmissionFailure.BoundaryFull, refused.Receipt!.Value.Failure);

        Assert.True(match.Host.PlanningPause.TrySetPaused(false));
        Assert.True(match.Host.WaitForTickAtLeast(paused.Next(), Timeout));
        for (int order = 0; order < 3; order++) Assert.True(match.Host.CommandResults.TryRead(out _));
        Assert.False(match.Host.CommandResults.TryRead(out _));
        Assert.True(Move().Accepted);
    }

    [Fact]
    public void TheSameCommandsAtTheSameTicksGiveTheSameStateAtEveryPlayerSpeed()
    {
        string? expected = null;
        foreach (double speed in GameSpeed.Steps.ToArray())
        {
            using var match = new Match(started: runtime =>
            {
                EntityId unit = runtime.GetBase(Player).StartingUnits[0];
                Vector3 position = runtime.Simulation.Entities.GetComponent<WorldTransform>(unit).Position;
                foreach (ulong tick in new ulong[] { 5, 12 })
                    runtime.Simulation.SubmitCommand(new MoveEntitiesCommand(Player, [unit],
                        position + new Vector3(tick * 4, 0, 20), SimulationTick.Zero), new SimulationTick(tick));
            });
            Assert.True(match.Host.TrySetPlayerSpeed(speed));
            Assert.True(match.Host.WaitForTickAtLeast(new(20), Timeout));
            Assert.Equal(speed, match.Host.CaptureControlStatus().RequestedSpeed);
            match.Host.Dispose();
            Assert.True(match.Runtime.Simulation.CurrentTick.Value <= 60);
            match.Runtime.Simulation.RunTicks(60 - match.Runtime.Simulation.CurrentTick.Value, TestContext.Current.CancellationToken);
            string actual = Hash(match.Runtime);
            expected ??= actual;
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void PlayersMayChooseOnlyTheOfferedSpeeds()
    {
        using var match = new Match();
        // Offered to developers only, or not at all.
        Assert.False(match.Host.TrySetPlayerSpeed(.25));
        Assert.False(match.Host.TrySetPlayerSpeed(3));
        Assert.False(match.Host.TrySetPlayerSpeed(double.NaN));
        Assert.Equal(1, match.Host.CaptureControlStatus().RequestedSpeed);
        Assert.False(match.Host.CaptureControlStatus().DeveloperActivated);

        // A choice made during a pause applies without letting time run.
        SimulationTick paused = match.PauseForPlanning();
        Assert.True(match.Host.TrySetPlayerSpeed(4));
        Assert.True(SpinWait.SpinUntil(() => match.Host.CaptureControlStatus().RequestedSpeed == 4, Timeout));
        Assert.Equal(paused, match.Host.CurrentTick);
        Assert.Equal(4, match.Host.CaptureTelemetry().Speed);
        Assert.Equal(TimeSpan.FromMilliseconds(50), match.Host.CaptureControlStatus().TickDuration);
    }

    private static string Hash(MatchRuntime runtime) => MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256();

    private sealed class Match : IDisposable
    {
        private readonly MatchComposition _composition;

        internal Match(int maximumOutstanding = 32, Action<MatchRuntime>? started = null)
        {
            MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7472);
            MatchComposition basis = settings.Composition;
            _composition = basis with
            {
                Key = "planning-pause",
                CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
                {
                    var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
                    if (start.Player != Player) return result;
                    var inventory = inventories.CreateInventory(new InventorySpecification(1000));
                    Factory = entities.CreateEntity();
                    entities.AddComponent(Factory, new UnitProductionFacility(inventory, UnitProductionCapability.Vehicle,
                        start.Player, Vector3.Zero, SimulationTick.Zero));
                    Request = entities.CreateEntity();
                    entities.AddComponent(Request, new UnitProductionRequest(Factory, UnitIds.ScoutVehicle,
                        ProductionPriority.Normal, SimulationTick.Zero));
                    return result;
                }
            };
            Runtime = MatchRuntime.Create(settings with
            {
                Composition = _composition,
                Participants = CentralDivideScenario.CreateDefaultParticipants(false, false)
            }, TestContext.Current.CancellationToken);
            var gateway = new PlayerCommandGateway(Runtime.Simulation, Runtime.Services.BuildingCommands,
                Runtime.BattlefieldRuntime.MatchStateEntity, maximumOutstanding, Runtime.Intelligence,
                Runtime.Services.Weapons, Runtime.Services.ArtilleryWeapons);
            _extractor = new BackgroundPresentationExtractor(new PresentationExtractor(Snapshots,
                new PresentationExtractionContext(Runtime, Player, Interaction, gateway)));
            Runtime.Simulation.RegisterTickObserver(gateway);
            Runtime.Simulation.RegisterTickObserver(_extractor);
            started?.Invoke(Runtime);
            Host = new ClientSimulationHost(Runtime, gateway, Snapshots, presentation: _extractor);
            Vector3 core = Runtime.Simulation.Entities.GetComponent<WorldTransform>(Runtime.GetBase(Player).CommandCore).Position;
            Destination = core + new Vector3(80, 0, 40);
        }

        private readonly BackgroundPresentationExtractor _extractor;

        internal MatchRuntime Runtime { get; }
        internal ClientSimulationHost Host { get; }
        internal PresentationSnapshotBuffer Snapshots { get; } = new();
        internal PresentationInteractionState Interaction { get; } = new();
        internal EntityId Factory { get; private set; }
        internal EntityId Request { get; private set; }
        internal Vector3 Destination { get; }
        internal Vector3 Rally { get; } = new(80, 0, 120);

        internal MatchComposition Resolve(string key) =>
            key == _composition.Key ? _composition : throw new InvalidOperationException(key);

        internal SimulationTick PauseForPlanning()
        {
            Assert.True(Host.WaitForTickAtLeast(new(3), Timeout));
            Assert.True(Host.PlanningPause.TrySetPaused(true));
            Assert.True(Host.WaitForPauseState(true, Timeout));
            return Host.CurrentTick;
        }

        internal ClientSubmissionCompletion Submit(Func<PlayerCommandGateway, PlayerCommandSubmissionReceipt> submission)
        {
            Assert.True(Host.TrySubmit(Host.SessionId, submission));
            Assert.True(Host.WaitForSubmissionCompletion(Timeout, out var completion));
            return completion;
        }

        internal ClientSubmissionCompletion[] SubmitPlan(SimulationTick tick)
        {
            SkirmishStartingBase own = Runtime.GetBase(Player);
            EntityId first = own.StartingUnits[0], second = own.StartingUnits[1];
            EntityId foreign = Runtime.GetBase(new PlayerId(2)).StartingUnits[0];
            Vector3 site = FindPlacement();
            return
            [
                Submit(gateway => gateway.SubmitMovement(Player, [first], Destination, tick, FormationTemplate.Compact)),
                Submit(gateway => gateway.SubmitQueuedOrders(Player, [first], Destination + new Vector3(20, 0, 0),
                    EntityId.Invalid, QueuedOrderKind.Move, QueuedOrderEdit.Append, false, tick)),
                Submit(gateway => gateway.SubmitAttackMove(Player, [second], Destination, tick, FormationTemplate.Compact)),
                Submit(gateway => gateway.SubmitBuild(Player, BuildingIds.PowerPlant, site, BuildingOrientation.North,
                    own.CommandCore, tick)),
                Submit(gateway => gateway.SubmitUnitProductionPriority(Player, Request, ProductionPriority.High, tick)),
                Submit(gateway => gateway.SubmitUnitProductionRallyPoint(Player, Factory, Rally, tick)),
                Submit(gateway => gateway.SubmitLogisticsStockPolicy(Player, own.CommandCore, ResourceIds.Steel, 10, 50, 100,
                    LogisticsStockPriority.High, true, tick)),
                Submit(gateway => gateway.SubmitMovement(Player, [foreign], Destination, tick, FormationTemplate.Compact))
            ];
        }

        internal PresentationSnapshot WaitForSnapshot(Func<PresentationSnapshot, bool> condition)
        {
            PresentationSnapshot? found = null;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Host.ThrowIfFaulted();
                if (!Snapshots.TryReadLatest(out var snapshot) || !condition(snapshot)) return false;
                found = snapshot;
                return true;
            }, Timeout));
            return found!;
        }

        private Vector3 FindPlacement()
        {
            Vector3 core = Runtime.Simulation.Entities.GetComponent<WorldTransform>(Runtime.GetBase(Player).CommandCore).Position;
            for (int x = 60; x < 500; x += 35)
                for (int z = -300; z < 300; z += 35)
                    if (Runtime.Services.BuildingPlacement.Evaluate(Runtime.Simulation.Entities, Player, BuildingIds.PowerPlant,
                        core + new Vector3(x, 0, z), BuildingOrientation.North).IsValid) return core + new Vector3(x, 0, z);
            throw new InvalidOperationException("No valid test placement found.");
        }

        public void Dispose()
        {
            Host.Dispose();
            _extractor.Dispose();
            Runtime.Dispose();
        }
    }
}
