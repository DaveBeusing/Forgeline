using System.Diagnostics;
using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.World;

namespace ForgeLine.Presentation.SurfaceMarks;

public readonly record struct SurfaceMarkDiagnostics(int Marks, int Tracks, int Textures, int Sharp, long Painted, long TextureBytes);

/// <summary>
/// Craters, burnt ground and tracks. Every square of the map in view has one texture with all of its marks, so their number
/// costs no time. Close to the camera the marks themselves are drawn on top, sharp and with their shape.
/// </summary>
internal sealed class SurfaceMarkRenderer : IDisposable
{
    private const float SquareMeters = GroundMarkField.ChunkSizeMeters;
    /// <summary>From here on a texel of the ground covers less than so many pixels, which is sharp enough.</summary>
    private const float PixelsPerTexel = 2.2f, SoilShare = .5f, SoilShareUnderSnow = .8f, TrackShareInSnow = .5f, WetMeters = 1.2f;
    // A place under fire changes all the time. Close to the camera the new marks are visible anyway.
    private const double SecondsBetweenPaintings = .5;
    private const int PaintersAtOnce = 2;

    private sealed class Square
    {
        internal GroundMarkChunk? Marks;
        internal GroundTrackChunk? Tracks;
        internal GraphicsSurfaceMark[] Drawn = [];
        /// <summary>Marks reach into these neighbors, one bit for each of the nine places around.</summary>
        internal int Reaches;
        internal float Low, High;
        /// <summary>Changes with everything that is painted into the texture of this square.</summary>
        internal int Version;
        internal IGraphicsTexture? Texture;
        internal int PaintedVersion = -1;
        internal double PaintedAt = double.NegativeInfinity;
        internal Task<GraphicsTextureData>? Painting;
        internal int PaintingVersion;
        internal float Distance;
        internal bool Visible;
        internal long Seen;
        internal bool HasContent;
    }

    private readonly IGraphicsDevice _graphics;
    private readonly GraphicsLocalLightSettings _settings;
    private readonly TerrainWorld _terrain;
    private readonly TerrainPresentationProfile _profile;
    private readonly SceneLightingSettings _lighting;
    private readonly ParticleGround _ground;
    private readonly Dictionary<(int X, int Z), Square> _squares = [];
    private readonly List<(int X, int Z)> _order = [];
    private float[] _distances = [];
    // Holes in the decks of buildings. No texture of the ground can show them.
    private GraphicsSurfaceMark[] _decks = [];
    private PresentationSnapshot? _snapshot;
    private GroundMarkSnapshot? _source;
    private long _views, _painted;
    private int _textures, _sharp;

    internal SurfaceMarkRenderer(IGraphicsDevice graphics, TerrainWorld terrain, TerrainPresentationProfile profile, SceneLightingSettings lighting)
    {
        (_graphics, _terrain, _profile, _lighting) = (graphics, terrain, profile, lighting);
        _settings = graphics.LocalLights;
        _ground = new(terrain, profile, lighting);
    }

    internal SurfaceMarkDiagnostics Diagnostics => new(_source?.Count ?? 0, _source?.Tracks.Sum(static chunk => chunk.Tracks.Length) ?? 0, _textures, _sharp, _painted, _textures * TextureBytes);

    /// <summary>One byte for each texel, and a third more for the smaller versions.</summary>
    internal const long TextureBytes = GroundMarkPainter.Texels * GroundMarkPainter.Texels * 4 / 3;

