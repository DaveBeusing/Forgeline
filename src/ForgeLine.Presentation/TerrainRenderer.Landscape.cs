using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class TerrainRenderer
{
    private IGraphicsPipeline? _landscapePipeline;
    private readonly List<LandscapeChunk> _landscape = [];
    private readonly Dictionary<(IGraphicsMaterial Source, int Channel), IGraphicsMaterial> _landscapeMaterials = [];
    private GraphicsColor? _publishedHaze;

    // 32 x 32 cells.
    private const int LandscapePatches = 4;
    private readonly record struct LandscapeChunk(AxisAlignedBounds Bounds, List<IGraphicsTexture> Textures, TerrainPatch[] Patches);

    /// <summary>
    /// What is seen where nothing is drawn. The country around the map fades into this color. Without such a country it
    /// stays the dark color of the application.
    /// </summary>
    public GraphicsColor Background => _landscape.Count > 0 ? SceneBackground.Create(_graphics, Haze, _lighting) : GraphicsColor.ForgeLineClear;

    /// <summary>Color of the atmosphere at the current time of day.</summary>
    public Vector3 Haze { get; set; } = SceneAtmosphereSettings.Default.Graphics.Color;

    private void LoadLandscape(WorldEnvironmentSettings appearance)
    {
        if (_profile.Surroundings is not { } belt) return;
        _landscapePipeline = TerrainMaterialPipeline.CreateTerrainPipeline(_graphics, _surfaceDetail with { Landscape = true }, appearance);
        float size = belt.Ground.Settings.ChunkSizeMeters;
        foreach (LandscapeBelt.Chunk chunk in belt.Chunks)
        {
            AssetPreparationScope.ThrowIfStopped();
            var layers = (TerrainLayerResource[])LayersOf(chunk.Splat.Palette).Clone();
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
            (byte[] surface, byte[] work) = LandscapeBelt.CreateTiles(chunk, _tiles.LowestHeight, _tiles.HeightRange);
            var textures = new List<IGraphicsTexture>(3);
            _landscape.Add(new(chunk.Terrain.Bounds, textures, new TerrainPatch[LandscapePatches]));
            textures.Add(_graphics.CreateTexture(TerrainTexels.Texture(surface, LandscapeBelt.SamplesPerSide)));
            textures.Add(_graphics.CreateTexture(chunk.Splat.CreateTextureData()));
            textures.Add(_graphics.CreateTexture(TerrainTexels.Texture(work, LandscapeBelt.SamplesPerSide)));
            CountSurface(surface.Length);
            CountMaterial(work.Length + chunk.Splat.Mips.Sum(static mip => (long)mip.Pixels.Length));

            var (west, east, south, north) = belt.Borders(chunk.Terrain);
            TerrainPatchFlags flags = TerrainPatchFlags.Border | TerrainPatchFlags.NextIsSame |
                (west ? TerrainPatchFlags.WallWest : 0) | (east ? TerrainPatchFlags.WallEast : 0) |
                (south ? TerrainPatchFlags.WallSouth : 0) | (north ? TerrainPatchFlags.WallNorth : 0);
            Vector2 corner = new(chunk.Terrain.Bounds.Minimum.X, chunk.Terrain.Bounds.Minimum.Z);
            for (int part = 0; part < LandscapePatches; part++)
                _landscape[^1].Patches[part] = new()
                {
                    Place = corner + new Vector2(part & 1, part >> 1) * (size / 2), CellMeters = size / (LandscapeBelt.SamplesPerSide - 1),
                    TilePlace = corner, TileMeters = size, TileCells = LandscapeBelt.SamplesPerSide - 1,
                    Textures = new((uint)textures[0].TableIndex, (uint)textures[0].TableIndex, 0, 0), Flags = flags,
                    Control = (uint)textures[1].TableIndex, Work = (uint)textures[2].TableIndex, Materials = Describe(layers)
                };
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

    /// <summary>Returns the number of patches.</summary>
    private int RenderLandscape(IGraphicsCommandContext context, Span<float> constants)
    {
        int count = 0;
        foreach (LandscapeChunk chunk in _landscape)
        {
            if (!_frustum.Intersects(chunk.Bounds)) continue;
            if (_patches.Length < count + LandscapePatches) Array.Resize(ref _patches, Math.Max(_patches.Length * 2, count + LandscapePatches));
            chunk.Patches.CopyTo(_patches, count);
            count += LandscapePatches;
        }
        if (count == 0) return 0;
        // It has no coarser levels, so its materials never end.
        constants[42] = float.MaxValue / 4; constants[43] = float.MaxValue / 2;
        context.SetPipeline(_landscapePipeline!);
        context.SetVertexConstants(constants);
        DrawPatches(context, LandscapeUse, count, _patches.AsSpan(0, count));
        return count;
    }

    private void DisposeLandscape()
    {
        foreach (LandscapeChunk chunk in _landscape) foreach (IGraphicsTexture texture in chunk.Textures) texture.Dispose();
        _landscape.Clear();
        foreach (var pair in _landscapeMaterials)
        {
            _runtimeAssets?.UnregisterTextureDependent(pair.Key.Source, pair.Value);
            pair.Value.Dispose();
        }
        _landscapeMaterials.Clear(); _publishedHaze = null;
        _landscapePipeline?.Dispose();
        _landscapePipeline = null;
    }
}
