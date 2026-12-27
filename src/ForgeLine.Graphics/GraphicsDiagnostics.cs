namespace ForgeLine.Graphics;

public sealed record GraphicsResourceDiagnostics(
    int LoadedTextureCount,
    long ResidentTextureBytes,
    int ShaderResourceDescriptorsUsed,
    int ShaderResourceDescriptorCapacity,
    long TextureBindingFailureCount)
{
    public int PeakLoadedTextureCount { get; init; }

    public long PeakResidentTextureBytes { get; init; }

    public int PeakShaderResourceDescriptorsUsed { get; init; }

    /// <summary>Used descriptors that belong to no asset texture: the material table's empty texture and views of compute and off-screen passes.</summary>
    public int WorkDescriptorsUsed { get; init; }

    public long TextureUploadCount { get; init; }

    public long TextureReleaseCount { get; init; }
}

public sealed record GraphicsDebugDiagnostics(
    bool Enabled,
    long WarningCount,
    long ErrorCount);

public readonly record struct GraphicsParticleDiagnostics(bool DepthEnabled, ulong GpuSubmissionFence, double? UpdateAndRenderGpuMilliseconds, int DepthDescriptors);

public sealed record GraphicsDiagnostics(
    GraphicsDeviceInfo Device,
    GraphicsSurfaceInfo Surface)
{
    public GraphicsPostProcessingDiagnostics? PostProcessing { get; init; }
    public GraphicsFrameDiagnostics? Frame { get; init; }
    public GraphicsParticleDiagnostics? Particles { get; init; }
    public GraphicsDirectionalShadowDiagnostics? DirectionalShadows { get; init; }
    public GraphicsLocalLightDiagnostics LocalLights { get; init; }
    public GraphicsAmbientOcclusionDiagnostics AmbientOcclusion { get; init; }
    public GraphicsTemporalDiagnostics Temporal { get; init; }
    public GraphicsAtmosphereDiagnostics? Atmosphere { get; init; }
    public GraphicsMemoryDiagnostics? Memory { get; init; }
    /// <summary>Graphics memory of this device by what it is for. <see cref="Memory"/> has the budget of the whole process.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public GraphicsMemoryUse MemoryUse { get; init; }
    public GraphicsHealthDiagnostics Health { get; init; } = new(0, 0, 0, 0, 0, 0, null);
    public GraphicsResourceDiagnostics Resources { get; init; } =
        new(
            0,
            0,
            0,
            0,
            0);

    public bool GpuTimingAvailable { get; init; }

    public ulong TimestampFrequencyHz { get; init; }

    public double? GpuFrameMilliseconds { get; init; }

    /// <summary>Graphics time per part of the frame, from the same completed frame.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public GraphicsPassTimings PassTimings { get; init; }

    public GraphicsDebugDiagnostics Debug { get; init; } =
        new(
            false,
            0,
            0);
}

public readonly record struct GraphicsFrameDiagnostics(
    GraphicsFramePlan Plan,
    ulong CpuSubmission,
    double WorldCpuMilliseconds,
    double? OverlayCpuMilliseconds,
    ulong GpuSubmissionFence,
    double? WorldGpuMilliseconds,
    double? OverlayGpuMilliseconds)
{
    public double? FrameWaitMilliseconds { get; init; }
    public double? PresentMilliseconds { get; init; }
    public double? CompositeCpuMilliseconds { get; init; }
    public int CompositeDrawCalls => CompositeCpuMilliseconds.HasValue ? 1 : 0;
    public int BackgroundDrawCalls { get; init; }
    public double? CompositeGpuMilliseconds { get; init; }
    public string? GpuTimingUnavailableReason { get; init; }
    public string? IntermediateUnavailableReason { get; init; } = "Linear scene composition is disabled.";
}

public sealed record GraphicsMemoryDiagnostics(
    bool Available,
    ulong LocalBudgetBytes,
    ulong LocalUsageBytes,
    ulong NonLocalBudgetBytes,
    ulong NonLocalUsageBytes,
    string? FailureReason);

public readonly record struct GraphicsHealthDiagnostics(
    int LiveResourceCount,
    int PendingRetirementCount,
    int PeakPendingRetirementCount,
    long ReleasedResourceCount,
    long FenceWaitCount,
    long SubmissionFaultCount,
    string? FailureReasonCode);
