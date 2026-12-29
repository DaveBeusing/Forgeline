using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.TerrainResidency;

namespace ForgeLine.Presentation;

public sealed partial class TerrainRenderer
{
    // Puddles farther away are smaller than a few pixels.
    private const float ReflectionMeters = 160;

    private readonly IGraphicsPipeline? _reflectionPipeline;
    private readonly float[] _constants = new float[TerrainMaterialPipeline.RootConstantCount];
    private readonly bool[] _wet = [];

    /// <summary>Patches with puddles that were drawn again in the last frame.</summary>
    public int ReflectingPatches { get; private set; }

    /// <summary>
    /// Lets puddles mirror what the picture shows around them. Call it after everything solid. Returns true if it opened
    /// the submission for readers of the scene depth; the caller has to end it.
    /// </summary>
    public bool RenderReflections(IGraphicsCommandContext context, RtsCamera camera)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(camera);
        ReflectingPatches = 0;
        if (_reflectionPipeline is null || !_graphics.SceneReflections || DebugVisualizationMode != TerrainDebugVisualizationMode.None) return false;
        _nodes.RemoveAll(node => !Reflects(node, camera.Position));
        if (_nodes.Count == 0) return false;
        Matrix4x4 projection = camera.GetMatrices(context.Width, context.Height).Projection;
        Span<float> constants = stackalloc float[TerrainMaterialPipeline.ReflectionConstantCount];
        _constants.CopyTo(constants);
        (constants[^2], constants[^1]) = (-projection.M33, projection.M43);
        context.BeginParticlePass(reflects: true);
        context.MarkTiming(GraphicsTimingPass.Terrain);
        context.SetIndexBuffer(_indices, GraphicsIndexFormat.ThirtyTwoBit);
        context.SetPipeline(_reflectionPipeline);
        context.SetVertexConstants(constants);
        DrawPatches(context, ReflectionUse, _nodes.Count, DescribeNodes());
        context.MarkTiming(GraphicsTimingPass.Particles);
        ReflectingPatches = _nodes.Count;
        return true;
    }

    private bool Reflects(TerrainPatchSelector.Node node, Vector3 camera)
    {
        if (node.Level > TerrainPatchSelector.LastChunkLevel) return false;
        int shift = TerrainPatchSelector.LastChunkLevel - node.Level, chunk = (node.Z >> shift) * _tiles.ChunksX + (node.X >> shift);
        if (!_wet[chunk] || _fine[chunk] is null) return false;
        float side = _selector.CellMeters(node.Level) * TerrainPatch.Cells;
        Vector2 low = _tiles.Origin + new Vector2(node.X, node.Z) * side, place = new(camera.X, camera.Z);
        return Vector2.Distance(Vector2.Clamp(place, low, low + new Vector2(side)), place) < ReflectionMeters;
    }
}
