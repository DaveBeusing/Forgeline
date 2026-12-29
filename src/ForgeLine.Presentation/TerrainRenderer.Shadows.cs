using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Graphics.RenderContracts;
using ForgeLine.Presentation.TerrainResidency;

namespace ForgeLine.Presentation;

public sealed partial class TerrainRenderer
{
    private readonly ulong?[] _keptGround = new ulong?[GraphicsShadowCascades.MaximumCount];
    private readonly int[] _keptVersion = new int[GraphicsShadowCascades.MaximumCount];

    /// <summary>The pieces of ground in the shadow view that was drawn last. The graphics device counts each one as a caster.</summary>
    public int LastShadowPatches { get; private set; }

    /// <summary>
    /// Draws the ground into one shadow view. It has the same shape as in the picture, so the camera has to be known: call
    /// <see cref="Prepare(RtsCamera, int, int)"/> first.
    /// </summary>
    /// <param name="kept">The view stays for later frames, which may look at other places.</param>
    public int RenderShadow(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumDraws, bool kept = false)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(context);
        frame.Validate();
        ArgumentOutOfRangeException.ThrowIfNegative(maximumDraws);
        IGraphicsPipeline pipeline = _shadowPipeline ?? throw new NotSupportedException("Terrain shadows were not configured at construction.");
        TerrainView view = _view ?? throw new InvalidOperationException("Prepare the terrain before its first shadow.");
        if (frame.Cascade == 0) _shadowTriangles = 0;
        ViewFrustum light = ViewFrustum.FromViewProjection(frame.ViewProjection);
        if (kept)
        {
            // Without a draw the view has no ground to keep.
            _keptGround[frame.Cascade] = maximumDraws == 0 ? null : GroundState(light);
            _keptVersion[frame.Cascade] = maximumDraws == 0 ? -1 : _groundVersion;
        }
        if (maximumDraws == 0) return 0;
        _nodes.Clear();
        _selector.Select(view, light, _nodes);
        // Its shadow has to fall into the picture.
        if (!kept)
        {
            Matrix4x4 projection = frame.ViewProjection;
            for (int index = _nodes.Count - 1; index >= 0; index--)
                if (!DirectionalShadowProjection.ShadowReaches(_frustum, projection, _selector.Bounds(_nodes[index]), _tiles.LowestHeight))
                {
                    _nodes[index] = _nodes[^1];
                    _nodes.RemoveAt(_nodes.Count - 1);
                }
        }
        if (_nodes.Count == 0) return 0;
        Span<float> constants = stackalloc float[TerrainMaterialPipeline.ShadowConstantCount];
        WriteMatrix(frame.ViewProjection, constants);
        constants[16] = _tiles.LowestHeight; constants[17] = _tiles.HeightRange;
        (_tiles.Origin + _tiles.Size).CopyTo(constants[18..]);
        view.Constants.CopyTo(constants[20..]);
        context.SetPipeline(pipeline);
        context.SetVertexConstants(constants);
        context.SetIndexBuffer(_indices, GraphicsIndexFormat.ThirtyTwoBit);
        DrawPatches(context, frame.Cascade, _nodes.Count, DescribeNodes());
        LastShadowPatches = _nodes.Count;
        _shadowTriangles += (long)_nodes.Count * TerrainPatch.Indices / 3;
        return 1;
    }

    /// <summary>True if the kept shadow shows the ground as this frame draws it. It changes only while chunks come and go.</summary>
    internal bool KeepsShadow(in GraphicsDirectionalShadowFrame frame)
    {
        if (_keptVersion[frame.Cascade] == _groundVersion) return true;
        if (_keptGround[frame.Cascade] != GroundState(ViewFrustum.FromViewProjection(frame.ViewProjection))) return false;
        _keptVersion[frame.Cascade] = _groundVersion;
        return true;
    }

    // Names what is loaded inside a view.
    private ulong GroundState(in ViewFrustum view)
    {
        if (AllFineLoaded) return 0;
        ulong state = 14695981039346656037;
        for (int index = 0; index < _tiles.ChunkCount; index++)
            if (view.Intersects(_tiles.Chunk(index).Bounds))
                state = (state ^ (_fine[index] is null ? uint.MaxValue : MissingAt(index % _tiles.ChunksX, index / _tiles.ChunksX))) * 1099511628211;
        return state;
    }
}