    internal void Observe(PresentationSnapshot snapshot)
    {
        if (ReferenceEquals(snapshot, _snapshot)) return;
        if (_snapshot is not null && _snapshot.SessionId != snapshot.SessionId) Clear();
        _snapshot = snapshot;
        if (ReferenceEquals(_source, snapshot.GroundMarks)) return;
        _source = snapshot.GroundMarks;
        _decks = [.. _source.Chunks.Where(static chunk => chunk.X == GroundMarkChunk.OnBuildings).SelectMany(chunk => chunk.Marks.ToArray()).Select(DescribeDeck)];
        foreach (GroundMarkChunk chunk in _source.Chunks)
        {
            if (chunk.X == GroundMarkChunk.OnBuildings) continue;
            Square square = SquareAt((chunk.X, chunk.Z));
            if (ReferenceEquals(square.Marks, chunk)) continue;
            square.Marks = chunk;
            Describe(square);
            Touch((chunk.X, chunk.Z), square.Reaches);
        }
        foreach (GroundTrackChunk chunk in _source.Tracks)
        {
            Square square = SquareAt((chunk.X, chunk.Z));
            if (ReferenceEquals(square.Tracks, chunk)) continue;
            // Only new pieces at the end can reach into a neighbor that does not know of them yet.
            int known = square.Tracks?.Tracks.Length ?? 0, reaches = 1 << 4;
            foreach (ref readonly GroundTrack track in chunk.Tracks[Math.Min(Math.Max(known - 64, 0), chunk.Tracks.Length)..])
                reaches |= Reach(Vector2.Min(track.From, track.From + track.Along) - new Vector2(track.ApartMeters + 1), Vector2.Max(track.From, track.From + track.Along) + new Vector2(track.ApartMeters + 1));
            square.Tracks = chunk;
            Touch((chunk.X, chunk.Z), reaches);
        }
    }

    private Square SquareAt((int, int) key)
    {
        if (_squares.TryGetValue(key, out Square? square)) return square;
        _squares.Add(key, square = new());
        _order.Add(key);
        return square;
    }

    private void Touch((int X, int Z) key, int reaches)
    {
        for (int i = 0; i < 9; i++)
        {
            if ((reaches >> i & 1) == 0) continue;
            Square square = SquareAt((key.X + i % 3 - 1, key.Z + i / 3 - 1));
            square.Version++;
            square.HasContent = true;
        }
    }

    private static int Reach(Vector2 low, Vector2 high)
    {
        int reaches = 0;
        for (int z = low.Y < 0 ? 0 : 1; z <= (high.Y > SquareMeters ? 2 : 1); z++)
        for (int x = low.X < 0 ? 0 : 1; x <= (high.X > SquareMeters ? 2 : 1); x++) reaches |= 1 << z * 3 + x;
        return reaches;
    }

    private static GraphicsSurfaceMark DescribeDeck(GroundMark mark)
    {
        GraphicsParticle look = GroundMarkSubmission.Draw(mark, default, 0);
        return new(mark.Position, look.Shape.X * 1.05f, mark.Normal, look.Shape.X, look.Shape.Y, look.Shape.W, mark.Strength, 2);
    }

    private void Describe(Square square)
    {
        var drawn = new List<GraphicsSurfaceMark>(square.Marks!.Marks.Length);
        Vector2 corner = new Vector2(square.Marks.X, square.Marks.Z) * SquareMeters;
        // Neighbors that a mark has left need a new picture too.
        square.Reaches |= 1 << 4;
        (square.Low, square.High) = (float.MaxValue, float.MinValue);
        foreach (ref readonly GroundMark mark in square.Marks.Marks)
        {
            // Water closes over a crater at once. What lies around is drawn as objects.
            if (mark.Kind == GroundMarkKind.Litter || _ground.IsWater(mark.Position)) continue;
            GraphicsParticle look = GroundMarkSubmission.Draw(mark, default, mark.Kind == GroundMarkKind.Crater ? _ground.Wetness(mark.Position, WetMeters) : 0);
            float size = look.Shape.X;
            drawn.Add(new(mark.Position, size * 1.05f, mark.Normal, size, look.Shape.Y, look.Shape.W, mark.Strength, mark.Kind == GroundMarkKind.Crater ? 0 : 1));
            Vector2 at = new Vector2(mark.Position.X, mark.Position.Z) - corner;
            square.Reaches |= Reach(at - new Vector2(size), at + new Vector2(size));
            square.Low = MathF.Min(square.Low, mark.Position.Y - size); square.High = MathF.Max(square.High, mark.Position.Y + size);
        }
        square.Drawn = [.. drawn];
    }

