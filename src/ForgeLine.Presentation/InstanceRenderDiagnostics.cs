namespace ForgeLine.Presentation;

public readonly record struct InstanceRenderDiagnostics(
    int TotalInstances,
    int VisibleInstances,
    int CulledInstances,
    int DrawCalls,
    int HighLodInstances = 0,
    int ReducedLodInstances = 0,
    int RuntimeMeshInstances = 0,
    int TexturedRuntimeMeshInstances = 0,
    int FallbackMeshInstances = 0)
{
    public int Lod1Instances { get; init; }
    public int Lod2Instances { get; init; }
    public int AnimatedVegetationInstances { get; init; }
    public int VisibleVegetationInstances { get; init; }
    public int ClusterTests { get; init; }
    public int RejectedClusters { get; init; }
    public int ClusterCulledInstances { get; init; }
    public int InstanceBoundsTests { get; init; }
    public int SkippedDecalResources { get; init; }
    /// <summary>Extra mesh copies drawn for silhouettes and outlines.</summary>
    public int HighlightInstances { get; init; }
    /// <summary>Draw calls for silhouettes and outlines. <see cref="DrawCalls"/> does not include them.</summary>
    public int HighlightDrawCalls { get; init; }
    /// <summary>Visible instances that the graphics card has chosen. Its numbers are those of the last picture that it has finished.</summary>
    public int ChosenByGraphicsCard { get; init; }
    /// <summary>Visible instances that were not drawn, because others cover them completely.</summary>
    public int HiddenInstances { get; init; }
    /// <summary>
    /// Recorded draw calls for which the graphics card found nothing to show. <see cref="DrawCalls"/> and
    /// <see cref="HighlightDrawCalls"/> do not include them.
    /// </summary>
    public int EmptyDrawCalls { get; init; }
    /// <summary>Draw calls that add objects which the last picture did not show. <see cref="DrawCalls"/> does not include them.</summary>
    public int LateDrawCalls { get; init; }
    /// <summary>The view had more parts than fit in, so every object showed its lowest detail.</summary>
    public bool DetailReduced { get; init; }
    public ResourceDepositRenderDiagnostics ResourceDeposits { get; init; }
}
