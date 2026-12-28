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
    private readonly Dictionary<(IGraphicsMaterial Source, int Channel), IGraphicsMaterial> _landscapeMaterials = [];
    private GraphicsColor? _publishedHaze;
    private long _landscapeGeometryBytes, _landscapeControlBytes;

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
        foreach (LandscapeBelt.Chunk chunk in belt.Chunks)
            _landscapeGeometryBytes = checked(_landscapeGeometryBytes + (long)chunk.Vertices.Length * TerrainRenderVertex.SizeInBytes);
        _landscapeControlBytes = checked((long)belt.Chunks.Length * PreparedTerrainChunk.ControlPayloadBytes);
        EnsureRequiredBudgets(_residency.Enabled ? Math.Min(1, _chunks.Count) : _chunks.Count);
        _landscapePipeline = TerrainMaterialPipeline.CreateTerrainPipeline(_graphics, _surfaceDetail with { Landscape = true }, appearance);
        TerrainIndexRange full = _source.Patterns.Ranges[0];
        foreach (LandscapeBelt.Chunk chunk in belt.Chunks)
        {
            AssetPreparationScope.ThrowIfStopped();
            TerrainPalette palette = AcquirePalette(chunk.Splat.Palette);
            IGraphicsTexture? control = null; IGraphicsBuffer? vertices = null;
            try
            {
                control = _graphics.CreateTexture(chunk.Splat.CreateTextureData());
                ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(chunk.Vertices.AsSpan());
                vertices = _graphics.CreateInitializedStaticBuffer(new((ulong)bytes.Length, StaticGraphicsBufferUsage.Vertex), bytes);
                _geometryUploadBytes += bytes.Length;
                _controlUploadBytes += PreparedTerrainChunk.ControlPayloadBytes;
                TerrainLayerResource[] layers = (TerrainLayerResource[])palette.Layers.Clone();
                for (int channel = 0; channel < 3; channel++)
                {
                    IGraphicsMaterial source = layers[channel].Material.Entry!;
                    if (!_landscapeMaterials.TryGetValue((source, channel), out var entry))
                    {
                        entry = _graphics.CreateMaterial(source.Description);
                        try
                        {
                            _runtimeAssets?.RegisterTextureDependent(source, entry);
                            _landscapeMaterials.Add((source, channel), entry);
                        }
                        catch
                        {
                            _runtimeAssets?.UnregisterTextureDependent(source, entry);
                            entry.Dispose();
                            throw;
                        }
                    }
                    layers[channel] = layers[channel] with { Material = layers[channel].Material with { Entry = entry } };
                }
                _landscape.Add(new(chunk.Terrain.Coordinate, chunk.Terrain.Bounds, vertices, vertices, control, layers,
                    full.IndexCount, full.IndexCount / 3, -1, PreparedTerrainChunk.ControlPayloadBytes) { PaletteKey = palette.Key });
            }
            catch
            {
                control?.Dispose(); vertices?.Dispose(); ReleasePalette(palette.Key);
                throw;
            }
        }
        PrepareLandscapeHaze();
    }

    private void PrepareLandscapeHaze()
    {
        if (_landscape.Count == 0) return;
        GraphicsColor color = SceneBackground.Create(_graphics, Haze, _lighting);
        if (_publishedHaze == color) return;
        if (_graphics.IsRecording) throw new InvalidOperationException("Prepare landscape haze before recording.");
        foreach (var pair in _landscapeMaterials)
            pair.Value.Update(pair.Key.Source.Description with { Metallic = pair.Key.Channel == 0 ? color.Red : pair.Key.Channel == 1 ? color.Green : color.Blue });
        _publishedHaze = color;
    }

    private (int Draws, long Triangles) RenderLandscape(IGraphicsCommandContext context, ViewFrustum frustum, Span<float> constants)
    {
        if (_landscapePipeline is null) return default;
        int draws = 0; long triangles = 0;
        for (int order = 0; order < _landscape.Count; order++)
        {
            TerrainChunkRenderResource chunk = _landscape[order];
            if (!frustum.Intersects(chunk.Bounds)) continue;
            if (draws == 0)
            {
                context.SetPipeline(_landscapePipeline);
                context.SetVertexConstants(constants);
            }
            context.SetVertexBuffer(chunk.VertexBuffer, TerrainRenderVertex.SizeInBytes);
            context.DrawIndexedInstanced(chunk.IndexCount, 1, startInstance: _resources.Count + order);
            draws++; triangles += chunk.TriangleCount;
        }
        return (draws, triangles);
    }

    private void DisposeLandscape()
    {
        foreach (TerrainChunkRenderResource chunk in _landscape) chunk.Dispose();
        _landscape.Clear();
        foreach (var pair in _landscapeMaterials)
        {
            _runtimeAssets?.UnregisterTextureDependent(pair.Key.Source, pair.Value);
            pair.Value.Dispose();
        }
        _landscapeMaterials.Clear(); _publishedHaze = null;
        _landscapeGeometryBytes = _landscapeControlBytes = 0;
        _landscapePipeline?.Dispose();
        _landscapePipeline = null;
    }
}
