using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// A thin line where the map ends. The land goes on behind it, so the line only appears near the camera or a new order
/// that is close to the border.
/// </summary>
public sealed class MapBorderLine
{
    /// <summary>An order this close to the border shows the line.</summary>
    public const float OrderMeters = 60;
    /// <summary>The line of an order stays this long after the order marker is gone, and then fades.</summary>
    public const float HoldSeconds = 2, FadeSeconds = 1;
    private const float CameraNearMeters = 40, CameraFarMeters = 90, HalfLength = 120, StepMeters = 4, Lift = .45f;
    private static readonly Vector4 Color = new(.96f, .90f, .72f, .62f);

    private readonly TerrainWorld _ground;
    private readonly MapWater? _water;
    private readonly AxisAlignedBounds _bounds;
    private Vector3 _order;
    private float _remaining;

    public MapBorderLine(LandscapeBelt surroundings)
    {
        ArgumentNullException.ThrowIfNull(surroundings);
        _ground = surroundings.MapGround;
        _water = surroundings.Water;
        _bounds = _ground.WorldBounds;
    }

    public int LastLineCount { get; private set; }

    /// <summary>Adds the visible part of the line.</summary>
    public void Draw(DebugDraw draw, RtsCamera camera, in RtsCommandMarkerView order, TimeSpan elapsed)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(camera);
        LastLineCount = 0;
        _remaining = MathF.Max(0, _remaining - MathF.Max(0, (float)elapsed.TotalSeconds));
        if (order.Visible && Distance(order.Position) <= OrderMeters) (_order, _remaining) = (order.Position, HoldSeconds + FadeSeconds);
        float fromCamera = (1 - Smooth(CameraNearMeters, CameraFarMeters, Distance(camera.Target))) * (1 - Smooth(250, 400, camera.Distance));
        float fromOrder = Math.Clamp(_remaining / FadeSeconds, 0, 1);
        if (fromCamera <= 0 && fromOrder <= 0) return;

        Vector2 low = new(_bounds.Minimum.X, _bounds.Minimum.Z), high = new(_bounds.Maximum.X, _bounds.Maximum.Z);
        Edge(low, new(high.X, low.Y));
        Edge(new(high.X, low.Y), high);
        Edge(high, new(low.X, high.Y));
        Edge(new(low.X, high.Y), low);

        void Edge(Vector2 from, Vector2 to)
        {
            int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, to) / StepMeters));
            Vector2 step = (to - from) / steps;
            for (int i = 0; i < steps; i++)
            {
                Vector2 start = from + step * i;
                float strength = MathF.Max(fromCamera * Near(start, camera.Target), fromOrder * Near(start, _order));
                if (strength <= .02f) continue;
                draw.Line(Place(start), Place(start + step), Color with { W = Color.W * strength });
                LastLineCount++;
            }
        }
    }

    private static float Near(Vector2 point, Vector3 focus) => 1 - Smooth(HalfLength * .45f, HalfLength, Vector2.Distance(point, new(focus.X, focus.Z)));

    /// <summary>Way to the closest border, from either side.</summary>
    private float Distance(Vector3 point)
    {
        float x = MathF.Max(_bounds.Minimum.X - point.X, point.X - _bounds.Maximum.X), z = MathF.Max(_bounds.Minimum.Z - point.Z, point.Z - _bounds.Maximum.Z);
        return x <= 0 && z <= 0 ? -MathF.Max(x, z) : new Vector2(MathF.Max(x, 0), MathF.Max(z, 0)).Length();
    }

    private Vector3 Place(Vector2 point)
    {
        // The far border belongs to the next chunk, which does not exist.
        float x = Math.Clamp(point.X, _bounds.Minimum.X, _bounds.Maximum.X - .01f), z = Math.Clamp(point.Y, _bounds.Minimum.Z, _bounds.Maximum.Z - .01f);
        _ = _ground.TrySampleHeight(x, z, out float height);
        if (_water is not null && _water.Depth(x, z) > 0) height = _water.SurfaceHeight(x, z);
        return new(point.X, height + Lift, point.Y);
    }

    private static float Smooth(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