    /// <summary>Paints what the picture needs and is missing, beside the frame. Call it before the frame is recorded.</summary>
    /// <param name="all">Everything in view is ready when this returns, for pictures that have to be complete.</param>
    internal void Prepare(RtsCamera camera, int width, int height, bool all = false)
    {
        if (_squares.Count == 0 || _settings.MarkTextures == 0) return;
        _views++;
        ViewFrustum frustum = ViewFrustum.FromViewProjection(camera.GetMatrices(width, height).ViewProjection);
        Vector2 middle = new(camera.Target.X, camera.Target.Z);
        (float lowest, float highest) = (_terrain.WorldBounds.Minimum.Y - 1, _terrain.WorldBounds.Maximum.Y + 1);
        foreach ((int X, int Z) key in _order)
        {
            Square square = _squares[key];
            Vector2 corner = new Vector2(key.X, key.Z) * SquareMeters;
            square.Visible = square.HasContent && frustum.Intersects(new(new(corner.X, lowest, corner.Y), new(corner.X + SquareMeters, highest, corner.Y + SquareMeters)));
            square.Distance = Vector2.Distance(Vector2.Clamp(middle, corner, corner + new Vector2(SquareMeters)), middle);
            if (square.Visible) square.Seen = _views;
        }
        if (all) { PaintAll(); return; }
        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        int painters = 0;
        bool handedOver = false;
        foreach ((int X, int Z) key in _order)
        {
            Square square = _squares[key];
            if (square.Painting is not { } painting) continue;
            // A texture takes some time to hand over, so every frame gets only one.
            if (!painting.IsCompleted || handedOver) { painters++; continue; }
            square.Painting = null;
            HandOver(square, painting.GetAwaiter().GetResult(), square.PaintingVersion);
            square.PaintedAt = now;
            handedOver = true;
        }
        while (painters < PaintersAtOnce && Next(now) is { } next)
        {
            Square square = _squares[next];
            GroundMarkPainter painter = CreatePainter(next, out Action<GroundMarkPainter> paint);
            square.PaintingVersion = square.Version;
            square.Painting = Task.Run(() => { paint(painter); return painter.Finish(); });
            painters++;
        }
    }

    // Empty places come first, then the nearest one that has changed.
    private (int, int)? Next(double now)
    {
        (int, int)? best = null;
        // Without room for another texture, what is further away has to do without.
        float rank = float.MaxValue, room = Room();
        foreach ((int X, int Z) key in _order)
        {
            Square square = _squares[key];
            if (!square.Visible || square.Painting is not null || square.PaintedVersion == square.Version ||
                square.Texture is not null && now - square.PaintedAt < SecondsBetweenPaintings) continue;
            if (square.Texture is null && square.Distance >= room) continue;
            float value = square.Distance + (square.Texture is null ? 0 : 100_000);
            if (value < rank) (best, rank) = (key, value);
        }
        return best;
    }

    // A new texture takes the place of one that nobody sees, or of one that is further away.
    private float Room()
    {
        if (_textures < _settings.MarkTextures) return float.MaxValue;
        float furthest = 0;
        foreach (Square square in _squares.Values)
            if (square.Texture is not null) furthest = square.Visible ? MathF.Max(furthest, square.Distance - 1) : float.MaxValue;
        return furthest;
    }

