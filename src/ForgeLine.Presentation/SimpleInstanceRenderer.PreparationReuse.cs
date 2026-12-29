namespace ForgeLine.Presentation;

public readonly record struct RenderPreparationReuseMetrics(int MeshLookupHits, int MaterialLookupHits,
    int DeformedPoses, int ReusedPoses, int ReusedSkinUploads);

public sealed partial class SimpleInstanceRenderer
{
    public RenderPreparationReuseMetrics PreparationReuse => new(
        _runtimeAssets?.ReusedMeshLookups ?? 0,
        _runtimeAssets?.ReusedMaterialLookups ?? 0,
        // Every squad has its own joints. All views of a picture share them.
        _poses.Count, 0, 0);
}
