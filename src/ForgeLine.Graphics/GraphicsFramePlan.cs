namespace ForgeLine.Graphics;

public enum GraphicsFramePass
{
    World,
    Overlay
}

public enum GraphicsFrameTargetFormat
{
    Rgba8Unorm,
    Rgba16Float,
    Depth32Float,
    Rg16Float,
    R8Unorm,
    Rg8Unorm,
    Rgb10A2Unorm
}

public enum GraphicsFrameTargetLifetime
{
    // Reuse requires the current back-buffer submission fence.
    BackBuffer,
    // Resize/shutdown requires all submitted frames to retire.
    Surface
}

public readonly record struct GraphicsFrameTargetDescriptor(
    int Width,
    int Height,
    GraphicsFrameTargetFormat Format,
    GraphicsFrameTargetLifetime Lifetime,
    int ResourceCount)
{
    // Logical texel payload, excluding allocation alignment and driver overhead.
    public long PayloadBytes => checked((long)Width * Height *
        Format switch { GraphicsFrameTargetFormat.Rgba16Float => 8, GraphicsFrameTargetFormat.R8Unorm => 1, GraphicsFrameTargetFormat.Rg8Unorm => 2, _ => 4 } * ResourceCount);
}

/// <summary>The direct-output frame contract. Contains no transient copies or allocations.</summary>
public readonly record struct GraphicsFramePlan
{
    public GraphicsFramePlan(int width, int height, int bufferCount, bool linearScene = false, int shadowResolution = 0, bool sampledDepth = false, float resolutionScale = 1,
        int shadowCascades = 1, bool ambientOcclusion = false, bool temporal = false, bool reflections = false, bool halfSmoke = false, bool enlarges = false, bool contactShadows = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (bufferCount is < GraphicsConfiguration.MinimumBufferCount or > GraphicsConfiguration.MaximumBufferCount)
            throw new ArgumentOutOfRangeException(nameof(bufferCount));

        Output = new(width, height, GraphicsFrameTargetFormat.Rgba8Unorm,
            GraphicsFrameTargetLifetime.BackBuffer, bufferCount);
        new GraphicsSceneOutputSettings(linearScene, 1, true, resolutionScale).Validate();
        int worldWidth = ScaledDimension(width, resolutionScale), worldHeight = ScaledDimension(height, resolutionScale);
        Depth = new(worldWidth, worldHeight, GraphicsFrameTargetFormat.Depth32Float,
            GraphicsFrameTargetLifetime.Surface, 1);
        DepthShaderReadable = sampledDepth || ambientOcclusion || temporal || resolutionScale < 1;
        OverlayDepth = resolutionScale < 1 || enlarges ? new(width, height, GraphicsFrameTargetFormat.Depth32Float,
            GraphicsFrameTargetLifetime.Surface, 1) : null;
        Scene = linearScene ? new(worldWidth, worldHeight, GraphicsFrameTargetFormat.Rgba16Float,
            GraphicsFrameTargetLifetime.Surface, 1) : null;
        if (ambientOcclusion)
        {
            if (!linearScene) throw new ArgumentException("Ambient occlusion requires linear scene composition.", nameof(ambientOcclusion));
            OcclusionSearch = new((worldWidth + 1) / 2, (worldHeight + 1) / 2, GraphicsFrameTargetFormat.Rg16Float, GraphicsFrameTargetLifetime.Surface, 1);
            Occlusion = new(worldWidth, worldHeight, contactShadows ? GraphicsFrameTargetFormat.Rg8Unorm : GraphicsFrameTargetFormat.R8Unorm, GraphicsFrameTargetLifetime.Surface, 1);
        }
        if (temporal)
        {
            if (!linearScene) throw new ArgumentException("Temporal antialiasing requires linear scene composition.", nameof(temporal));
            Motion = new(worldWidth, worldHeight, GraphicsFrameTargetFormat.Rg16Float, GraphicsFrameTargetLifetime.Surface, 1);
            // One picture is read while the next one is written.
            History = new(enlarges ? width : worldWidth, enlarges ? height : worldHeight, GraphicsFrameTargetFormat.Rgba16Float, GraphicsFrameTargetLifetime.Surface, 2);
        }
        if (enlarges)
        {
            if (!temporal) throw new ArgumentException("Only temporal antialiasing enlarges the scene over time.", nameof(enlarges));
            Enlarged = new(width, height, GraphicsFrameTargetFormat.Rgba16Float, GraphicsFrameTargetLifetime.Surface, 1);
            // Whatever follows works on the enlarged scene.
            (worldWidth, worldHeight) = (width, height);
        }
        if (reflections)
        {
            if (!linearScene) throw new ArgumentException("Reflections require linear scene composition.", nameof(reflections));
            Reflection = new((worldWidth + 1) / 2, (worldHeight + 1) / 2, GraphicsFrameTargetFormat.Rgba16Float, GraphicsFrameTargetLifetime.Surface, 1);
        }
        if (halfSmoke)
        {
            if (!linearScene) throw new ArgumentException("Smoke at half resolution requires linear scene composition.", nameof(halfSmoke));
            Smoke = new((worldWidth + 1) / 2, (worldHeight + 1) / 2, GraphicsFrameTargetFormat.Rgba16Float, GraphicsFrameTargetLifetime.Surface, 1);
        }
        ArgumentOutOfRangeException.ThrowIfNegative(shadowResolution);
        ArgumentOutOfRangeException.ThrowIfLessThan(shadowCascades, 1);
        // All shadow views lie next to each other in one map.
        Shadow = shadowResolution > 0 ? new(checked(shadowResolution * shadowCascades), shadowResolution, GraphicsFrameTargetFormat.Depth32Float,
            GraphicsFrameTargetLifetime.Surface, 1) : null;
    }

    public GraphicsFrameTargetDescriptor Output { get; }
    public GraphicsFrameTargetDescriptor Depth { get; }
    public GraphicsFrameTargetDescriptor? OverlayDepth { get; }
    public bool DepthShaderReadable { get; }
    public GraphicsFrameTargetDescriptor? Scene { get; }
    public GraphicsFrameTargetDescriptor? Shadow { get; }
    /// <summary>Ambient occlusion at half resolution, before it is smoothed.</summary>
    public GraphicsFrameTargetDescriptor? OcclusionSearch { get; }
    public GraphicsFrameTargetDescriptor? Occlusion { get; }
    /// <summary>How far moving objects went on the screen since the last picture.</summary>
    public GraphicsFrameTargetDescriptor? Motion { get; }
    public GraphicsFrameTargetDescriptor? History { get; }
    /// <summary>The scene in the size of the window, made from several smaller pictures.</summary>
    public GraphicsFrameTargetDescriptor? Enlarged { get; }
    /// <summary>The scene at half resolution, which water and wet ground mirror.</summary>
    public GraphicsFrameTargetDescriptor? Reflection { get; }
    /// <summary>Large soft particles at half resolution: their light, and in alpha what they let through.</summary>
    public GraphicsFrameTargetDescriptor? Smoke { get; }
    public long TransientPayloadBytes => checked((Scene?.PayloadBytes ?? 0) + (Shadow?.PayloadBytes ?? 0) +
        (OcclusionSearch?.PayloadBytes ?? 0) + (Occlusion?.PayloadBytes ?? 0) + (Motion?.PayloadBytes ?? 0) + (Reflection?.PayloadBytes ?? 0) + (Smoke?.PayloadBytes ?? 0) + (Enlarged?.PayloadBytes ?? 0));
    internal static int ScaledDimension(int value, float scale) => Math.Max(1, checked((int)Math.Ceiling(value * (double)scale)));
}

internal struct GraphicsFramePassState
{
    internal GraphicsFramePass Current { get; private set; }

    internal bool Enter(GraphicsFramePass pass)
    {
        if (!Enum.IsDefined(pass))
            throw new ArgumentOutOfRangeException(nameof(pass));
        if (pass < Current)
            throw new InvalidOperationException("World submission cannot follow the output-space overlay pass.");
        if (pass == Current)
            return false;
        Current = pass;
        return true;
    }
}
