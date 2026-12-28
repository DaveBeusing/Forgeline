using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>Turns the lasting ground marks in view into entries of the particle stream.</summary>
internal sealed class GroundMarkSubmission(int capacity, float maximumScreenCoverage, ParticleGround? ground)
{
    /// <summary>Shader kinds that follow the particle kinds.</summary>
    internal const float CraterVisual = 9, ScorchVisual = 10;
    /// <summary>The quad is larger than the mark, so that uneven ground does not cut its edge.</summary>
    internal const float QuadMargin = 1.3f;
    private static readonly Vector3 DefaultSoil = new(.07f, .055f, .04f);
    private readonly GraphicsParticle[] _marks = new GraphicsParticle[capacity];
    private readonly List<Entry> _entries = [];
    private GroundMarkSnapshot? _source;
    private int _count;

    internal ReadOnlySpan<GraphicsParticle> Marks => _marks.AsSpan(0, _count);

    internal void Prepare(GroundMarkSnapshot? source, RtsCamera camera, int width, int height)
    {
        _count = 0;
        if (capacity == 0 || source is null || source.Count == 0) { _entries.Clear(); _source = source; return; }
        if (!ReferenceEquals(source, _source)) { Update(source); _source = source; }
        CameraMatrices matrices = camera.GetMatrices(width, height);
        ViewFrustum frustum = ViewFrustum.FromViewProjection(matrices.ViewProjection);
        Vector3 center = camera.Target;
        for (int i = 0; i < _entries.Count; i++)
        {
            Entry entry = _entries[i];
            entry.Visible = frustum.Intersects(entry.Bounds);
            entry.Distance = Vector3.DistanceSquared((entry.Bounds.Minimum + entry.Bounds.Maximum) * .5f, center);
        }
        // Chunks near the middle of the picture come first if a limit is reached.
        _entries.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        float coverage = 0;
        foreach (Entry entry in _entries)
        {
            if (!entry.Visible) continue;
            foreach (ref readonly GraphicsParticle mark in entry.Marks.AsSpan())
            {
                Vector3 seen = Vector3.Transform(new Vector3(mark.OriginAge.X, mark.OriginAge.Y, mark.OriginAge.Z), matrices.View);
                float depth = -seen.Z, radius = mark.Shape.X * QuadMargin;
                if (depth < camera.NearPlane) continue;
                float pixels = height * matrices.Projection.M22 / depth * .5f * radius;
                float x = seen.X * matrices.Projection.M11 / depth * width * .5f, y = seen.Y * matrices.Projection.M22 / depth * height * .5f;
                if (pixels < .75f || MathF.Abs(x) > width * .5f + pixels || MathF.Abs(y) > height * .5f + pixels) continue;
                float area = 4 * pixels * pixels / (width * (float)height);
                if (_count == capacity || coverage + area > maximumScreenCoverage) return;
                coverage += area;
                _marks[_count++] = mark;
            }
        }
    }

    private void Update(GroundMarkSnapshot source)
    {
        Dictionary<GroundMarkChunk, Entry> known = _entries.ToDictionary(static x => x.Source);
        _entries.Clear();
        foreach (GroundMarkChunk chunk in source.Chunks)
        {
            Entry? entry = known.TryGetValue(chunk, out Entry? cached) ? cached : Create(chunk);
            if (entry is not null) _entries.Add(entry);
        }
    }

    private Entry? Create(GroundMarkChunk chunk)
    {
        // Water closes over a crater at once.
        GroundMark[] seen = [.. chunk.Marks.ToArray().Where(mark => ground?.IsWater(mark.Position) != true)];
        if (seen.Length == 0) return null;
        var marks = new GraphicsParticle[seen.Length];
        Vector3 minimum = new(float.MaxValue), maximum = new(float.MinValue);
        for (int i = 0; i < marks.Length; i++)
        {
            GroundMark mark = seen[i];
            Vector3 soil = ground is not null && ground.TrySample(mark.Position, out ParticleGroundSample sample) ? sample.Color * .42f : DefaultSoil;
            // The phase only varies the outline. It depends on the place, so it is the same in every frame.
            float phase = MathF.Abs(MathF.Sin(mark.Position.X * 12.9898f + mark.Position.Z * 78.233f)) * MathF.Tau;
            marks[i] = new(new(mark.Position, 0), new(mark.Normal, 1), new(soil, mark.Strength),
                new(mark.RadiusMeters, 0, mark.Kind == GroundMarkKind.Crater ? CraterVisual : ScorchVisual, phase));
            minimum = Vector3.Min(minimum, mark.Position - new Vector3(mark.RadiusMeters * QuadMargin));
            maximum = Vector3.Max(maximum, mark.Position + new Vector3(mark.RadiusMeters * QuadMargin));
        }
        return new(chunk, marks, new(minimum, maximum));
    }

    private sealed class Entry(GroundMarkChunk source, GraphicsParticle[] marks, AxisAlignedBounds bounds)
    {
        internal GroundMarkChunk Source { get; } = source;
        internal GraphicsParticle[] Marks { get; } = marks;
        internal AxisAlignedBounds Bounds { get; } = bounds;
        internal bool Visible;
        internal float Distance;
    }
}