    private void PaintAll()
    {
        (int X, int Z)[] missing = [.. _order.Where(key => _squares[key] is { Visible: true } square && square.PaintedVersion != square.Version)
            .OrderBy(key => _squares[key].Distance).Take(_settings.MarkTextures)];
        var pictures = new GraphicsTextureData[missing.Length];
        Parallel.For(0, missing.Length, new() { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount)) }, i =>
        {
            GroundMarkPainter painter = CreatePainter(missing[i], out Action<GroundMarkPainter> paint);
            paint(painter);
            pictures[i] = painter.Finish();
        });
        for (int i = 0; i < missing.Length; i++) HandOver(_squares[missing[i]], pictures[i], _squares[missing[i]].Version);
    }

    private void HandOver(Square square, GraphicsTextureData picture, int version)
    {
        if (square.Texture is null)
        {
            if (_textures >= _settings.MarkTextures)
            {
                Square last = _squares.Values.Where(static other => other.Texture is not null).OrderBy(static other => other.Seen).ThenByDescending(static other => other.Distance).First();
                last.Texture!.Dispose();
                (last.Texture, last.PaintedVersion) = (null, -1);
                _textures--;
            }
            _textures++;
        }
        IGraphicsTexture texture = _graphics.CreateTexture(picture);
        square.Texture?.Dispose();
        square.Texture = texture;
        square.PaintedVersion = version;
        _painted++;
    }

    // Collects what lies in and around the square now. The result does not change any more, so another thread can paint it.
    private GroundMarkPainter CreatePainter((int X, int Z) key, out Action<GroundMarkPainter> paint)
    {
        var marks = new List<GraphicsSurfaceMark[]>();
        var tracks = new List<GroundTrackChunk>();
        for (int i = 0; i < 9; i++)
        {
            if (!_squares.TryGetValue((key.X + i % 3 - 1, key.Z + i / 3 - 1), out Square? square)) continue;
            // The bit of this square, seen from its neighbor.
            if (square.Drawn.Length > 0 && (square.Reaches >> 8 - i & 1) != 0) marks.Add(square.Drawn);
            if (square.Tracks is { } driven) tracks.Add(driven);
        }
        paint = painter =>
        {
            foreach (GraphicsSurfaceMark[] drawn in marks)
                foreach (ref readonly GraphicsSurfaceMark mark in drawn.AsSpan()) painter.Paint(mark);
            foreach (GroundTrackChunk chunk in tracks)
            {
                Vector2 corner = new Vector2(chunk.X, chunk.Z) * SquareMeters;
                for (int i = 0; i < chunk.Tracks.Length; i++)
                {
                    ref readonly GroundTrack track = ref chunk.Tracks[i];
                    float fade = chunk.Fade(i) * Softness(corner + track.From + track.Along / 2);
                    painter.Paint(track, corner, fade, UnitPresentationCatalog.TryGet(track.UnitId, out UnitPresentationDefinition? unit) && unit.IsTracked);
                }
            }
        };
        return new(key.X, key.Z, _lighting.DirectionToLight);
    }

    // Stone, gravel and paved ground hardly show a track. The river takes none at all.
    private float Softness(Vector2 place)
    {
        if (!_terrain.TrySampleHeight(place.X, place.Y, out float height) || _ground.IsWater(new(place.X, height, place.Y))) return 0;
        Span<float> weights = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
        _profile.CalculateMaterialWeights(new(place.X, height, place.Y), Vector3.UnitY, weights);
        // Snow has its own, deeper tracks. What stays when it has covered them is fainter.
        return (_profile.Biome.Traces ? TrackShareInSnow : 1) * Math.Clamp(.3f + .7f * (weights[(int)TerrainMaterialSlot.GrassGround] + weights[(int)TerrainMaterialSlot.Dirt] + weights[(int)TerrainMaterialSlot.Mud]), 0, 1);
    }

    /// <summary>Hands the textures and the marks near the camera to the frame.</summary>
    internal void Fill(GraphicsSurfaceMarks frame, RtsCamera camera, int width, int height)
    {
        frame.Clear();
        _sharp = 0;
        if (_squares.Count == 0 && _decks.Length == 0) return;
        frame.SoilShare = _lighting.Snow > 0 ? SoilShareUnderSnow : SoilShare;
        frame.BeginGround((int)MathF.Floor(camera.Target.X / SquareMeters) - GraphicsSurfaceMarks.GroundSide / 2,
            (int)MathF.Floor(camera.Target.Z / SquareMeters) - GraphicsSurfaceMarks.GroundSide / 2, SquareMeters);
        foreach ((int X, int Z) key in _order)
            if (_squares[key].Texture is { } texture) frame.SetGround(key.X, key.Z, texture);

        CameraMatrices matrices = camera.GetMatrices(width, height);
        ViewFrustum frustum = ViewFrustum.FromViewProjection(matrices.ViewProjection);
        float reach = SharpMeters(height, matrices.Projection.M22) * (_settings.Enabled ? 1 : .6f);
        // Repairs keep their number low, but a quarter of the marks is enough in any case.
        int limit = _settings.Marks;
        foreach (ref readonly GraphicsSurfaceMark mark in _decks.AsSpan())
            if (frame.Count < _settings.Marks / 4 && IsInPicture(frustum, mark)) { frame.Add(mark); limit--; }
        _sharp = frame.Count;
        frame.SharpMeters = Select(frustum, matrices, reach, limit, out int near);
        if (near == 0) return;
        foreach ((int X, int Z) key in _order)
        {
            Square square = _squares[key];
            if (!square.Visible) continue;
            foreach (ref readonly GraphicsSurfaceMark mark in square.Drawn.AsSpan())
                if (Away(mark, matrices) < frame.SharpMeters && IsInPicture(frustum, mark)) frame.Add(mark);
        }
        _sharp = frame.Count;
    }

    internal static float SharpMeters(int height, float zoom) => height * .5f * zoom * GroundMarkPainter.TexelMeters / PixelsPerTexel;

    // More marks than the frame can hold bring the border closer, so that none of them disappears at once.
    private float Select(in ViewFrustum frustum, in CameraMatrices matrices, float reach, int limit, out int count)
    {
        count = 0;
        foreach (Square square in _squares.Values)
        {
            if (square.Drawn.Length == 0) continue;
            GroundMarkChunk chunk = square.Marks!;
            Vector2 corner = new Vector2(chunk.X, chunk.Z) * SquareMeters - new Vector2(32);
            square.Visible = frustum.Intersects(new(new(corner.X, square.Low, corner.Y), new(corner.X + SquareMeters + 64, square.High, corner.Y + SquareMeters + 64)));
            if (!square.Visible) continue;
            foreach (ref readonly GraphicsSurfaceMark mark in square.Drawn.AsSpan())
            {
                float away = Away(mark, matrices);
                if (away >= reach || !IsInPicture(frustum, mark)) continue;
                if (count == _distances.Length) Array.Resize(ref _distances, Math.Max(256, count * 2));
                _distances[count++] = away;
            }
        }
        if (count <= limit) return reach;
        Array.Sort(_distances, 0, count);
        return _distances[limit];
    }

    // Distance along the view to the nearest part of the mark.
    private static float Away(in GraphicsSurfaceMark mark, in CameraMatrices matrices) => -Vector3.Transform(mark.Position, matrices.View).Z - mark.Reach;

    private static bool IsInPicture(in ViewFrustum frustum, in GraphicsSurfaceMark mark) =>
        frustum.Intersects(new(mark.Position - new Vector3(mark.Reach), mark.Position + new Vector3(mark.Reach)));

    private void Clear()
    {
        foreach (Square square in _squares.Values)
        {
            // A painter that still works only holds its own memory.
            square.Texture?.Dispose();
        }
        _squares.Clear(); _order.Clear();
        _source = null;
        _decks = [];
        _textures = 0;
    }

    public void Dispose() => Clear();
}
