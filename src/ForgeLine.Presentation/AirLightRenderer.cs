using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Lights the air: sun between houses, fog on low ground, and dust and smoke around effects that the player sees.</summary>
public sealed class AirLightRenderer
{
    /// <summary>Light that air sends to the camera, against what a white surface in the same light would send.</summary>
    private const float SunShare = .45f, SkyShare = .7f, SmallLightShare = .3f, HazeContrast = 20;
    /// <summary>The most light that air adds, as brightness of the finished picture before its colors.</summary>
    private const float MostLight = .11f;
    /// <summary>Low ground needs hills around it. On a flat map the fog would lie everywhere.</summary>
    private const float FlatMeters = 4, HillyMeters = 14;

    private readonly SceneLightingSettings _lighting;
    private readonly float[] _ranks = new float[GraphicsAirFrame.MaximumClouds];
    private readonly GraphicsAirCloud[] _clouds = new GraphicsAirCloud[GraphicsAirFrame.MaximumClouds];
    private int _count;

    public AirLightRenderer(SceneLightingSettings lighting, TerrainWorld? terrain = null)
    {
        lighting.Validate();
        _lighting = lighting;
        Vector3 toSun = Vector3.Normalize(lighting.DirectionToLight);
        Frame = new()
        {
            DirectionToSun = toSun,
            SunColor = lighting.DirectionalColor * (lighting.DirectionalIntensity * SunShare / MathF.PI),
            SkyColor = lighting.AmbientColor * (lighting.AmbientIntensity * SkyShare),
            HazeContrast = HazeContrast,
            SmallLights = SmallLightShare,
            MostLight = MostLight / lighting.Exposure
        };
        if (terrain is null || lighting.LowFog <= 0) return;
        (float low, float high) = Heights(terrain);
        float hilly = Math.Clamp((high - low - FlatMeters) / (HillyMeters - FlatMeters), 0, 1);
        Frame.LowFogDensity = lighting.LowFog * hilly;
        Frame.LowFogHeight = low;
    }

    internal GraphicsAirFrame Frame { get; }

    /// <summary>Call after the shadow pass and the local lights, and before the first world draw.</summary>
    public void Render(IGraphicsCommandContext context, RenderWorld world, RtsCamera camera, double visualSeconds)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.LightsAir) return;
        Prepare(world, camera, context.Width, context.Height, visualSeconds);
        context.LightAir(Frame);
    }

    internal void Prepare(RenderWorld world, RtsCamera camera, int width, int height, double visualSeconds)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(camera);
        CameraMatrices matrices = camera.GetMatrices(width, height);
        Frame.ViewProjection = matrices.ViewProjection;
        Frame.CameraPosition = camera.Position;
        Frame.CameraDistance = camera.Distance;
        Frame.Seconds = (float)(visualSeconds % 3600);
        Frame.Scene = world.CurrentSnapshot?.SessionId.Value ?? 0;
        Frame.ClearClouds();
        _count = 0;
        if (Frame.Strength <= 0 || world.CurrentSnapshot is not { } snapshot) return;
        var frustum = ViewFrustum.FromViewProjection(matrices.ViewProjection);
        for (int i = 0; i < world.InstanceCount; i++)
        {
            ref readonly InstanceCore core = ref snapshot.GetCore(i);
            if ((core.Visibility & RenderVisibilityMask.World) == 0 || !core.VfxFeature.IsSpecified) continue;
            RenderInstance instance = snapshot.GetInstance(i);
            float age = instance.VfxFeature.SpawnedAtTick > 0 && snapshot.Tick.Value > instance.VfxFeature.SpawnedAtTick
                ? (float)((snapshot.Tick.Value - instance.VfxFeature.SpawnedAtTick) * snapshot.TickDuration.TotalSeconds) : 0;
            if (!TryCloud(instance, age, out GraphicsAirCloud cloud) || !float.IsFinite(cloud.Center.LengthSquared())) continue;
            Vector3 extent = new(cloud.Radius);
            if (frustum.Intersects(new AxisAlignedBounds(cloud.Center - extent, cloud.Center + extent)))
                Keep(cloud, cloud.Density * cloud.Radius * cloud.Radius / Vector3.DistanceSquared(cloud.Center, camera.Position));
        }
        for (int i = 0; i < _count; i++) Frame.Add(_clouds[i]);
    }

    /// <summary>Keeps the clouds that cover most of the picture.</summary>
    private void Keep(in GraphicsAirCloud cloud, float rank)
    {
        int place = _count;
        if (_count < _clouds.Length) _count++;
        else
        {
            place = 0;
            for (int i = 1; i < _count; i++) if (_ranks[i] < _ranks[place]) place = i;
            if (_ranks[place] >= rank) return;
        }
        _ranks[place] = rank;
        _clouds[place] = cloud;
    }

    /// <summary>Thin air around an effect. The particles stay what the player sees as the cloud itself.</summary>
    internal static bool TryCloud(in RenderInstance instance, float age, out GraphicsAirCloud cloud)
    {
        var (radius, rise, density, life) = instance.VfxFeature.Kind switch
        {
            VfxEffectKind.SmokeScreen => (MathF.Abs(instance.Transform.Scale.X) * 1.25f, 0, .005f, 0f),
            VfxEffectKind.PersistentHeavySmoke => (18, 12, .002f, 0f),
            VfxEffectKind.PersistentLightSmoke => (12, 8, .0012f, 0f),
            VfxEffectKind.DestructionSmokePlume => (28, 18, .0025f, 0f),
            VfxEffectKind.PersistentDust or VfxEffectKind.DestructionDustCloud => (16, 3, .003f, 0f),
            VfxEffectKind.ImpactExplosive or VfxEffectKind.ExplosionSmall => (12, 3, .005f, 1.5f),
            VfxEffectKind.ExplosionMedium => (18, 5, .005f, 2f),
            VfxEffectKind.ExplosionVehicle or VfxEffectKind.ExplosionAmmunitionSecondary => (22, 7, .004f, 2.5f),
            VfxEffectKind.ExplosionBuilding => (34, 9, .004f, 3f),
            _ => default((float, float, float, float))
        };
        if (life > 0) density *= Math.Clamp(1 - age / life, 0, 1);
        cloud = new(instance.Transform.Position + Vector3.UnitY * rise, radius, density);
        return radius > 0 && density > 0;
    }

    /// <summary>The heights below which an eighth of the map and above which another eighth lies.</summary>
    private static (float Low, float High) Heights(TerrainWorld terrain)
    {
        const int perChunk = 4;
        float step = terrain.Settings.ChunkSizeMeters / perChunk;
        var heights = new float[terrain.Chunks.Count * perChunk * perChunk];
        int count = 0;
        foreach (TerrainChunk chunk in terrain.Chunks)
            for (int z = 0; z < perChunk; z++)
                for (int x = 0; x < perChunk; x++)
                    heights[count++] = chunk.Heightfield.SampleHeight((x + .5f) * step, (z + .5f) * step);
        Array.Sort(heights);
        return (heights[count / 8], heights[count - 1 - count / 8]);
    }
}
