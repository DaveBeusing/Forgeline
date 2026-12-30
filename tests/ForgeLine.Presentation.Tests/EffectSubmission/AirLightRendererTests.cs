using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class AirLightRendererTests
{
    private static readonly SceneLightingSettings Day = SceneLightingSettings.Default;

    [Fact]
    public void OnlyShownEffectsThickenTheAirAndTheLargestOnesStay()
    {
        var renderer = new AirLightRenderer(Day);
        RtsCamera camera = Camera(160);
        RenderInstance smoke = Effect(1, VfxEffectKind.PersistentHeavySmoke, Vector3.Zero), hidden = Effect(2, VfxEffectKind.PersistentHeavySmoke, Vector3.Zero) with { Visibility = 0 };
        Assert.Equal(1, Clouds(smoke, hidden, Effect(3, VfxEffectKind.PersistentSparks, Vector3.Zero), Effect(4, VfxEffectKind.PersistentHeavySmoke, new(0, 0, 5000))));
        // Smoke screens cover more than everything else, so they never lose their place.
        RenderInstance[] many = [.. Enumerable.Range(1, 60).Select(i => Effect((uint)i, VfxEffectKind.PersistentLightSmoke, new(i % 8, 0, i / 8))),
            Effect(99, VfxEffectKind.SmokeScreen, Vector3.Zero) with { Transform = new(Vector3.Zero, Quaternion.Identity, new(20)) }];
        Assert.Equal(GraphicsAirFrame.MaximumClouds, Clouds(many));
        Assert.Equal(25, renderer.Frame.Clouds.ToArray().Max(static cloud => cloud.Radius), 3);
        // From high above nothing is collected at all.
        camera = Camera(GraphicsAirFrame.FadeEnd);
        Assert.Equal(0, Clouds(smoke));

        int Clouds(params RenderInstance[] instances)
        {
            var buffer = new PresentationSnapshotBuffer();
            buffer.Publish(new PresentationSnapshot(new SimulationTick(100), TimeSpan.FromMilliseconds(50), instances.Length, instances));
            var world = new RenderWorld();
            Assert.True(world.Update(buffer));
            renderer.Prepare(world, camera, 1920, 1080, 0);
            renderer.Frame.Validate();
            return renderer.Frame.Clouds.Length;
        }
    }

    [Fact]
    public void DustOfAnExplosionSettles()
    {
        RenderInstance burst = Effect(1, VfxEffectKind.ExplosionBuilding, Vector3.Zero);
        Assert.True(AirLightRenderer.TryCloud(burst, 0, out GraphicsAirCloud fresh));
        Assert.True(AirLightRenderer.TryCloud(burst, 1.5f, out GraphicsAirCloud older));
        Assert.Equal(fresh.Density / 2, older.Density, 5);
        Assert.False(AirLightRenderer.TryCloud(burst, 10, out _));
    }

    [Fact]
    public void FogLiesInValleysAndNotOnFlatMaps()
    {
        SceneLightingSettings dusk = MatchDaylightPresets.Lighting(MatchDaylight.Dusk, Day);
        Assert.True(dusk.LowFog > 0);
        Assert.Equal(0, MatchDaylightPresets.Lighting(MatchDaylight.ClearDay, Day).LowFog);
        Assert.Equal(0, new AirLightRenderer(dusk, Terrain(static _ => 12)).Frame.LowFogDensity);
        GraphicsAirFrame valley = new AirLightRenderer(dusk, Terrain(static x => 10 + 40 * MathF.Abs(x))).Frame;
        Assert.Equal(dusk.LowFog, valley.LowFogDensity);
        Assert.InRange(valley.LowFogHeight, 10, 20);
        Assert.Equal(0, new AirLightRenderer(Day, Terrain(static x => 40 * x)).Frame.LowFogDensity);
        Assert.Throws<ArgumentOutOfRangeException>(() => (Day with { LowFog = -1 }).Validate());
    }

    [Fact]
    public void AddedLightKeepsTheSameBrightnessInEveryPreset()
    {
        foreach (MatchDaylight daylight in Enum.GetValues<MatchDaylight>())
        {
            SceneLightingSettings lighting = MatchDaylightPresets.Lighting(daylight, Day);
            GraphicsAirFrame frame = new AirLightRenderer(lighting).Frame;
            Assert.InRange(frame.MostLight * lighting.Exposure, .05f, .15f);
            Assert.InRange(frame.MostCover, .1f, .35f);
        }
    }

    // Height by the distance from the middle of a map of four chunks, from -1 to 1.
    private static TerrainWorld Terrain(Func<float, float> height)
    {
        var settings = new WorldGridSettings { ChunkSizeMeters = 256, HeightSamplesPerSide = 9 };
        return new(settings, [.. Enumerable.Range(-2, 4).Select(chunk => new TerrainChunk(new(chunk, 0),
            new TerrainHeightfield(9, 256, [.. Enumerable.Range(0, 81).Select(i => height((chunk + i % 9 / 8f) / 2))])))]);
    }

    private static RtsCamera Camera(float distance) => new(new() { InitialDistance = distance, MaximumDistance = 2000 });

    private static RenderInstance Effect(uint id, VfxEffectKind kind, Vector3 position) => new(new EntityId(id, 1),
        new(position, Quaternion.Identity, VfxPresentationCatalog.Get(kind).BaseScale), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
        VfxFeature: new(kind, id, 1, true));
}
