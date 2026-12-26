using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

public sealed partial class SimpleInstanceRenderer
{
    private enum InstanceBatchKind : byte { World, Decal, Silhouette, Outline, Foreground }

    // Marks on the ground blend with what is below them, so everything solid is drawn first.
    private static readonly InstanceBatchKind[] Stages = [InstanceBatchKind.World, InstanceBatchKind.Decal];
    private static readonly InstanceBatchKind[] HighlightStages =
        [InstanceBatchKind.World, InstanceBatchKind.Decal, InstanceBatchKind.Silhouette, InstanceBatchKind.Outline, InstanceBatchKind.Foreground];

    private readonly IGraphicsPipeline? _silhouettePipeline;
    private readonly IGraphicsPipeline? _outlinePipeline;
    private readonly UnitHighlights _highlights = new();
    private InstanceBatchKind _batchKind;
    private Vector4? _silhouetteColor;
    private Vector4? _outlineColor;
    private Vector2 _outlineExtent;
    private bool _decorationsRecorded;

    /// <summary>Sets the highlighted units for the next recorded frame. <paramref name="pixelScale"/> converts
    /// design pixels to rendered pixels and includes display scale and resolution scale.</summary>
    public void ConfigureHighlights(in UnitHighlightView view, TacticalDisplaySettings settings, float pixelScale)
    {
        ThrowIfDisposed();
        _highlights.Configure(view, settings, pixelScale);
    }

    private bool HighlightsRecorded(bool excludedPass)
    {
        _batchKind = InstanceBatchKind.World;
        _silhouetteColor = _outlineColor = null;
        return !excludedPass && _silhouettePipeline is not null && _highlights.Active;
    }

    private void BeginHighlight(in RenderInstance instance, int width, int height)
    {
        // Effects do not hide units either, so they are drawn together with the units.
        _batchKind = instance.UnitFeature.IsSpecified || instance.VfxFeature.IsSpecified
            ? InstanceBatchKind.Foreground : InstanceBatchKind.World;
        (_silhouetteColor, _outlineColor) = _highlights.Resolve(instance);
        _outlineExtent = new Vector2(2f / width, 2f / height) * _highlights.OutlineWidth;
    }

    private void AddHighlights(bool usesMesh, RuntimeMeshBuffers mesh, AssetId meshId, int part, in Matrix4x4 world)
    {
        if (_silhouetteColor is { } silhouette)
            HighlightBatch(InstanceBatchKind.Silhouette, usesMesh, mesh, meshId, part).Instances.Add(
                new(world, silhouette, new(0, 0, UnitHighlights.SilhouetteDepthTolerance, 0), default));
        if (_outlineColor is not { } outline) return;
        InstanceBatch batch = HighlightBatch(InstanceBatchKind.Outline, usesMesh, mesh, meshId, part);
        foreach (Vector2 direction in _highlights.OutlineDirections)
            batch.Instances.Add(new(world, outline,
                new(direction * _outlineExtent, UnitHighlights.OutlineDepthTolerance, 0), default));
    }

    private InstanceBatch HighlightBatch(InstanceBatchKind kind, bool usesMesh, RuntimeMeshBuffers mesh, AssetId meshId, int part)
    {
        var key = new InstanceBatchKey(usesMesh, meshId, false, default, part, kind);
        if (!_batchLookup.TryGetValue(key, out InstanceBatch? batch))
        {
            batch = RentBatch(usesMesh, mesh, false, default, kind);
            _batchLookup.Add(key, batch);
        }
        return batch;
    }

    // Shrubs and grass must be in the depth buffer before a unit behind them can be recognized as hidden.
    private void RecordDecorationsBeforeHighlights(IGraphicsCommandContext context, RtsCamera camera, RenderWorld world,
        double? presentationSeconds)
    {
        if (world.CurrentSnapshot?.ChunkDecorations is null) return;
        (_decorations ?? throw new InvalidOperationException("Prepare decoration before recording.")).Render(context, camera, world, presentationSeconds);
        _decorationsRecorded = true;
    }
}
