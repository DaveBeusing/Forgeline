using System.Numerics;
using System.Runtime.CompilerServices;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests.SnapshotPublication;

public sealed class SnapshotChangesTests
{
    [Fact]
    public void TheStoredCoreOfAnInstanceStaysSmall() => Assert.InRange(Unsafe.SizeOf<InstanceCore>(), 1, 64);

    // Half of the time the reader misses snapshots, and every 2,500 ticks another world starts at tick one.
    [Theory]
    [InlineData(1, 10_000)]
    [InlineData(2, 3_000)]
    public void ApplyingChangesGivesTheSameWorldAsAFullSnapshot(int seed, int ticks)
    {
        var random = new Random(seed);
        var buffer = new PresentationSnapshotBuffer();
        var store = new FactionIntelligenceStore();
        var extractor = new PresentationExtractor(buffer, store, new FactionId(1));
        SimulationCoordinator simulation = Start();
        var living = new List<EntityId>();
        var reader = new Reader();
        SimulationContext? completed = null;
        int applied = 0, full = 0;
        for (int tick = 1; tick <= ticks; tick++)
        {
            if (tick % 2_500 == 0) { simulation = Start(); living.Clear(); }
            Change(simulation.Entities, living, random);
            simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            if ((tick / 50 & 1) == 1 && random.Next(3) == 0) continue;
            if (reader.Read(snapshot)) applied++; else full++;
            RenderInstance[] expected = snapshot.Instances.ToArray();
            Assert.Equal(expected.Length, reader.World.Count);
            foreach (RenderInstance instance in expected)
                if (reader.World[instance.Entity] != instance) Assert.Equal(instance, reader.World[instance.Entity]);
            if (tick % 25 == 0) MatchesAnIndependentCapture(completed!, store, snapshot);
        }
        Assert.InRange(applied, ticks / 2, ticks);
        Assert.InRange(full, ticks / 50, ticks);

        SimulationCoordinator Start()
        {
            var next = new SimulationCoordinator();
            next.RegisterSystem(new BattlefieldIntelligenceSystem(store));
            next.RegisterTickObserver(extractor);
            next.RegisterTickObserver(new ContextObserver(context => completed = context));
            return next;
        }
    }

