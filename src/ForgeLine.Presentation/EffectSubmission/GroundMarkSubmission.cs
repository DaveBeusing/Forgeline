using System.Numerics;
using ForgeLine.Game;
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
    /// <summary>Thrown earth reaches this far, in shares of the radius of the crater.</summary>
    internal const float ThrownShare = 1.5f;
    // Groundwater stands this far above the surface of the nearest water.
    private const float WetMeters = 1.2f;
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
        // Water closes over a crater at once. What lies around is drawn as objects.
        GroundMark[] seen = [.. chunk.Marks.ToArray().Where(mark => mark.Kind != GroundMarkKind.Litter && ground?.IsWater(mark.Position) != true)];
        if (seen.Length == 0) return null;
        var marks = new GraphicsParticle[seen.Length];
        Vector3 minimum = new(float.MaxValue), maximum = new(float.MinValue);
        for (int i = 0; i < marks.Length; i++)
        {
            GroundMark mark = seen[i];
            Vector3 soil = ground is not null && ground.TrySample(mark.Position, out ParticleGroundSample sample) ? sample.Color * .42f : DefaultSoil;
            float wet = mark.Kind == GroundMarkKind.Crater && ground is not null ? ground.Wetness(mark.Position, WetMeters) : 0;
            marks[i] = Draw(mark, soil, wet);
            float reach = marks[i].Shape.X * QuadMargin;
            minimum = Vector3.Min(minimum, mark.Position - new Vector3(reach));
            maximum = Vector3.Max(maximum, mark.Position + new Vector3(reach));
        }
        return new(chunk, marks, new(minimum, maximum));
    }

    internal static GraphicsParticle Draw(in GroundMark mark, Vector3 soil, float wet)
    {
        // The phase turns the shape. It depends on the place, so it is the same in every frame.
        float phase = MathF.Abs(MathF.Sin(mark.Position.X * 12.9898f + mark.Position.Z * 78.233f)) * MathF.Tau, size = mark.RadiusMeters, look = 0;
        if (mark.Kind == GroundMarkKind.Burnt) look = 1;
        if (mark.Kind == GroundMarkKind.Crater)
        {
            float apart = mark.Twin.Length();
            size = size * ThrownShare + apart;
            look = CraterLook(mark.Variant, wet, apart / size);
            // The two bowls of a double crater lie along the first axis of the mark.
            if (mark.IsDouble) phase = Along(mark.Normal, mark.Twin);
        }
        return new(new(mark.Position, 0), new(mark.Normal, 1), new(soil, mark.Strength),
            new(size, look, mark.Kind == GroundMarkKind.Crater ? CraterVisual : ScorchVisual, phase));
    }

    /// <summary>Shape, water and the distance of two bowls in one whole number, as Particle.ps.hlsl reads it.</summary>
    internal static float CraterLook(int variant, float wet, float apart) =>
        variant + 8 * (int)MathF.Round(Math.Clamp(wet, 0, 1) * 7) + 64 * (int)MathF.Round(Math.Clamp(apart, 0, .5f) * 32);

    // The axes that Particle.vs.hlsl gives a mark.
    private static float Along(Vector3 normal, Vector2 way)
    {
        Vector3 right = Vector3.Normalize(Vector3.Cross(normal, Vector3.UnitZ)), up = Vector3.Cross(right, normal), flat = new(way.X, 0, way.Y);
        float angle = MathF.Atan2(Vector3.Dot(flat, up), Vector3.Dot(flat, right));
        return angle < 0 ? angle + MathF.Tau : angle;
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
