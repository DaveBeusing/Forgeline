using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.WorldSelection;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// What KeptShadows has to know about the objects.
public sealed partial class SimpleInstanceRenderer
{
    private bool _keepsShadows, _cardSelectedBefore;
    private KeptShadowPlan _shadowPlan;
    // The views that the last selection has sorted for the kept map.
    private uint _keptBefore;

    internal bool KeepsShadows => _keepsShadows;
    /// <summary>Changes while the zoom fades scenery out.</summary>
    internal float ShadowSceneryShare => _selectionFrame.SceneryShare + 2 * (_decorations?.SceneryShare ?? 1) + (NearPlantShadows ? 4 : 0);
    /// <summary>Another object means other trees or houses of the map.</summary>
    internal object? ShadowDecorations => _decorations?.Content;

    /// <summary>True if the graphics card no longer knows which objects the kept shadows show.</summary>
    internal bool KeptShadowsLost => _cardSelects != _cardSelectedBefore || _cardSelects && _selector?.Fits(_tables.ObjectCapacity) != true ||
        _cardObjects?.DisturbedEverywhere == true || ShadowShapesChanged;

    /// <summary>True if something in this view has gone or changed since the last frame.</summary>
    internal bool DisturbsShadow(in GraphicsDirectionalShadowFrame frame)
    {
        if (_cardObjects is null || _cardObjects.Disturbances.Count == 0) return false;
        ViewFrustum view = ViewFrustum.FromViewProjection(frame.ViewProjection);
        foreach ((Vector3 center, float radius) in _cardObjects.Disturbances)
            if (view.Intersects(new AxisAlignedBounds(center - new Vector3(radius), center + new Vector3(radius)))) return true;
        return false;
    }

    internal void PlanShadows(in KeptShadowPlan plan)
    {
        _shadowPlan = plan;
        _cardSelectedBefore = _cardSelects;
        _cardObjects?.ForgetDisturbances();
        ForgetShadowShapes();
        _decorations?.PlanShadows(plan);
    }
}
