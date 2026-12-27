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
    /// <summary>Filled indirect main-view draws in the last completed graphics-card picture, not the current submissions.</summary>
    public int CompletedGraphicsCardDrawCalls { get; init; }
    /// <summary>Filled indirect highlight draws in that same completed picture.</summary>
    public int CompletedGraphicsCardHighlightDrawCalls { get; init; }
    /// <summary>Empty indirect submissions in that same completed picture. Current draw totals already include empty submissions.</summary>
    public int CompletedGraphicsCardEmptyDrawCalls { get; init; }
    /// <summary>The view had more parts than fit in, so every object showed its lowest detail.</summary>
    public bool DetailReduced { get; init; }
    public ResourceDepositRenderDiagnostics ResourceDeposits { get; init; }
}
