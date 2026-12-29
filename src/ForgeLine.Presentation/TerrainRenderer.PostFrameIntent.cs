using ForgeLine.Graphics;
using ForgeLine.Presentation.TerrainResidency;

namespace ForgeLine.Presentation;

public sealed partial class TerrainRenderer
{
    // Late observation only. No Prepare, Select, Harvest, visibility test or lazy asset resolution.
    public GraphicsPostFrameTerrainChunk[] CapturePostFrameIntent(GraphicsPostFrameRoster roster)
    {
        ArgumentNullException.ThrowIfNull(roster); ThrowIfDisposed();
        if (_graphics.IsRecording) throw new InvalidOperationException("Terrain intent is available only after completed capture.");
        if (_fineCount > GraphicsPostFrameLimits.TerrainChunks) throw new InvalidDataException("Late terrain intent exceeds structural capacity.");
        var result = new List<GraphicsPostFrameTerrainChunk>(_fineCount);
        for (int index = 0; index < _fine.Length; index++)
        {
            if (_fine[index] is not { } tile) continue;
            var chunk = _tiles.Chunk(index);
            uint palette = _materials[index].PaletteSlots;
            TerrainLayerResource[] layers = _palettes[palette];
            var references = new List<GraphicsPostFrameResourceReference>(20)
            {
                new(roster.AddTexture("terrain-surface", tile.Surface), "surface"),
                new(roster.AddBuffer("terrain-shared-indices", _indices), "shared-indices"),
                new(roster.AddTexture("terrain-control", tile.Control), "control")
            };
            if (tile.Work is { } work) references.Add(new(roster.AddTexture("terrain-work", work), "work"));
            var keys = new string[layers.Length];
            for (int layer = 0; layer < layers.Length; layer++)
            {
                var material = layers[layer].Material;
                keys[layer] = GraphicsPostFrameLimits.ValidateOptionalString(material.MaterialId.Value) ?? string.Empty;
                references.Add(new(roster.AddTexture("terrain-palette-base-color", (material.Entry?.Description.BaseColor ?? material.BaseColorTexture)), "layer-" + layer + "-base-color"));
                references.Add(new(roster.AddTexture("terrain-palette-normal", (material.Entry?.Description.Normal ?? material.NormalTexture)), "layer-" + layer + "-normal"));
                references.Add(new(roster.AddTexture("terrain-palette-orm", (material.Entry?.Description.Orm ?? material.OrmTexture)), "layer-" + layer + "-orm"));
                references.Add(new(roster.AddTexture("terrain-palette-retained-emissive", (material.Entry?.Description.Emissive ?? material.EmissiveTexture)), "layer-" + layer + "-retained-emissive"));
            }
            result.Add(new(result.Count, index, chunk.Coordinate.X, chunk.Coordinate.Z, chunk.Bounds.Minimum, chunk.Bounds.Maximum,
                0, "Chunk resident at full detail. The drawn level varies inside a chunk. Visibility is not recomputed or asserted.",
                palette, keys, [new(0, TerrainPatch.Indices, 1)], references.ToArray()));
        }
        return [.. result];
    }
}
