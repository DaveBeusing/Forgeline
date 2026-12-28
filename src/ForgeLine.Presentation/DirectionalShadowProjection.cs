using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Places the shadow views on the ground the camera sees. Each view covers one part of that ground, from near to far.
/// Its size depends only on zoom and pitch and changes in steps, and its center moves in whole texels, so that edges
/// stay still while the camera moves or turns.
/// </summary>
public static class DirectionalShadowProjection
{
    private const float DefaultFieldOfView = 55 * MathF.PI / 180, DefaultAspectRatio = 16f / 9;
    /// <summary>With the horizon in view the ground has no end. Shadows stop at this multiple of the camera distance.</summary>
    private const float MaximumDepthShare = 5;
    private const float SizeStep = 1.1f, DepthStep = 8;
    // The outermost view ends in the open, the others are followed by the next one.
    private const float InnerMargin = 1.05f, OuterMargin = 1.12f;
    // A steady view moves in this many steps over its half side. Half a step has to fit into the margin.
    private const int SteadySteps = 8;
    private const float SteadyMargin = 1 / (1 - .5f / SteadySteps);
    // A mast or a tower outside of a view still throws its shadow into it.
    private const float TallestCaster = 120;

    public static GraphicsShadowCascades Create(RtsCamera camera, int width, int height, in SceneLightingSettings lighting,
        GraphicsDirectionalShadowSettings settings, bool steady = false)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return Create(camera.CaptureState(), lighting, settings, camera.Settings.VerticalFieldOfViewRadians, width / (float)height, steady);
    }

    /// <param name="steady">All views but the first cover a little more ground and move in large steps, so that they stay the same for many frames.</param>
    public static GraphicsShadowCascades Create(in RtsCameraState camera, in SceneLightingSettings lighting,
        GraphicsDirectionalShadowSettings settings, float fieldOfView = DefaultFieldOfView, float aspectRatio = DefaultAspectRatio, bool steady = false)
    {
        settings.Validate();
        lighting.Validate();
        if (!settings.Enabled) throw new ArgumentException("A disabled profile has no shadow projection.", nameof(settings));
        if (!float.IsFinite(camera.Target.X) || !float.IsFinite(camera.Target.Y) || !float.IsFinite(camera.Target.Z))
            throw new ArgumentException("Shadow camera target must be finite.", nameof(camera));
        if (!(fieldOfView > 0 && fieldOfView < MathF.PI)) throw new ArgumentOutOfRangeException(nameof(fieldOfView));
        if (!(aspectRatio > 0 && float.IsFinite(aspectRatio))) throw new ArgumentOutOfRangeException(nameof(aspectRatio));

        Vector3 direction = Vector3.Normalize(lighting.DirectionToLight);
        Vector3 up = MathF.Abs(direction.Y) > 0.98f ? Vector3.UnitZ : Vector3.UnitY;
        Matrix4x4 light = Matrix4x4.CreateLookAt(direction, Vector3.Zero, up);
        // Only the axes: a translation would add rounding errors far from the origin.
        light.Translation = Vector3.Zero;

        var ground = new VisibleGround(camera, fieldOfView, aspectRatio);
        int count = settings.CascadeCount;
        Span<(float Forward, float Radius)> circles = stackalloc (float, float)[GraphicsShadowCascades.MaximumCount];
        FitCircles(ground, circles[..count], settings.MaximumRadius, steady);

        float reach = circles[count - 1].Radius * 2.2f + MathF.Min(600, TallestCaster / MathF.Max(0.05f, direction.Y));
        if (steady) reach *= SteadyMargin;
        float depthStep = steady ? reach / SteadySteps : DepthStep;
        float depthCenter = MathF.Round(Vector3.Transform(camera.Target, light).Z / depthStep) * depthStep;
        float strength = RtsOverviewDetail.ShadowStrength(camera.Distance);
        Matrix4x4 inverse = Matrix4x4.Transpose(light);
        Span<GraphicsDirectionalShadowFrame> views = stackalloc GraphicsDirectionalShadowFrame[count];
        for (int i = 0; i < count; i++)
        {
            float radius = circles[i].Radius;
            Vector3 center = Vector3.Transform(camera.Target + ground.Forward * (circles[i].Forward - ground.TargetForward), light);
            float texel = 2 * radius / settings.Resolution;
            if (steady && i > 0) texel *= settings.Resolution / (2 * SteadySteps);
            center.X = MathF.Round(center.X / texel) * texel;
            center.Y = MathF.Round(center.Y / texel) * texel;
            views[i] = new(View(light, center, radius, depthCenter, reach), Vector3.Transform(center with { Z = depthCenter }, inverse),
                radius, reach * 2, Strength: strength);
        }
        return new(views);
    }

    internal const float CoverLimit = GraphicsShadowCascades.BlendStart - 0.02f; // Room for the filter around the edge.
    internal static bool IsParallel(in Matrix4x4 view) => view.M14 == 0 && view.M24 == 0 && view.M34 == 0 && view.M44 == 1;

    /// <summary>
    /// True if a view shows the whole object in the part that is never blended with the next view. Everything the object
    /// shades then lies in that part as well, so no later view has to draw it.
    /// </summary>
    internal static bool Covers(in Matrix4x4 view, in AxisAlignedBounds bounds)
    {
        if (!IsParallel(view)) return false;
        Vector3 center = (bounds.Minimum + bounds.Maximum) * 0.5f, extent = (bounds.Maximum - bounds.Minimum) * 0.5f;
        return MathF.Abs(center.X * view.M11 + center.Y * view.M21 + center.Z * view.M31 + view.M41) +
                extent.X * MathF.Abs(view.M11) + extent.Y * MathF.Abs(view.M21) + extent.Z * MathF.Abs(view.M31) <= CoverLimit &&
            MathF.Abs(center.X * view.M12 + center.Y * view.M22 + center.Z * view.M32 + view.M42) +
                extent.X * MathF.Abs(view.M12) + extent.Y * MathF.Abs(view.M22) + extent.Z * MathF.Abs(view.M32) <= CoverLimit;
    }

    /// <summary>
    /// True if the shadow of these bounds can fall into the picture. The square of a view reaches beyond the visible
    /// ground at its corners, and nothing there has to be loaded or drawn.
    /// </summary>
    internal static bool ShadowReaches(in ViewFrustum camera, in Matrix4x4 view, AxisAlignedBounds bounds, float lowestGround)
    {
        // Depth grows along the light, so its gradient is the direction in which the shadow falls.
        Vector3 fall = Vector3.Normalize(new(view.M13, view.M23, view.M33));
        if (!(fall.Y < -0.02f)) return true;
        float drop = MathF.Max(0, bounds.Maximum.Y - lowestGround);
        Vector3 shift = fall * (drop / -fall.Y);
        return camera.Intersects(new(Vector3.Min(bounds.Minimum, bounds.Minimum + shift with { Y = 0 }) with { Y = MathF.Min(bounds.Minimum.Y, lowestGround) },
            Vector3.Max(bounds.Maximum, bounds.Maximum + shift with { Y = 0 })));
    }

    private static Matrix4x4 View(in Matrix4x4 light, Vector3 center, float radius, float depthCenter, float reach)
    {
        // The light looks along its negative Z axis. Depth runs from 0 next to the light to 1.
        float scale = 1 / radius, depth = -1 / (2 * reach);
        return new(
            light.M11 * scale, light.M12 * scale, light.M13 * depth, 0,
            light.M21 * scale, light.M22 * scale, light.M23 * depth, 0,
            light.M31 * scale, light.M32 * scale, light.M33 * depth, 0,
            -center.X * scale, -center.Y * scale, -(depthCenter + reach) * depth, 1);
    }

    private static void FitCircles(in VisibleGround ground, Span<(float Forward, float Radius)> circles, float maximumRadius, bool steady)
    {
        float near = ground.NearDepth, ratio = MathF.Pow(ground.FarDepth / near, 1f / circles.Length);
        for (int i = 0; i < circles.Length; i++)
        {
            (float forward, float radius) = ground.Circle(near, near * ratio);
            radius *= i == circles.Length - 1 ? OuterMargin : InnerMargin;
            if (steady && i > 0) radius *= SteadyMargin;
            // Steps in size keep the texel grid while the camera zooms a little.
            radius = MathF.Pow(SizeStep, MathF.Ceiling(MathF.Log(radius) / MathF.Log(SizeStep) - 0.001f));
            // A view that would get too coarse stays around the camera target instead.
            circles[i] = radius <= maximumRadius ? (forward, radius) : (ground.TargetForward, maximumRadius);
            near *= ratio;
        }
    }

    /// <summary>The ground in the picture, taken as flat at the height of the camera target.</summary>
    private readonly struct VisibleGround
    {
        private readonly float _sine, _cosine, _height, _halfWidth;

        internal VisibleGround(in RtsCameraState camera, float fieldOfView, float aspectRatio)
        {
            float pitch = Math.Clamp(-camera.PitchRadians, 0.05f, MathF.PI / 2 - 0.01f), half = MathF.Tan(fieldOfView / 2);
            float distance = MathF.Max(1, camera.Distance);
            (_sine, _cosine) = MathF.SinCos(pitch);
            _height = distance * _sine;
            _halfWidth = half * aspectRatio;
            Forward = RtsCamera.GetGroundForward(camera.YawRadians);
            TargetForward = distance * _cosine;
            // Distance along the view axis at which the lower and the upper edge of the picture meet the ground.
            NearDepth = _height / (_sine + half * _cosine);
            float upper = _sine - half * _cosine;
            FarDepth = upper > 0 ? MathF.Min(_height / upper, distance * MaximumDepthShare) : distance * MaximumDepthShare;
        }

        internal Vector3 Forward { get; }
        /// <summary>Distance on the ground from the point below the camera to its target.</summary>
        internal float TargetForward { get; }
        internal float NearDepth { get; }
        internal float FarDepth { get; }

        /// <summary>Smallest circle around the ground between two depths, given by its distance in front of the camera.</summary>
        internal (float Forward, float Radius) Circle(float near, float far)
        {
            (float nearForward, float nearSide) = Edge(near);
            (float farForward, float farSide) = Edge(far);
            float length = MathF.Max(0.001f, farForward - nearForward);
            float center = Math.Clamp((farForward + nearForward) / 2 + (farSide * farSide - nearSide * nearSide) / (2 * length), nearForward, farForward);
            return (center, MathF.Sqrt(MathF.Max(Square(center - nearForward) + nearSide * nearSide, Square(farForward - center) + farSide * farSide)));

            static float Square(float value) => value * value;
        }

        // At depth z the ground lies v above the view axis, with height - z * sine + v * cosine = 0.
        private (float Forward, float Side) Edge(float depth) =>
            (depth * _cosine + (depth * _sine - _height) / _cosine * _sine, depth * _halfWidth);
    }
}
