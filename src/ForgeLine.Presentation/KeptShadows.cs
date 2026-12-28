using System.Numerics;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Which casters of a shadow view a call draws.</summary>
public enum ShadowPart
{
    All,
    /// <summary>What keeps its place and its look, for the map that later frames use again.</summary>
    Still,
    /// <summary>Everything that the kept map does not show.</summary>
    Moving
}

/// <summary>What a frame does with the kept shadows. One bit stands for each view.</summary>
/// <param name="Kept">The views that begin with a copy of the kept map.</param>
/// <param name="Renewed">Those of them whose kept part is drawn anew in this frame.</param>
public readonly record struct KeptShadowPlan(uint Kept, uint Renewed)
{
    public bool Keeps(int view) => (Kept >> view & 1) != 0;
    public bool Renews(int view) => (Renewed >> view & 1) != 0;
}

/// <summary>
/// Decides which shadow views can use the still part of an earlier frame. The nearest view is always drawn in full: it
/// follows every step of the camera, and the wind is visible there.
/// </summary>
public sealed class KeptShadows
{
    /// <summary>Share of its radius that the camera may move before a view is drawn anew. Detail levels depend on the distance.</summary>
    private const float CameraShare = .25f, ZoomShare = .1f;

    private struct View
    {
        internal bool Valid;
        internal Matrix4x4 ViewProjection;
        internal Vector3 Camera;
        internal float Distance, SceneryShare;
        internal object? Decorations;
    }

    private readonly View[] _views = new View[GraphicsShadowCascades.MaximumCount];
    private int _generation;

    /// <summary>For tests and measurements: false draws all shadows in every frame.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>How often a view was drawn anew, and how often one was used again.</summary>
    public long Renewals { get; private set; }
    public long Reuses { get; private set; }

    /// <summary>Call after everything is prepared and before the first shadow of the frame.</summary>
    public KeptShadowPlan Plan(IGraphicsCommandContext context, in GraphicsShadowCascades cascades, RtsCamera camera, TerrainRenderer terrain, SimpleInstanceRenderer instances)
    {
        ArgumentNullException.ThrowIfNull(context); ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(terrain); ArgumentNullException.ThrowIfNull(instances);
        KeptShadowPlan plan = default;
        if (!Enabled || !context.CanKeepShadows || !instances.KeepsShadows || !(cascades.Strength > 0)) Forget();
        else
        {
            if (_generation != context.KeptShadowGeneration) Forget();
            // The first renewal creates the map.
            _generation = Math.Max(1, context.KeptShadowGeneration);
            if (instances.KeptShadowsLost) Forget();
            uint kept = 0, renewed = 0;
            for (int i = 1; i < cascades.Count; i++)
            {
                GraphicsDirectionalShadowFrame frame = cascades[i];
                ref View view = ref _views[i];
                kept |= 1u << i;
                bool right = view.Valid && view.ViewProjection == frame.ViewProjection && view.SceneryShare == instances.ShadowSceneryShare &&
                    ReferenceEquals(view.Decorations, instances.ShadowDecorations) && !instances.DisturbsShadow(frame) && terrain.KeepsShadow(frame);
                // Only the detail is no longer what it should be. That can wait until no other view is drawn.
                bool detailed = Vector3.Distance(view.Camera, camera.Position) <= frame.Radius * CameraShare && MathF.Abs(view.Distance - camera.Distance) <= view.Distance * ZoomShare;
                if (right && (detailed || renewed != 0))
                {
                    Reuses++;
                    continue;
                }
                renewed |= 1u << i;
                Renewals++;
                view = new()
                {
                    Valid = true, ViewProjection = frame.ViewProjection, Camera = camera.Position, Distance = camera.Distance,
                    SceneryShare = instances.ShadowSceneryShare, Decorations = instances.ShadowDecorations
                };
            }
            plan = new(kept, renewed);
        }
        instances.PlanShadows(plan);
        return plan;
    }

    /// <summary>The next frame draws everything anew.</summary>
    public void Forget() => Array.Clear(_views);
}
