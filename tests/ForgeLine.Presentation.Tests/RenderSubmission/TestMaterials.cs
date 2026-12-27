using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Presentation.Tests.RenderSubmission;

/// <summary>A material table without a device: it gives out numbers from one on and remembers what stands behind them.</summary>
internal sealed class TestMaterials
{
    private readonly List<Entry> _entries = [];

    internal IGraphicsMaterial Create(GraphicsMaterialDescription description)
    {
        var entry = new Entry(_entries.Count + 1, description);
        _entries.Add(entry);
        return entry;
    }

    internal int Count => _entries.Count;
    internal int Live => _entries.Count(static entry => !entry.Disposed);

    /// <summary>The material of an uploaded instance, 28 numbers each.</summary>
    internal GraphicsMaterialDescription Of(ReadOnlySpan<float> instances, int instance) =>
        _entries[BitConverter.SingleToInt32Bits(instances[instance * 28 + 20]) - 1].Description;

    private sealed class Entry(int index, GraphicsMaterialDescription description) : IGraphicsMaterial
    {
        internal bool Disposed { get; private set; }
        public int Index => index;
        public GraphicsMaterialDescription Description { get; private set; } = description;
        public void Update(GraphicsMaterialDescription description) => Description = description;
        public void Dispose() { Assert.False(Disposed); Disposed = true; }
    }
}
