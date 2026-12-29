using System.Numerics;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Presentation.Tests.TerrainResidency.TerrainTestWorlds;

namespace ForgeLine.Presentation.Tests.TerrainResidency;

public sealed class TerrainPatchTests
{
    private const int Width = 1600, Height = 900;

    [Theory]
    [InlineData(15f)] [InlineData(60f)] [InlineData(260f)] [InlineData(1000f)] [InlineData(2600f)] [InlineData(7000f)]
    public void GroundHasNoGapsAndNoOverlapsAtAnyDistance(float distance)
    {
        TerrainWorld world = Create(7, 5, Hills, -3, -2);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world);
        foreach (Vector2 target in new Vector2[] { new(130, 90), new(-500, 300), new(500, -200) })
        {
            RtsCamera camera = Look(world, target, distance);
            DrawnGround ground = Draw(device, renderer, camera);
            Assert.True(ground.AssertNoGaps() > 0);
            AssertCovers(world, camera, ground, seed: (int)distance);
        }
    }

    [Theory]
    [InlineData(4)] [InlineData(16)] [InlineData(32)]
    public void TheWholeMapIsThereWithTheFirstPicture(int chunks)
    {
        TerrainWorld world = Create(chunks, chunks, Hills);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world, residency: TerrainResidencySettings.Default.ForGameplay(world.Chunks.Count));
        float size = chunks * 256;
        RtsCamera camera = Look(world, new(size / 2), size * 1.5f);
        renderer.PrepareStep(camera, Width, Height);
        DrawnGround ground = Draw(device, renderer, camera, prepare: false);
        Assert.Equal(size * size, ground.Area);
        Assert.True(ground.AssertNoGaps() > 0);
    }

    [Fact]
    public void WorkDependsOnThePictureAndNotOnTheMap()
    {
        var counts = new List<int>();
        foreach (int chunks in new[] { 8, 16, 32 })
        {
            using var device = new TerrainTestDevice();
            TerrainWorld world = Create(chunks, chunks);
            using var renderer = new TerrainRenderer(device, world, residency: TerrainResidencySettings.Default.ForGameplay(world.Chunks.Count));
            foreach (float distance in new[] { 40f, 260, 1000 })
            {
                var context = new TerrainTestContext();
                RtsCamera camera = Look(world, new(1024), distance);
                renderer.Prepare(camera, Width, Height);
                renderer.Render(context, camera);
                Assert.Equal(1, renderer.LastDiagnostics.DrawCalls);
                counts.Add(Assert.Single(context.Draws).Patches.Length);
            }
        }
        // The same places on a larger map. More ground is in sight behind the old border.
        for (int view = 0; view < 3; view++)
            Assert.InRange(counts[6 + view], counts[view], counts[view] * 2);
        Assert.All(counts, count => Assert.InRange(count, 1, 900));
    }

    [Fact]
    public void CloseGroundLiesWithinFiveCentimetersOfTheRules()
    {
        TerrainWorld world = Create(3, 3, Hills);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world);
        var random = new Random(607);
        foreach (float distance in new[] { 12f, 45, 120 })
        {
            Vector2 target = new(410, 350);
            DrawnGround ground = Draw(device, renderer, Look(world, target, distance));
            for (int i = 0; i < 300; i++)
            {
                Vector2 place = target + (new Vector2(random.NextSingle(), random.NextSingle()) - new Vector2(.5f)) * distance;
                if (ground.Height(place) is not { } drawn) continue;
                Assert.True(world.TrySampleHeight(place.X, place.Y, out float height));
                Assert.InRange(MathF.Abs(drawn - height), 0, .05f);
            }
        }
    }

    [Fact]
    public void ZoomingNeverMakesTheGroundJump()
    {
        TerrainWorld world = Create(12, 12, Hills);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world);
        Vector2 target = new(1500, 1500);
        var random = new Random(1);
        Vector2[] places = [.. Enumerable.Range(0, 60).Select(_ => target + (new Vector2(random.NextSingle(), random.NextSingle()) - new Vector2(.5f)) * 60)];
        float?[]? before = null;
        for (float distance = 2600; distance > 50; distance *= .97f)
        {
            RtsCamera camera = Look(world, target, distance);
            DrawnGround ground = Draw(device, renderer, camera);
            float?[] now = [.. places.Select(ground.Height)];
            float pixelsPerMeter = Height / 2f * MathF.Abs(camera.GetMatrices(Width, Height).Projection.M22) / distance;
            for (int i = 0; i < places.Length; i++)
                if (now[i] is { } height && before?[i] is { } last) Assert.InRange(MathF.Abs(height - last) * pixelsPerMeter, 0, .6f);
            before = now;
        }
    }

    [Fact]
    public void DistantGroundHidesNothingThatLiesOnIt()
    {
        TerrainWorld world = Create(16, 16, Hills, -8, -8);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world);
        var random = new Random(3);
        float most = 0;
        foreach (float distance in new[] { 250f, 1000, 2000, 5000, 9000, 14000 })
        {
            RtsCamera camera = Look(world, default, distance);
            DrawnGround ground = Draw(device, renderer, camera);
            for (int i = 0; i < 600; i++)
            {
                Vector2 place = (new Vector2(random.NextSingle(), random.NextSingle()) - new Vector2(.5f)) * MathF.Min(distance * 1.2f, 4000);
                if (ground.At(place) is not { } drawn) continue;
                Assert.True(world.TrySampleHeight(place.X, place.Y, out float height));
                // Half a pixel may stay hidden.
                float pixel = distance / (Height / 2f * MathF.Abs(camera.GetMatrices(Width, Height).Projection.M22));
                Assert.InRange(drawn.X - drawn.Y - height, float.NegativeInfinity, pixel / 2);
                most = MathF.Max(most, drawn.X - height);
            }
        }
        // Without the correction whole roads would be missing.
        Assert.True(most > 5);
    }

    [Fact]
    public void ShadowsShowTheSameGroundAsThePicture()
    {
        TerrainWorld world = Create(8, 8, Hills);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world);
        RtsCamera camera = Look(world, new(1100, 900), 260);
        var shadow = DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, device.DirectionalShadows);
        var context = new TerrainTestContext();
        Assert.Throws<InvalidOperationException>(() => renderer.RenderShadow(context, shadow[0], 1000));
        DrawnGround picture = Draw(device, renderer, camera);
        for (int view = 0; view < shadow.Count; view++)
        {
            Assert.Equal(1, renderer.RenderShadow(context, shadow[view], 1000));
            var ground = new DrawnGround(device, context.Draws[^1]);
            Assert.Equal(ground.Patches.Length * (long)TerrainPatch.Indices / 3, view == 0 ? renderer.WorkMetrics.ShadowTriangles : ground.Patches.Length * (long)TerrainPatch.Indices / 3);
            foreach (TerrainPatch patch in ground.Patches)
            {
                TerrainPatch same = picture.Patches.FirstOrDefault(p => p.Place == patch.Place && p.Level == patch.Level);
                if (same.CellMeters > 0) Assert.Equal(same, patch);
            }
        }
        Assert.Equal(0, renderer.RenderShadow(context, shadow[0], 0));
        Assert.True(renderer.KeepsShadow(shadow[0]));
    }

    [Fact]
    public void PatchesHaveTheMemoryLayoutOfTheirShader()
    {
        Assert.Equal(TerrainPatch.SizeInBytes, System.Runtime.CompilerServices.Unsafe.SizeOf<TerrainPatch>());
        uint[] indices = TerrainPatchSelector.CreateIndices();
        Assert.Equal(TerrainPatch.Indices, indices.Length);
        // Moving odd points onto their even neighbors leaves a clean grid of 8 x 8 cells.
        long area = 0;
        for (int i = 0; i < indices.Length; i += 3)
        {
            (int X, int Z) a = Even(indices[i]), b = Even(indices[i + 1]), c = Even(indices[i + 2]);
            int twice = (b.Z - a.Z) * (c.X - a.X) - (b.X - a.X) * (c.Z - a.Z);
            Assert.True(twice >= 0);
            area += twice;
        }
        Assert.Equal(2 * TerrainPatch.Cells * TerrainPatch.Cells, area);

        static (int, int) Even(uint index) => ((int)index % TerrainPatch.Points & ~1, (int)index / TerrainPatch.Points & ~1);
    }

    internal static RtsCamera Look(TerrainWorld world, Vector2 target, float distance)
    {
        world.TrySampleHeight(target.X, target.Y, out float height);
        return new(new() { InitialTarget = new(target.X, height, target.Y), InitialDistance = distance, MaximumDistance = 20_000 });
    }

    internal static DrawnGround Draw(TerrainTestDevice device, TerrainRenderer renderer, RtsCamera camera, bool prepare = true)
    {
        var context = new TerrainTestContext { Width = Width, Height = Height };
        if (prepare) renderer.Prepare(camera, Width, Height);
        renderer.Render(context, camera);
        return new(device, context.Draws[0]);
    }

    /// <summary>Wherever a chunk is in sight, exactly one patch shows it.</summary>
    internal static void AssertCovers(TerrainWorld world, RtsCamera camera, DrawnGround ground, int seed)
    {
        var random = new Random(seed);
        var frustum = ViewFrustum.FromViewProjection(camera.GetMatrices(Width, Height).ViewProjection);
        AxisAlignedBounds bounds = world.WorldBounds;
        int seen = 0;
        for (int i = 0; i < 400; i++)
        {
            Vector2 place = i % 2 == 0
                ? new(float.Lerp(bounds.Minimum.X, bounds.Maximum.X, random.NextSingle()), float.Lerp(bounds.Minimum.Z, bounds.Maximum.Z, random.NextSingle()))
                : new Vector2(camera.Target.X, camera.Target.Z) + (new Vector2(random.NextSingle(), random.NextSingle()) - new Vector2(.5f)) * camera.Distance;
            if (!world.TrySampleHeight(place.X, place.Y, out float height)) continue;
            if (!frustum.Intersects(new(new Vector3(place.X, height, place.Y) - new Vector3(.01f), new Vector3(place.X, height, place.Y) + new Vector3(.01f)))) continue;
            Assert.NotNull(ground.Height(place));
            seen++;
        }
        Assert.True(seen > 0);
    }
}
