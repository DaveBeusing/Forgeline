namespace ForgeLine.Presentation;

// Read on the render owner after a successful submission. No per-frame sampling cost.
public readonly record struct InstanceSubmissionMetrics(
    int StagingCapacity,
    long BatchInstanceCapacity,
    int BatchCapacity,
    int SubmittedInstances,
    long UploadBytes,
    int PipelineBindings,
    int TextureBindings)
{
    /// <summary>Everything the objects of this renderer sent for the picture so far: all views, changes and motion. <see cref="UploadBytes"/> is the part of the last view.</summary>
    public long FrameUploadBytes { get; init; }
    /// <summary>Retained capacity of the list that all views share.</summary>
    public int SelectedPartCapacity { get; init; }
    public int SkinEvaluatedPoses { get; init; }
    public int SkinStaticFallbacks { get; init; }
    public long SkinUploadBytes { get; init; }
    public long SnapshotIndexBytes { get; init; }
    public int MechanicalPartInstances { get; init; }
    public int MechanicalTransformScratchBytes { get; init; }
}
