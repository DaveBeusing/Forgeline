using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.WorldSelection;
using ForgeLine.Presentation.WorldTables;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// Tells the loader of textures and meshes how large everything is on the screen. What the processor draws is known after
// every selection. The objects of the graphics card are visited in turn, some with every picture.
public sealed partial class SimpleInstanceRenderer
{
    /// <summary>Objects of the graphics card that one picture visits.</summary>
    internal const int MeasuredObjects = 16_384;
    /// <summary>Pictures between two plans, so that a short look at something does not exchange everything.</summary>
    private const int PicturesPerPlan = 8;
    /// <summary>What only throws a shadow needs less detail, and what is beside the picture may come into it.</summary>
    private const float UnseenShare = .25f, BesideShare = .5f;

    // Workers may not ask the store.
    private readonly bool _streams;
    private float[] _lookSizes = [];
    private int _measuredSlots, _measuredPictures;
    private long _meshGeneration, _measuredSelection, _shadowShapes;
    private bool _everythingMeasured, _planned;

    /// <summary>What the loader has done and what it still waits for. Null if everything was loaded at the start.</summary>
    public AssetStreamingDiagnostics? StreamingDiagnostics => _runtimeAssets?.Streamer?.Diagnostics;
    /// <summary>True if the last picture had everything that it needs. Always true without streaming.</summary>
    public bool DetailSettled => _runtimeAssets?.Streamer is not { } streamer || streamer.Settled;

    /// <summary>
    /// Waits until the textures and meshes of the last picture are there, or until the time is over. Meant for a loading screen
    /// and for a time when no picture is prepared or recorded.
    /// </summary>
    public void SettleDetail(TimeSpan limit)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, TimeSpan.Zero);
        if (_runtimeAssets is not { Streamer: not null, FrameActive: false } assets) return;
        AdvanceStreaming();
        assets.SettleStreaming(limit);
    }

    // The first picture asks for everything at once.
    private bool EnoughPictures => !_planned || _measuredPictures >= PicturesPerPlan;

    private void AdvanceStreaming()
    {
        // The renderer of the decoration shares the store and only reports what it shows.
        if (!_streams || _decorationPass) return;
        InvalidateSelection();
        _runtimeAssets!.AdvanceStreaming(_everythingMeasured);
        if (_everythingMeasured) { _everythingMeasured = false; _planned = true; _measuredSlots = _measuredPictures = 0; }
    }

    /// <summary>Call after the lookups of a new frame may begin, before the first selection.</summary>
    private void FollowMeshes()
    {
        if (_runtimeAssets is not { } assets || _meshGeneration == assets.MeshGeneration) return;
        _meshGeneration = assets.MeshGeneration;
        for (int number = 0; number < _cardGroups.Count; number++)
        {
            CardGroup group = _cardGroups[number];
            // Only whole meshes are exchanged.
            if (!group.Key.UsesRuntimeMesh || group.Key.PartIndex >= 0 || !assets.TryGetMesh(group.Key.RuntimeMeshId.Value, out RuntimeMeshBuffers mesh, out _) ||
                (ReferenceEquals(mesh.VertexBuffer, group.Mesh.VertexBuffer) && ReferenceEquals(mesh.IndexBuffer, group.Mesh.IndexBuffer) && mesh.FirstIndex == group.Mesh.FirstIndex && mesh.IndexCount == group.Mesh.IndexCount)) continue;
            group.Mesh = mesh;
            _cardObjects!.Looks.Groups.Set(number, _cardObjects.Looks.Groups[number] with { IndexCount = (uint)mesh.IndexCount, FirstIndex = (uint)mesh.FirstIndex });
        }
    }

    /// <summary>True if kept shadows still show the coarser models. They are drawn once more when all models are there, not for each of them.</summary>
    private bool ShadowShapesChanged => _runtimeAssets?.Streamer is { } streamer && streamer.Shapes != _shadowShapes && streamer.ShapesSettled;
    private void ForgetShadowShapes() { if (ShadowShapesChanged) _shadowShapes = _runtimeAssets!.Streamer!.Shapes; }

    private void ReportDetail(in SelectionInput input)
    {
        if (_runtimeAssets?.Streamer is not { } streamer) return;
        float pixels = input.Height / (float)RtsVisualReference.Height;
        for (int i = 0; i < _activeBlocks; i++)
            foreach (BlockGroup group in _blocks[i].Groups)
                if (group.Mesh >= 0)
                    streamer.Want(_passMeshEntries[group.Mesh].Id, group.Key.Material >= 0 ? MaterialOf(group.Key.Material).TableIndex : 0, group.Largest * pixels);
        // Callers without a prepared frame select several times for one picture.
        if (_decorationPass || _measuredSelection == Selections) return;
        _measuredSelection = Selections;
        _measuredPictures++;
        if (_cardSelects) MeasureCardObjects(input, streamer);
        else _everythingMeasured = EnoughPictures;
    }

    private void MeasureCardObjects(in SelectionInput input, AssetStreamer streamer)
    {
        ObjectSelection objects = _cardObjects!;
        if (_measuredSlots >= _tables.ObjectEnd)
        {
            _everythingMeasured |= EnoughPictures;
            return;
        }
        if (_lookSizes.Length < objects.Looks.End) Array.Resize(ref _lookSizes, objects.Looks.End);
        int from = _measuredSlots;
        _measuredSlots = _planned ? Math.Min(from + MeasuredObjects, _tables.ObjectEnd) : _tables.ObjectEnd;
        objects.Measure(from, _measuredSlots, _tables.ObjectRecords, _viewFrusta[0], _selectionFrame.CameraPosition, input.Matrices.Projection.M22 * RtsVisualReference.Height,
            BesideShare, _lookSizes);
        if (_measuredSlots < _tables.ObjectEnd) return;

        float pixels = input.Height / (float)RtsVisualReference.Height;
        for (int look = 0; look < objects.Looks.End; look++)
        {
            float size = _lookSizes[look];
            if (!(size > 0)) continue;
            _lookSizes[look] = 0;
            LookRecord record = objects.Looks.Looks[look];
            for (int level = 0; level <= record.Deepest; level++)
            {
                // The level is in use up to this size. Negative limits are distances, there every level may be in use.
                float limit = level == 0 ? 0 : level == 1 ? record.SecondLevel : record.ThirdLevel, next = level == record.Deepest ? 0 : level == 0 ? record.SecondLevel : record.ThirdLevel;
                const float margin = 1 + ScreenSpaceLod.Hysteresis;
                if (next > 0 && size * _lodDiameterScale * margin < next) continue;
                float largest = limit > 0 ? MathF.Min(size, limit * margin / _lodDiameterScale) : size;
                (uint first, uint count) = record.Level(level);
                for (uint part = first; part < first + count; part++)
                {
                    PartRecord drawn = objects.Looks.Parts[(int)part];
                    InstanceBatchKey key = _cardGroups[(int)drawn.Object].Key;
                    if (key.UsesRuntimeMesh) streamer.Want(key.RuntimeMeshId, key.UsesRuntimeMaterial ? (int)drawn.Material : 0, largest * pixels);
                }
            }
        }
        _everythingMeasured = EnoughPictures;
    }
}
