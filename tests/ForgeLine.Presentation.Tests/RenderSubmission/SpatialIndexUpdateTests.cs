using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation.RenderSubmission;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionReferenceTests;

namespace ForgeLine.Presentation.Tests.RenderSubmission;

[Collection("Instance submission allocations")]
public sealed class SpatialIndexUpdateTests
{
    [Theory]
    [InlineData(.005f, true)]
    [InlineData(.02f, false)]
    public void CandidateThresholdKeepsTheSameConservativePlaneSlack(float outside, bool expected)
    {
        RenderInstance root = Root(0, Vector3.Zero);
        root = root with { Transform = root.Transform with { Position = new(15 + SweptBounds.RestRadius(root) + outside, 0, 0) } };
        var index = new SpatialSubmissionIndex();
        index.Update(CreateWorld([root]));
        ViewFrustum view = Around(Vector3.Zero);
        index.Query(view, 1);
        Assert.Equal(expected, index.IsCandidate(0));
        Assert.Equal(expected, index.HasAtLeastCandidates(view, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(1023)]
    [InlineData(1024)]
    [InlineData(1025)]
    public void CandidateThresholdMatchesFullQueryIncludingPartialGroupsAndUnknownBounds(int count)
    {
        RenderInstance[] roots = [.. Enumerable.Range(0, count).Select(i => Root(i, i % 3 == 0 ? new(5000, 0, 0) : Vector3.Zero))];
        if (count > 0) roots[^1] = roots[^1] with { Transform = roots[^1].Transform with { Position = new(float.NaN) } };
        var index = new SpatialSubmissionIndex();
        index.Update(CreateWorld(roots));
        ViewFrustum view = Around(Vector3.Zero);
        index.Query(view, count);
        int accepted = Enumerable.Range(0, count).Count(index.IsCandidate);
        if (count > 0) Assert.True(index.IsCandidate(count - 1));
        foreach (int minimum in new[] { 0, 1, 7, 8, 9, 63, 64, 65, accepted, accepted + 1, 1023, 1024, 1025, count + 1 })
            Assert.Equal(accepted >= minimum, index.HasAtLeastCandidates(view, minimum));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.HasAtLeastCandidates(view, -1));
    }

    [Fact]
    public void ThresholdProbePreservesAllViewResultsAndDoesNotAllocate()
    {
        const int count = 1025;
        var index = new SpatialSubmissionIndex();
        index.Update(CreateWorld([.. Enumerable.Range(0, count).Select(i => Root(i, new(i % 3 * 5000, 0, 0)))]));
        ViewFrustum[] views = [Around(Vector3.Zero), Around(new(5000, 0, 0))];
        index.Query(views, count);
        int[] candidates = [.. Enumerable.Range(0, count).Select(index.CandidateViews)];
        ulong[] words = [.. Enumerable.Range(0, (count + 63) / 64).Select(index.CandidateWord)];
        int[] rejectedRoots = [.. Enumerable.Range(0, views.Length).Select(index.RejectedRootsOf)];
        int[] rejectedGroups = [.. Enumerable.Range(0, views.Length).Select(index.RejectedGroupsOf)];
        int[] enumerated = Enumerate();
        long retained = index.RetainedBytes;
        ViewFrustum probe = Around(new(10000, 0, 0));
        for (int i = 0; i < 2000; i++) _ = index.HasAtLeastCandidates(probe, 300);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            _ = index.HasAtLeastCandidates(probe, 300);
            _ = index.HasAtLeastCandidates(probe, 1024);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(candidates, Enumerable.Range(0, count).Select(index.CandidateViews));
        Assert.Equal(words, Enumerable.Range(0, words.Length).Select(index.CandidateWord));
        Assert.Equal(rejectedRoots, Enumerable.Range(0, views.Length).Select(index.RejectedRootsOf));
        Assert.Equal(rejectedGroups, Enumerable.Range(0, views.Length).Select(index.RejectedGroupsOf));
        Assert.Equal(enumerated, Enumerate());
        Assert.Equal(retained, index.RetainedBytes);

        int[] Enumerate()
        {
            var result = new List<int>();
            SpatialSubmissionIndex.CandidateEnumerator found = index.Candidates();
            while (found.MoveNext()) result.Add(found.Current);
            return [.. result];
        }
    }

    // An index that follows the changes, one that computes every box again, and the plain box test have to agree.
    [Theory]
    [InlineData(1, .05)]
    [InlineData(2, .5)]
    [InlineData(3, 0)]
    public void FollowingChangesFindsTheSameInstancesAsStartingOver(int seed, double moving)
    {
        var random = new Random(seed);
        var battle = new Battle(random);
        var buffer = new PresentationSnapshotBuffer();
        RenderWorld followed = new();
        var index = new SpatialSubmissionIndex();
        PresentationSnapshot? before = null;
        int skipped = 0, candidates = 0;
        for (int tick = 1; tick <= 400; tick++)
        {
            PresentationSnapshot now = battle.Next(moving);
            // A reader that misses a snapshot has to start over by itself.
            if (random.Next(25) == 0) { skipped++; continue; }
            buffer.Publish(now);
            Assert.True(followed.Update(buffer));
            index.Update(followed);

            RenderWorld plain = Plain(before, now);
            var full = new SpatialSubmissionIndex();
            full.Update(plain);
            for (int i = 0; i < now.InstanceCount; i++) Assert.Equal(plain.PreviousIndex(i), followed.PreviousIndex(i));
            ViewFrustum view = View(random);
            index.Query(view, now.InstanceCount);
            full.Query(view, now.InstanceCount);
            for (int i = 0; i < now.InstanceCount; i++)
            {
                Assert.Equal(full.IsCandidate(i), index.IsCandidate(i));
                if (index.IsCandidate(i)) candidates++;
                foreach (float alpha in new[] { 0f, .37f, 1f })
                {
                    RenderInstance drawn = followed.GetInterpolatedInstance(i, alpha);
                    if (!SweptBounds.Finite(drawn.Transform.Position) || view.Intersects(SkinPresentationBounds.Resolve(drawn)))
                        Assert.True(index.IsCandidate(i), $"Tick {tick}, {alpha}: {drawn}");
                }
            }
            before = now;
        }
        Assert.InRange(index.Rebuilds, 1, 1 + skipped);
        Assert.True(candidates > 1000);
    }

    [Fact]
    public void OnlyMovedInstancesAreTouchedAndTheirBoxShrinksWhenTheyStop()
    {
        var builder = new InstanceListBuilder();
        RenderInstance[] roots = [.. Enumerable.Range(0, 1_000).Select(i => Root(i, new(i * 10, 0, 0)))];
        var buffer = new PresentationSnapshotBuffer(); var world = new RenderWorld(); var index = new SpatialSubmissionIndex();
        ulong tick = 0;
        Step(); Step();
        Assert.Equal(1, index.Rebuilds);
        Assert.Equal(0, index.UpdatedRoots);

        Vector3 from = roots[300].Transform.Position, to = new(0, 0, 5_000);
        ViewFrustum start = Around(from), end = Around(to);
        roots[300] = roots[300] with { Transform = roots[300].Transform with { Position = to } };
        Step();
        Assert.Equal(1, index.UpdatedRoots);
        Assert.True(Sees(start)); Assert.True(Sees(end));
        Step();
        Assert.Equal(1, index.UpdatedRoots);
        Assert.False(Sees(start)); Assert.True(Sees(end));
        Step();
        Assert.Equal(0, index.UpdatedRoots);

        // Removing one instance moves the rest without computing a box.
        roots = [.. roots.Where((_, i) => i != 100)];
        Step();
        Assert.Equal(0, index.UpdatedRoots);
        index.Query(end, roots.Length);
        Assert.True(index.IsCandidate(299));
        Assert.Equal(1, index.Rebuilds);

        bool Sees(ViewFrustum view) { index.Query(view, roots.Length); return index.IsCandidate(300); }
        void Step()
        {
            builder.Begin(tick);
            foreach (RenderInstance root in roots) builder.Add(root);
            var (instances, changes) = builder.Finish();
            buffer.Publish(new(new SimulationTick(++tick), TimeSpan.FromMilliseconds(50), roots.Length, instances) { Changes = changes });
            Assert.True(world.Update(buffer)); index.Update(world);
        }
    }

    [Fact]
    public void AWarmUpdateDoesNotAllocate()
    {
        var battle = new Battle(new Random(9));
        PresentationSnapshot[] snapshots = [.. Enumerable.Range(0, 300).Select(_ => battle.Next(.2))];
        var buffer = new PresentationSnapshotBuffer(); var world = new RenderWorld(); var index = new SpatialSubmissionIndex();
        for (int i = 0; i < 200; i++) Read(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 200; i < 300; i++) Read(i);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        void Read(int i) { buffer.Publish(snapshots[i]); world.Update(buffer); index.Update(world); }
    }

    [Theory]
    [InlineData(65_536)]
    [InlineData(70_000)]
    public void EveryObjectOfAFrameIsPreparedOnce(int count)
    {
        RenderWorld world = CreateWorld([.. Enumerable.Range(0, count).Select(i => Root(i, Vector3.Zero))]);
        var cache = new SubmissionFrameCache();
        cache.Begin(world, .5f, 1);
        _ = cache.Get(world, count - 1); _ = cache.Get(world, 5); _ = cache.Get(world, count - 1);
        Assert.Equal(2, cache.Interpolations);
        Assert.Equal(1, cache.Hits);
        Assert.Equal(world.GetInterpolatedInstance(count - 1, .5f), cache.Get(world, count - 1).Instance);
    }

    private static RenderWorld Plain(PresentationSnapshot? before, PresentationSnapshot now)
    {
        var buffer = new PresentationSnapshotBuffer(); var world = new RenderWorld();
        foreach (PresentationSnapshot? snapshot in new[] { before, now })
        {
            if (snapshot is null) continue;
            buffer.Publish(new(snapshot.Tick, snapshot.TickDuration, snapshot.InstanceCount, snapshot.Instances.ToArray()));
            Assert.True(world.Update(buffer));
        }
        return world;
    }

    private static ViewFrustum View(Random random) => ViewFrustum.FromViewProjection(
        new RtsCamera(new() { InitialTarget = new(random.Next(-300, 300), 0, random.Next(-300, 300)), InitialDistance = random.Next(20, 400) })
            .GetMatrices(1600, 900).ViewProjection);

    private static ViewFrustum Around(Vector3 place) => ViewFrustum.FromViewProjection(
        Matrix4x4.CreateLookAt(place + new Vector3(0, 100, 0), place, Vector3.UnitX) * Matrix4x4.CreateOrthographic(30, 30, 1, 200));

    /// <summary>Units, buildings, scenery, effects and marks that come, move, change and go.</summary>
    private sealed class Battle(Random random)
    {
        private readonly InstanceListBuilder _builder = new();
        private readonly SortedDictionary<uint, RenderInstance> _roots = [];
        private uint _next = 1;
        private ulong _tick;

        internal PresentationSnapshot Next(double moving)
        {
            _tick++;
            for (int i = _tick == 1 ? 400 : random.Next(3); i > 0; i--) { _roots.Add(_next, Create(_next)); _next++; }
            foreach (uint id in _roots.Keys.ToArray())
            {
                RenderInstance root = _roots[id];
                if (random.NextDouble() < .003) { _roots.Remove(id); continue; }
                if (random.NextDouble() < .003) root = root with { Entity = new(id, root.Entity.Generation + 1) };
                if (random.NextDouble() < moving)
                    root = root with { Transform = root.Transform with { Position = root.Transform.Position + Offset(20), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle() * 6) } };
                if (random.NextDouble() < moving / 10) root = root with { Transform = root.Transform with { Scale = new(random.Next(1, 20)) } };
                if (random.NextDouble() < moving / 10 && root.UnitFeature.IsSpecified)
                    root = root with { UnitFeature = new(random.Next(2) == 0 ? UnitIds.MobileArtillery : UnitIds.MainBattleTank, UnitPresentationDamageState.Damaged) { AimYawRadians = random.NextSingle() } };
                if (random.NextDouble() < moving / 10)
                    root = root with { MechanicalPose = new(true, 1, 1, _tick, 0, 0, 0) { Infantry = random.Next(2) == 0 ? default : new(true, InfantryAction.Walk, .5, true) } };
                if (random.NextDouble() < .0005) root = root with { Transform = root.Transform with { Position = new(float.NaN) } };
                _roots[id] = root;
            }
            _builder.Begin(_tick);
            foreach (RenderInstance root in _roots.Values) _builder.Add(root);
            _builder.EndSection();
            int effects = random.Next(20);
            for (int i = 0; i < effects; i++)
                _builder.Add(Root(100_000 + (int)(_tick / 3) + i, Offset(300)) with { VfxFeature = new(VfxEffectKind.PersistentDust) });
            _builder.EndSection();
            for (int i = 0; i < 10; i++)
                _builder.Add(Root(200_000 + i, new Vector3(_tick, 0, i)) with { DecalFeature = new(DecalKind.Scorch, .5f, i < 5 ? DecalSurface.Ground : DecalSurface.Receiver) });
            var (instances, changes) = _builder.Finish();
            return new(new SimulationTick(_tick), TimeSpan.FromMilliseconds(50), instances.Length, instances) { Changes = changes };
        }

        private RenderInstance Create(uint id)
        {
            RenderInstance root = Root((int)id - 1, Offset(300)) with { Transform = new(Offset(300), Quaternion.Identity, new(random.Next(1, 12))) };
            return random.Next(6) switch
            {
                0 => root with { WorldFeature = new(WorldVisualId.VegetationConifer, WorldPresentationKind.Vegetation, default, false) },
                1 => root with { Decoration = new(id, "mesh.test.decoration", 0, 1) },
                2 => root with { ConveyorFeature = new(new(ConveyorModule.Standard, root.Transform.Position, default, 1), "flowing") },
                3 => root,
                _ => root with { UnitFeature = new(UnitIds.MainBattleTank, UnitPresentationDamageState.Intact) }
            };
        }

        private Vector3 Offset(int reach) => new(random.Next(-reach, reach + 1), 0, random.Next(-reach, reach + 1));
    }
}
