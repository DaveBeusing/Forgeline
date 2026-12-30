namespace ForgeLine.Graphics;

public sealed record GraphicsConfiguration
{
    public const int MinimumBufferCount = 2;
    public const int MaximumBufferCount = 4;

    public static GraphicsConfiguration Default { get; } = new();

    public int BufferCount { get; init; } = 3;

#if DEBUG
    public bool EnableDebugLayer { get; init; } = true;
#else
    public bool EnableDebugLayer { get; init; }
#endif

    /// <summary>Lets the debug layer also check what shaders read and write. This is very slow and meant for tests.</summary>
    public bool EnableGpuValidation { get; init; }

    public bool AllowSoftwareAdapterFallback { get; init; } = true;

    public bool ForceSoftwareAdapter { get; init; }

    public bool EnableVSync { get; init; } = true;

    public bool EnableMemoryDiagnostics { get; init; }

    /// <summary>Uses the newer kind of barriers if the driver has them.</summary>
    public bool AllowEnhancedBarriers { get; init; } = true;

    /// <summary>Lets targets of one frame that are never needed at the same time use the same memory.</summary>
    public bool ShareTargetMemory { get; init; } = true;

    /// <summary>Lets the processor write frame data directly into the memory of the graphics card, where the device offers it.</summary>
    public bool FrameDataOnCard { get; init; } = true;

    /// <summary>Notes for each pixel how much of it the interface covers. Pictures for displays with a wide range need it. Colors do not change.</summary>
    public bool KeepsInterfaceShare { get; init; }

    /// <summary>Folder for pipelines that the driver has already translated. Null keeps nothing.</summary>
    public string? PipelineCacheDirectory { get; init; }

    /// <summary>The default configuration, with the debug layer if FORGELINE_D3D12_DEBUG_LAYER is 1.</summary>
    public static GraphicsConfiguration FromEnvironment() =>
        string.Equals(Environment.GetEnvironmentVariable("FORGELINE_D3D12_DEBUG_LAYER"), "1", StringComparison.Ordinal)
            ? Default with { EnableDebugLayer = true } : Default;

    internal void Validate()
    {
        if (ForceSoftwareAdapter && !AllowSoftwareAdapterFallback)
            throw new ArgumentException("Forced WARP requires software adapters to be allowed.");
        if (BufferCount is < MinimumBufferCount or > MaximumBufferCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(BufferCount),
                BufferCount,
                $"Graphics buffer count must be between {MinimumBufferCount} and {MaximumBufferCount}.");
        }
    }
}
