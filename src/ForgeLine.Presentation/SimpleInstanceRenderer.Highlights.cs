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
    private Vector4? _silhouetteColor;
    private Vector4? _outlineColor;
    private Vector2 _outlineExtent;
    private bool _decorationsRecorded;

    /// <summary>The uniforms of all squads. It belongs to the climate of a map, so it is set before the first picture.</summary>
    public UnitCamouflage Camouflage { get; init; }

    /// <summary>The color of the dust on objects, linear. It comes from the ground of the map.</summary>
    public Vector3 Dust { get; init; } = BiomeLook.Temperate.Dust;

    private float PackedDust()
    {
        Vector3 color = Vector3.Clamp(Dust, Vector3.Zero, Vector3.One) * 255 + new Vector3(.5f);
        return BitConverter.UInt32BitsToSingle((uint)color.X | (uint)color.Y << 8 | (uint)color.Z << 16);
    }

    /// <summary>Sets the highlighted units for the next recorded frame. <paramref name="pixelScale"/> converts
    /// design pixels to rendered pixels and includes display scale and resolution scale.</summary>
    public void ConfigureHighlights(in UnitHighlightView view, TacticalDisplaySettings settings, float pixelScale)
    {
        ThrowIfDisposed();
        _highlights.Configure(view, settings, pixelScale);
    }

    private bool HighlightsRecorded(bool excludedPass)
    {
        _silhouetteColor = _outlineColor = null;
        return !excludedPass && _silhouettePipeline is not null && _highlights.Active;
    }

    // Effects do not hide units either, so they are drawn together with the units in the foreground.
    private void BeginHighlight(int root, int width, int height)
    {
        (_silhouetteColor, _outlineColor) = _highlights.Resolve(_preparedRoots.Get(_selectionInput.World, root).Instance);
        _outlineExtent = new Vector2(2f / width, 2f / height) * _highlights.OutlineWidth;
    }

    private void AddHighlights(bool usesMesh, in RuntimeMeshBuffers mesh, AssetId meshId, int part, int root, in Matrix4x4 world, long order)
    {
        if (_silhouetteColor is { } silhouette)
            AddCopy(HighlightBatch(InstanceBatchKind.Silhouette, usesMesh, mesh, meshId, part, order), root,
                new(world, silhouette, new(0, 0, UnitHighlights.SilhouetteDepthTolerance, 0), default));
        if (_outlineColor is not { } outline) return;
        InstanceBatch batch = HighlightBatch(InstanceBatchKind.Outline, usesMesh, mesh, meshId, part, order);
        foreach (Vector2 direction in _highlights.OutlineDirections)
            AddCopy(batch, root, new(world, outline, new(direction * _outlineExtent, UnitHighlights.OutlineDepthTolerance, 0), default));
    }

    private static void AddCopy(InstanceBatch batch, int root, in InstanceRenderData copy)
    {
        batch.Copies.Add(copy);
        if (batch.IsPosed) batch.CopyRoots.Add(root);
    }

    private InstanceBatch HighlightBatch(InstanceBatchKind kind, bool usesMesh, in RuntimeMeshBuffers mesh, AssetId meshId, int part, long order)
    {
        var key = new InstanceBatchKey(usesMesh, meshId, false, default, part, kind);
        if (!_batchLookup.TryGetValue(key, out InstanceBatch? batch))
            _batchLookup.Add(key, batch = RentBatch(key, mesh, default, order));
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
