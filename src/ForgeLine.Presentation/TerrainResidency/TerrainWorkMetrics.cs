namespace ForgeLine.Presentation.TerrainResidency;

/// <summary>Work of the terrain renderer. Recorded evidence contains every field, so the ones without a source stay zero.</summary>
public readonly record struct TerrainWorkMetrics
{
    /// <summary>Fine tiles that were worked out while the map loaded.</summary>
    public long MeshBuilds { get; init; }
    public long SplatBuilds { get; init; }
    public long CacheHits { get; init; }
    public long CpuEvictions { get; init; }
    public int PreparedChunks { get; init; }
    public long PreparedBytes { get; init; }
    public int PendingCpuChunks { get; init; }
    public long DiscardedWorkerResults { get; init; }
    public long GeometryUploadBytes { get; init; }
    public long ControlUploadBytes { get; init; }
    public long GeometryEvictionBytes { get; init; }
    public long ControlEvictionBytes { get; init; }
    public long ResidentGeometryBytes { get; init; }
    public long ResidentControlBytes { get; init; }
    public int RequiredChunks { get; init; }
    public int ResidentChunks { get; init; }
    public int IndexPatterns { get; init; }
    public int TextureBindings { get; init; }
    public int ReducedMainChunks { get; init; }
    public int ReducedShadowChunks { get; init; }
    public long MainTriangles { get; init; }
    public long ShadowTriangles { get; init; }
    public bool IsPrepared { get; init; }
    public long EvictionCandidateVisits { get; init; }
    public long PreparationSteps { get; init; }
    public double OptionalCpuMilliseconds { get; init; }
    public double MeshMilliseconds { get; init; }
    public double SplatMilliseconds { get; init; }
    public double UploadMilliseconds { get; init; }
    public double MaterialMilliseconds { get; init; }
    public double PrepareMilliseconds { get; init; }
}
