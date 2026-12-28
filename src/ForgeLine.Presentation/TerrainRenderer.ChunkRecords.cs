using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

// What differs from chunk to chunk stands in one buffer. A draw picks its record with its first instance, so no
// texture and no constant has to be set between two chunks.
public sealed partial class TerrainRenderer
{
    private readonly Dictionary<int, FrameRecords> _chunkRecords = [];
    private TerrainChunkRecord[] _chunkRecordStaging = [];

    private IGraphicsBuffer WriteChunkRecords(int frameIndex)
    {
        int count = _resources.Count + _landscape.Count;
        if (_chunkRecordStaging.Length < count) _chunkRecordStaging = new TerrainChunkRecord[Math.Max(64, count * 2)];
        for (int order = 0; order < _resources.Count; order++) _chunkRecordStaging[order] = _resources[order].Record;
        for (int order = 0; order < _landscape.Count; order++) _chunkRecordStaging[_resources.Count + order] = _landscape[order].Record;
        if (!_chunkRecords.TryGetValue(frameIndex, out FrameRecords? frame)) _chunkRecords.Add(frameIndex, frame = new());
        if (frame.Capacity < count)
        {
            frame.Buffer?.Dispose(); frame.Buffer = null; frame.Capacity = 0;
            frame.Buffer = _graphics.CreateBuffer(new((ulong)_chunkRecordStaging.Length * TerrainChunkRecord.SizeInBytes, GraphicsBufferMemory.Upload));
            frame.Capacity = _chunkRecordStaging.Length;
        }
        frame.Buffer!.SetData<TerrainChunkRecord>(_chunkRecordStaging.AsSpan(0, count));
        return frame.Buffer;
    }

    private void ReleaseChunkRecords()
    {
        foreach (FrameRecords frame in _chunkRecords.Values) frame.Buffer?.Dispose();
        _chunkRecords.Clear();
    }

    private static TerrainChunkRecord DescribeChunk(IGraphicsTexture control, TerrainLayerResource[] layers)
    {
        if (layers.Length != LayerCount) throw new InvalidOperationException($"Terrain rendering requires {LayerCount} active material layers.");
        return new((uint)control.TableIndex, (uint)layers[0].Slot | (uint)layers[1].Slot << 8 | (uint)layers[2].Slot << 16 | (uint)layers[3].Slot << 24,
            Material(0), Material(1), Material(2), Material(3),
            layers[0].WorldUvScale, layers[1].WorldUvScale, layers[2].WorldUvScale, layers[3].WorldUvScale,
            Color(0), Color(1), Color(2), Color(3));

        uint Material(int layer) => (uint)layers[layer].Material.TableIndex;
        uint Color(int layer) => PackRgb10(layers[layer].Material.BaseColorFactor);
    }

    private sealed class FrameRecords
    {
        internal IGraphicsBuffer? Buffer;
        internal int Capacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct TerrainChunkRecord(
        uint ControlTexture, uint PaletteSlots, uint Padding0, uint Padding1,
        uint Material0, uint Material1, uint Material2, uint Material3,
        Vector2 UvScale0, Vector2 UvScale1, Vector2 UvScale2, Vector2 UvScale3,
        uint Color0, uint Color1, uint Color2, uint Color3)
    {
        internal const int SizeInBytes = 80;

        internal TerrainChunkRecord(uint controlTexture, uint paletteSlots, uint material0, uint material1, uint material2, uint material3,
            Vector2 uvScale0, Vector2 uvScale1, Vector2 uvScale2, Vector2 uvScale3, uint color0, uint color1, uint color2, uint color3)
            : this(controlTexture, paletteSlots, 0, 0, material0, material1, material2, material3,
                uvScale0, uvScale1, uvScale2, uvScale3, color0, color1, color2, color3)
        {
        }
    }
}
