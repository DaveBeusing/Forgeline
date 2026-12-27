using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Graphics.RenderContracts;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class TerrainRenderer
{
    private IGraphicsPipeline? _landscapePipeline;
    private readonly List<TerrainChunkRenderResource> _landscape = [];

    /// <summary>
    /// What is seen where nothing is drawn. The country around the map fades into this color. Without such a country it
    /// stays the dark color of the application.
    /// </summary>
    public GraphicsColor Background => _landscape.Count > 0 ? SceneBackground.Create(_graphics, Haze, _lighting) : GraphicsColor.ForgeLineClear;

    /// <summary>Color of the atmosphere at the current time of day.</summary>
    public Vector3 Haze { get; set; } = SceneAtmosphereSettings.Default.Graphics.Color;

    private void LoadLandscape(WorldEnvironmentSettings appearance)
    {
        if (_profile.Surroundings is not { } belt || _meshSettings.VertexSamplesPerSide != LandscapeBelt.SamplesPerSide) return;
        _landscapePipeline = TerrainMaterialPipeline.CreateTerrainPipeline(_graphics, _surfaceDetail with { Landscape = true }, appearance);
        TerrainIndexRange full = _source.Patterns.Ranges[0];
        foreach (LandscapeBelt.Chunk chunk in belt.Chunks)
        {
            TerrainPalette palette = AcquirePalette(chunk.Splat.Palette);
            IGraphicsTexture? control = null; IGraphicsBuffer? vertices = null;
            try
            {
                control = _graphics.CreateTexture(chunk.Splat.CreateTextureData());
                ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(chunk.Vertices.AsSpan());
                vertices = _graphics.CreateInitializedStaticBuffer(new((ulong)bytes.Length, StaticGraphicsBufferUsage.Vertex), bytes);
                _landscape.Add(new(chunk.Terrain.Coordinate, chunk.Terrain.Bounds, vertices, vertices, control, palette.Layers,
                    full.IndexCount, full.IndexCount / 3, -1, PreparedTerrainChunk.ControlPayloadBytes) { PaletteKey = palette.Key });
            }
            catch
            {
                control?.Dispose(); vertices?.Dispose(); ReleasePalette(palette.Key);
                throw;
            }
        }
    }

    private (int Draws, long Triangles) RenderLandscape(IGraphicsCommandContext context, ViewFrustum frustum, Span<float> constants)
    {
        if (_landscapePipeline is null) return default;
        int draws = 0; long triangles = 0;
        TerrainLayerResource[]? bound = null;
        GraphicsColor background = Background;
        ReadOnlySpan<float> haze = [background.Red, background.Green, background.Blue];
        foreach (TerrainChunkRenderResource chunk in _landscape)
        {
            if (!frustum.Intersects(chunk.Bounds)) continue;
            if (draws == 0) context.SetPipeline(_landscapePipeline);
            bool changed = !ReferenceEquals(bound, chunk.Layers);
            if (changed)
            {
                WriteLayerConstants(chunk.Layers, constants);
                for (int layer = 0; layer < haze.Length; layer++)
                    constants[32 + layer] = BitConverter.UInt32BitsToSingle(PackRg16(chunk.Layers[layer].Material.RoughnessFactor, haze[layer]));
                context.SetVertexConstants(constants);
                bound = chunk.Layers;
            }
            context.SetVertexBuffer(chunk.VertexBuffer, TerrainRenderVertex.SizeInBytes);
            BindTerrainTextures(context, chunk, changed);
            context.DrawIndexed(chunk.IndexCount, 0);
            draws++; triangles += chunk.TriangleCount;
        }
        return (draws, triangles);
    }

    private void DisposeLandscape()
    {
        foreach (TerrainChunkRenderResource chunk in _landscape) chunk.Dispose();
        _landscape.Clear();
        _landscapePipeline?.Dispose();
        _landscapePipeline = null;
    }
}
