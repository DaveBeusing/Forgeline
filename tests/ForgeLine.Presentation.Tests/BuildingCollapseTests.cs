using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class BuildingCollapseTests
{
    private static readonly RenderTransform Hall = new(new(100, 6, 50), Quaternion.Identity, new(26, 12, 24));

    [Fact]
    public void EveryBuildingFallsSteadilyAndEndsBelowTheGround()
    {
        foreach (BuildingId building in new[] { BuildingIds.CommandCore, BuildingIds.PowerPlant, BuildingIds.VehicleFactory, BuildingIds.SupplyDepot })
        {
            Assert.InRange(BuildingCollapse.DurationSeconds(Hall), 1, 3);
            Assert.Equal(Hall.Position.Y, BuildingCollapse.Evaluate(building, Hall, 0).Position.Y);
            float last = Hall.Position.Y;
            for (int i = 1; i <= 60; i++)
            {
                RenderTransform pose = BuildingCollapse.Evaluate(building, Hall, i / 60f);
                Assert.True(pose.Position.Y <= last + .0001f);
                last = pose.Position.Y;
            }
            RenderTransform end = BuildingCollapse.Evaluate(building, Hall, 1);
            for (int x = -1; x <= 1; x += 2)
            for (int z = -1; z <= 1; z += 2)
                Assert.True((end.Position + Vector3.Transform(new Vector3(x * 13, 6, z * 12), end.Rotation)).Y < 0);
        }
        Assert.True(BuildingCollapse.DurationSeconds(Hall) > BuildingCollapse.DurationSeconds(Hall with { Scale = new(12, 8, 12) }));
        Assert.True(BuildingCollapse.DustBursts(Hall) > BuildingCollapse.DustBursts(Hall with { Scale = new(12, 8, 12) }));
    }

    [Fact]
    public void VisibleBuildingCollapsesOnceAndLeavesOnlyTheWreck()
    {
        var match = new Match();
        EntityId building = match.AddBuilding();
        match.Tick(2);
        EntityId wreck = match.Destroy(building);
        match.Tick(1);
        RenderInstance falling = Assert.Single(match.Collapsing());
        Assert.Equal(BuildingPresentationState.Critical, falling.BuildingFeature.State);
        Assert.True(falling.BuildingFeature.IsDestroyed);
        Assert.False(falling.Selectable.IsSelectable);
        Assert.Contains(match.Instances(), x => x.Entity == wreck);
        float height = falling.Transform.Position.Y;
        match.Tick(20);
        RenderInstance later = Assert.Single(match.Collapsing());
        Assert.Equal(falling.Entity, later.Entity);
        Assert.True(later.Transform.Position.Y < height);
        Assert.Contains(match.Instances(), x => x.VfxFeature.Kind == VfxEffectKind.DestructionDustCloud);
        match.Tick(60);
        Assert.Empty(match.Collapsing());
        Assert.Contains(match.Instances(), x => x.Entity == wreck);
    }

    [Fact]
    public void LoadedWreckNeitherCollapsesNorExplodesAgain()
    {
        var match = new Match(observe: false);
        match.Destroy(match.AddBuilding());
        match.Tick(5);
        match.Observe();
        match.Tick(1);
        Assert.Empty(match.Collapsing());
        Assert.DoesNotContain(match.Instances(), x => x.VfxFeature.Kind == VfxEffectKind.ExplosionBuilding);
        Assert.Contains(match.Instances(), x => x.BuildingFeature.State == BuildingPresentationState.Destroyed);
    }

    [Fact]
    public void LosingSightEndsTheCollapseAndSightGainedLaterShowsTheWreck()
    {
        var match = new Match(intelligence: true);
        EntityId unseen = match.AddBuilding(faction: 2);
        match.Tick(3);
        EntityId wreck = match.Destroy(unseen, faction: 2);
        match.Tick(3);
        EntityId sensor = match.AddSensor();
        match.Tick(2);
        Assert.Contains(match.Instances(), x => x.Entity == wreck);
        Assert.Empty(match.Collapsing());

        EntityId seen = match.AddBuilding(faction: 2, position: new(20, 6, 0));
        match.Tick(3);
        match.Destroy(seen, faction: 2);
        match.Tick(1);
        Assert.Single(match.Collapsing());
        match.Simulation.Entities.DestroyEntity(sensor);
        match.Tick(1);
        Assert.Empty(match.Collapsing());
        match.AddSensor();
        match.Tick(2);
        Assert.Empty(match.Collapsing());
    }

    [Fact]
    public void CollapsingCopyIsNeitherOnTheMinimapNorABuildingSymbol()
    {
        var feature = new BuildingFeaturePresentationMetadata(BuildingIds.CommandCore, BuildingPresentationState.Critical) { IsCollapsing = true };
        Assert.True(feature.IsDestroyed);
        Assert.NotEqual(feature, feature with { IsCollapsing = false });
        Assert.Equal(BuildingPresentationCatalog.ResolveMeshAssetId(feature with { IsCollapsing = false }, BuildingAssetLod.Lod0),
            BuildingPresentationCatalog.ResolveMeshAssetId(feature, BuildingAssetLod.Lod0));
    }

    [Fact]
    public void TenSimultaneousCollapsesStayInsideTheEffectBudget()
    {
        var match = new Match();
        EntityId[] buildings = Enumerable.Range(0, 10).Select(i => match.AddBuilding(position: new(i % 5 * 40, 6, i / 5 * 40))).ToArray();
        match.Tick(2);
        foreach (EntityId building in buildings) match.Destroy(building);
        var particles = EffectSubmission.ParticleEffectSubmissionTests.Create();
        var budget = new ParticleSettings(ParticleQuality.Medium);
        var world = new RenderWorld();
        var camera = new RtsCamera(new() { InitialTarget = new(80, 0, 20), InitialDistance = 200, MaximumDistance = 2000 });
        for (int tick = 0; tick < 60; tick++)
        {
            match.Tick(1);
            Assert.True(world.Update(match.Snapshots));
            particles.Prepare(world, camera, 1920, 1080, .05, false);
            Assert.InRange(particles.Diagnostics.ActiveParticles, 1, 2048);
            Assert.InRange(particles.Diagnostics.ScreenCoverage, 0, budget.MaximumScreenCoverage + budget.MaximumSmokeCoverage);
            Assert.True(match.Collapsing().Length <= 10);
        }
        Assert.Equal(0UL, match.Snapshot.VfxMetrics.TotalDropped);
    }

    private sealed class Match
    {
        private readonly FactionIntelligenceStore? _intelligence;
        internal SimulationCoordinator Simulation { get; } = new();
        internal PresentationSnapshotBuffer Snapshots { get; } = new();

        internal Match(bool intelligence = false, bool observe = true)
        {
            if (intelligence)
            {
                _intelligence = new(new IntelligenceGridSettings { CellSizeMeters = 16 });
                Simulation.RegisterSystem(new BattlefieldIntelligenceSystem(_intelligence));
            }
            if (observe) Observe();
        }

        internal PresentationSnapshot Snapshot { get { Assert.True(Snapshots.TryReadLatest(out var snapshot)); return snapshot!; } }
        internal void Observe()
        {
            var extractor = _intelligence is null ? new PresentationExtractor(Snapshots)
                : new PresentationExtractor(Snapshots, _intelligence, new(1), new AxisAlignedBounds(new(-64, -1, -64), new(64, 1, 64)));
            if (Simulation.CurrentTick.Value == 0) Simulation.RegisterTickObserver(extractor); else Simulation.AttachTickObserver(extractor);
        }
        internal void Tick(int count) { for (int i = 0; i < count; i++) Simulation.AdvanceOneTick(); }
        internal RenderInstance[] Instances() => Snapshot.Instances.ToArray();
        internal RenderInstance[] Collapsing() => Instances().Where(x => x.BuildingFeature.IsCollapsing).ToArray();

        internal EntityId AddSensor()
        {
            EntityId sensor = Simulation.Entities.CreateEntity();
            Simulation.Entities.AddComponent(sensor, new WorldTransform(Vector3.Zero, Quaternion.Identity, Vector3.One));
            Simulation.Entities.AddComponent(sensor, new VisualSensorState(new(1), rangeMeters: 50));
            return sensor;
        }

        internal EntityId AddBuilding(uint faction = 1, Vector3? position = null)
        {
            EntityId building = Base(position ?? new(0, 6, 0), faction);
            Simulation.Entities.AddComponent(building, new CompletedBuilding(BuildingIds.VehicleFactory, new(1), SimulationTick.Zero));
            Simulation.Entities.AddComponent(building, new HealthState(20, 100));
            return building;
        }

        internal EntityId Destroy(EntityId building, uint faction = 1)
        {
            Vector3 position = Simulation.Entities.GetComponent<WorldTransform>(building).Position;
            Simulation.Entities.DestroyEntity(building);
            EntityId wreck = Base(position, faction);
            Simulation.Entities.AddComponent(wreck, new BuildingWreckPresentationIdentity(BuildingIds.VehicleFactory, new(1)));
            return wreck;
        }

        private EntityId Base(Vector3 position, uint faction)
        {
            EntityId entity = Simulation.Entities.CreateEntity();
            Simulation.Entities.AddComponent(entity, new WorldTransform(position, Quaternion.Identity, new(26, 12, 24)));
            Simulation.Entities.AddComponent(entity, new VisualIdentity(1));
            if (_intelligence is not null) Simulation.Entities.AddComponent(entity, new IntelligenceSignature(new(faction), identityKey: entity.Index + 1));
            return entity;
        }
    }
}