    [Fact]
    public void ALoadedMatchIsReadInFullAndThenFollowedAgain()
    {
        using MatchRuntime played = WorldHoverExtractionTests.CreateScenario();
        var buffer = WorldHoverExtractionTests.Observe(played, new());
        var reader = new Reader();
        for (int i = 0; i < 30; i++) Step(played, buffer, expected: i > 0);
        MatchSaveData save = MatchPersistenceService.CaptureSave(played);
        using MatchRuntime loaded = MatchPersistenceService.RestoreCancellable(save, TestContext.Current.CancellationToken);
        var loadedBuffer = WorldHoverExtractionTests.Observe(loaded, new());
        for (int i = 0; i < 30; i++) Step(loaded, loadedBuffer, expected: i > 0);

        void Step(MatchRuntime match, PresentationSnapshotBuffer source, bool expected)
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(source.TryReadLatest(out PresentationSnapshot snapshot));
            Assert.Equal(expected, reader.Read(snapshot));
            Assert.Equal(snapshot.Instances.ToArray().OrderBy(x => x.Entity), reader.World.Values.OrderBy(x => x.Entity));
        }
    }

    [Fact]
    public void AnEnemyThatIsLostFromSightLeavesTheWorldWithTheSameChange()
    {
        var buffer = new PresentationSnapshotBuffer();
        var store = new FactionIntelligenceStore();
        var simulation = new SimulationCoordinator();
        simulation.RegisterSystem(new BattlefieldIntelligenceSystem(store));
        simulation.RegisterTickObserver(new PresentationExtractor(buffer, store, new FactionId(1)));
        EntityId enemy = Add(simulation.Entities, new(5, 0, 0), 2), scout = Add(simulation.Entities, default, 1);
        simulation.Entities.AddComponent(scout, new VisualSensorState(new(1), 100));
        simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot seen));
        Assert.Contains(seen.Instances, x => x.Entity == enemy);
        simulation.Entities.SetComponent(enemy, new WorldTransform(new(4_000, 0, 4_000), Quaternion.Identity, Vector3.One));
        for (int i = 0; i < 20 && Shows(enemy); i++) simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot lost));
        Assert.Equal([enemy], lost.Changes!.Removed.ToArray());
        Assert.DoesNotContain(lost.Instances, x => x.Entity == enemy);
        // Nothing about the place where the enemy went is handed over.
        Assert.DoesNotContain(lost.Instances, x => x.Transform.Position.X > 1_000);

        bool Shows(EntityId entity) => buffer.TryReadLatest(out PresentationSnapshot now) && now.Instances.Any(x => x.Entity == entity);
    }

    [Fact]
    public void ATickWithoutChangesSharesEverythingAndAllocatesLittle()
    {
        var buffer = new PresentationSnapshotBuffer();
        var simulation = new SimulationCoordinator();
        simulation.RegisterTickObserver(new PresentationExtractor(buffer));
        for (int i = 0; i < 10_000; i++) Add(simulation.Entities, new(i, 0, 0), 1);
        for (int i = 0; i < 64; i++) simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot before));
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++) simulation.AdvanceOneTick();
        bytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / 64;
        Assert.InRange(bytes, 0, 16 * 1024);
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot after));
        Assert.True(after.Changes!.Changed.IsEmpty);
        Assert.True(after.Changes.KeepsOrder);
        Assert.Same(before.Instances.Sections[0].Pages, after.Instances.Sections[0].Pages);
    }

    [Fact]
    public void OneMovedInstanceOnlyReplacesItsOwnPage()
    {
        var buffer = new PresentationSnapshotBuffer();
        var simulation = new SimulationCoordinator();
        simulation.RegisterTickObserver(new PresentationExtractor(buffer));
        EntityId[] entities = [.. Enumerable.Range(0, 1_000).Select(i => Add(simulation.Entities, new(i, 0, 0), 1))];
        simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot before));
        simulation.Entities.SetComponent(entities[300], new WorldTransform(new(-1, 0, 0), Quaternion.Identity, Vector3.One));
        simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot after));
        Assert.Equal([new InstanceChange(300, InstanceChangeKind.Transform)], after.Changes!.Changed.ToArray());
        InstanceCore[][] old = before.Instances.Sections[0].Pages, now = after.Instances.Sections[0].Pages;
        for (int page = 0; page < old.Length; page++) Assert.Equal(page != 1, ReferenceEquals(old[page], now[page]));
        Assert.Same(old[1][44].Features, now[1][44].Features);
        Assert.Equal(300, before.Instances[300].Transform.Position.X);
        Assert.Equal(-1, after.Instances[300].Transform.Position.X);
    }

    // A second extractor that has never seen the world before must publish the same instances. Poses are left out:
    // they continue over time, so a first capture cannot know them.
    private static void MatchesAnIndependentCapture(SimulationContext context, FactionIntelligenceStore store, PresentationSnapshot snapshot)
    {
        var buffer = new PresentationSnapshotBuffer();
        new PresentationExtractor(buffer, store, new FactionId(1)).OnTickCompleted(context);
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot full));
        Assert.Equal(Comparable(full), Comparable(snapshot));

        static RenderInstance[] Comparable(PresentationSnapshot source) =>
            [.. source.Instances.Where(x => !x.VfxFeature.IsSpecified && !x.DecalFeature.IsSpecified).Select(x => x with { MechanicalPose = default })];
    }

    private static void Change(EntityRegistry entities, List<EntityId> living, Random random)
    {
        // Every fourth tick is quiet.
        for (int i = random.Next(4) * random.Next(6); i > 0; i--)
        {
            int kind = random.Next(10);
            if (living.Count < 20 || kind == 0 && living.Count < 700)
            {
                EntityId added = Add(entities, new(random.Next(-200, 200), 0, random.Next(-200, 200)), (uint)random.Next(1, 3));
                if (random.Next(2) == 0) entities.AddComponent(added, new UnitIdentity(UnitIds.MainBattleTank, default));
                if (random.Next(2) == 0) entities.AddComponent(added, HealthState.Full(100));
                if (random.Next(4) == 0) entities.AddComponent(added,
                    new VisualSensorState(entities.GetComponent<IntelligenceSignature>(added).Faction, random.Next(20, 150)));
                living.Add(added);
                continue;
            }
            int index = random.Next(living.Count);
            EntityId entity = living[index];
            if (kind == 1)
            {
                entities.DestroyEntity(entity);
                living.RemoveAt(index);
            }
            else if (kind < 6) entities.SetComponent(entity, new WorldTransform(
                new(random.Next(-200, 200), 0, random.Next(-200, 200)), Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle()), Vector3.One));
            else if (kind < 8 && entities.TryGetComponent(entity, out HealthState _)) entities.SetComponent(entity, new HealthState(random.Next(1, 100), 100));
            else entities.SetComponent(entity, new VisualIdentity((uint)random.Next(1, 5)));
        }
    }

    private static EntityId Add(EntityRegistry entities, Vector3 position, uint faction)
    {
        EntityId entity = entities.CreateEntity();
        entities.AddComponent(entity, new WorldTransform(position, Quaternion.Identity, Vector3.One));
        entities.AddComponent(entity, new VisualIdentity(1));
        entities.AddComponent(entity, new IntelligenceSignature(new(faction), entity.Index));
        return entity;
    }

    private sealed class ContextObserver(Action<SimulationContext> action) : ISimulationTickObserver
    {
        public void OnTickCompleted(SimulationContext context) => action(context);
    }

    /// <summary>Keeps a world of its own and only takes what the changes name, as long as no snapshot was missed.</summary>
    private sealed class Reader
    {
        private InstanceChanges? _last;
        private double _clock;

        internal Dictionary<EntityId, RenderInstance> World { get; } = [];

        internal bool Read(PresentationSnapshot snapshot)
        {
            InstanceChanges changes = Assert.IsType<InstanceChanges>(snapshot.Changes);
            bool follows = changes.Follows(_last);
            double clock = snapshot.Tick.Value * snapshot.TickDuration.TotalSeconds;
            if (follows)
            {
                foreach (EntityId entity in changes.Removed) Assert.True(World.Remove(entity));
                foreach (InstanceChange change in changes.Changed)
                {
                    RenderInstance instance = snapshot.Instances[change.Index];
                    Assert.Equal((change.Kind & InstanceChangeKind.Added) != 0, !World.ContainsKey(instance.Entity));
                    World[instance.Entity] = instance;
                }
                // A pose without a change follows the clock.
                foreach (var (entity, instance) in World)
                    if (instance.MechanicalPose.IsSpecified && instance.MechanicalPose.Seconds == _clock)
                        World[entity] = instance with { MechanicalPose = instance.MechanicalPose with { Seconds = clock } };
            }
            else
            {
                World.Clear();
                foreach (RenderInstance instance in snapshot.Instances) World.Add(instance.Entity, instance);
            }
            _last = changes;
            _clock = clock;
            return follows;
        }
    }
}
