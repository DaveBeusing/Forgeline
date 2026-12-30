using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Presentation.RenderSubmission;

namespace ForgeLine.Presentation;

// Soldiers move on the graphics card. The processor only works out their joints, once for all views of a picture.
public sealed partial class SimpleInstanceRenderer
{
    // Marks the batches of posed soldiers. Every squad in them names its joints.
    private const int PosedPart = -2, PoseNumberBytes = 8, InfluenceBytes = 8;
    private const int InfluenceSlot = 2, PoseNumberSlot = 3;

    /// <summary>Off, soldiers move with fewer poses and change their posture without steps.</summary>
    public bool SoldierMotion { get; set; } = true;

    /// <summary>Off, hatches stay shut, antennas stay stiff, and both are drawn together with the vehicle.</summary>
    public bool MovingFittings { get; set; } = true;

    private readonly SoldierPoses _poses;
    private readonly List<PoseNumbers> _poseNumbers = [];
    private long _posedSelection = -1;
    private (IGraphicsBuffer Buffer, int Offset) _joints;
    private IGraphicsPipeline? _posedPipeline, _posedShadowPipeline, _posedSilhouettePipeline, _posedOutlinePipeline, _posedMotionPipeline;

    private void CreatePosedPipelines(IGraphicsPipelineFactory graphics, WorldEnvironmentSettings appearance, bool unitHighlights)
    {
        _posedPipeline = InstanceMaterialPipeline.CreateTexturedPipeline(graphics, appearance, posed: true);
        if (graphics.DirectionalShadows.Enabled) _posedShadowPipeline = DirectionalShadowCasterPipeline.Create(graphics, posed: true);
        if (graphics.TemporalAntialiasing) _posedMotionPipeline = InstanceMotionPipeline.Create(graphics, posed: true);
        if (!unitHighlights) return;
        _posedSilhouettePipeline = UnitHighlightPipeline.Create(graphics, hiddenOnly: true, posed: true);
        _posedOutlinePipeline = UnitHighlightPipeline.Create(graphics, hiddenOnly: false, posed: true);
    }

    private IGraphicsPipeline PosedPipelineOf(InstanceBatchKind stage, bool shadow) => (stage switch
    {
        InstanceBatchKind.Silhouette => _posedSilhouettePipeline,
        InstanceBatchKind.Outline => _posedOutlinePipeline,
        _ => shadow ? _posedShadowPipeline : _posedPipeline
    }) ?? throw new InvalidOperationException("The pipelines of posed soldiers are unavailable.");

    // All views of a frame share one selection, so the first one does this for the others.
    private void PoseSoldiers()
    {
        if (_posedSelection == Selections && !_poses.Finished) return;
        _posedSelection = Selections;
        _poses.Begin();
        if (_posedPipeline is null) return;
        ReadOnlySpan<PartGroup> groups = CollectionsMarshal.AsSpan(_partGroups);
        for (int i = 0; i < _activeBlocks; i++)
        {
            SelectionBlock block = _blocks[i];
            foreach (int index in CollectionsMarshal.AsSpan(block.Special))
            {
                ref readonly SelectedPart part = ref block.Parts.Items[index];
                if (part.SkinDetail <= 0) continue;
                ref readonly PartGroup group = ref groups[block.Groups[part.Group].Group];
                if (group.Mesh.Skin is not { } skin || group.Mesh.Influences is null) continue;
                ref readonly RenderInstance instance = ref _preparedRoots.Get(_selectionInput.World, part.Root).Instance;
                _poses.Add(new(part.Root, skin, instance.MechanicalPose.Infantry, instance.Entity, instance.DebugIdentity, part.SkinDetail, part.Diameter,
                    (part.Views & _selectionFrame.MainViews) != 0, SkinPresentationBounds.LevelOf(group.Key.RuntimeMeshId) == 2) { Simple = !SoldierMotion });
            }
        }
        _poses.Compose(_parallel ? _workers : null);
    }

    /// <summary>Sends the joints of the picture and the list that tells every drawn squad where to find its own.</summary>
    private IGraphicsBuffer? WritePoses(IGraphicsCommandContext context, out int offset)
    {
        offset = 0;
        _poseNumbers.Clear();
        for (int index = 0; index < _activeBatchCount; index++)
        {
            InstanceBatch batch = _batches[index];
            if (!batch.IsPosed || batch.Count == 0) continue;
            batch.PoseOffset = _poseNumbers.Count;
            foreach (PartAddress part in batch.Parts.Items) AddPose(part.Root);
            foreach (int root in batch.CopyRoots.Items) AddPose(root);
        }
        return _poseNumbers.Count == 0 ? null : WritePoseNumbers(context, _poseNumbers, out offset);

        void AddPose(int root)
        {
            (uint now, uint earlier) = _poses.Find(root)!.Value;
            _poseNumbers.Add(new(now, earlier));
        }
    }

    private IGraphicsBuffer WritePoseNumbers(IGraphicsCommandContext context, List<PoseNumbers> numbers, out int offset)
    {
        _arena.Begin(context.FrameIndex);
        long before = _arena.WrittenBytes;
        _joints = _poses.Upload(context, _arena, motion: _motionPipeline is not null, resident: UsesTables(context));
        (IGraphicsBuffer buffer, offset) = _arena.Write<PoseNumbers>(CollectionsMarshal.AsSpan(numbers));
        CountUpload(_arena.WrittenBytes - before);
        return buffer;
    }

    private void BindJoints(IGraphicsCommandContext context, IGraphicsPipeline pipeline)
    {
        if (pipeline.Description.VertexShaderBuffer) context.SetVertexShaderBuffer(_joints.Buffer, _joints.Offset);
    }

    private static void BindSoldiers(IGraphicsCommandContext context, InstanceBatch batch, IGraphicsBuffer numbers, int offset)
    {
        context.SetVertexBuffer(batch.RuntimeMesh.Influences!, InfluenceBytes, inputSlot: InfluenceSlot);
        context.SetVertexBuffer(numbers, PoseNumberBytes, offset, inputSlot: PoseNumberSlot);
    }

    /// <summary>What a pipeline needs in addition to move the vertices of soldiers, see Posing.hlsli.</summary>
    internal static GraphicsVertexElement[] PosedElements =>
    [
        new("SKININFLUENCE", 0, GraphicsVertexElementFormat.UInt2, 0, InfluenceSlot),
        new("INSTANCEPOSE", 0, GraphicsVertexElementFormat.UInt2, 0, PoseNumberSlot, GraphicsVertexInputRate.PerInstance, 1)
    ];

    internal const string PosedDefine = "#define POSED 1\n";

    private void ReleasePosedPipelines()
    {
        _posedPipeline?.Dispose(); _posedShadowPipeline?.Dispose(); _posedSilhouettePipeline?.Dispose(); _posedOutlinePipeline?.Dispose(); _posedMotionPipeline?.Dispose();
    }

    /// <summary>The first joint of a squad in this picture and in the one before.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PoseNumbers(uint Now, uint Earlier);
}
