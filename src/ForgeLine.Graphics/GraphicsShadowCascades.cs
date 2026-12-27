using System.Numerics;
using System.Runtime.CompilerServices;

namespace ForgeLine.Graphics;

/// <summary>
/// The shadow views of one frame, from near to far. All of them look along the same axis and share one depth range.
/// They differ only in the center and the size of the square they cover.
/// </summary>
public readonly struct GraphicsShadowCascades : IEquatable<GraphicsShadowCascades>
{
    public const int MaximumCount = 4;
    /// <summary>Share of a view, from its center outwards, that is never blended with the next view.</summary>
    public const float BlendStart = 0.88f;
    public const float BlendEnd = 0.97f;

    [InlineArray(MaximumCount)]
    private struct Views { private GraphicsDirectionalShadowFrame _first; }

    private readonly Views _views;

    public GraphicsShadowCascades(ReadOnlySpan<GraphicsDirectionalShadowFrame> views)
    {
        if (views.Length is < 1 or > MaximumCount) throw new ArgumentOutOfRangeException(nameof(views));
        Count = views.Length;
        for (int i = 0; i < views.Length; i++) _views[i] = views[i] with { Cascade = i };
    }

    public int Count { get; }
    public GraphicsDirectionalShadowFrame this[int cascade] => (uint)cascade < (uint)Count
        ? _views[cascade] : throw new ArgumentOutOfRangeException(nameof(cascade));
    public float Strength => _views[0].Strength;

    /// <summary>True if one of the views uses this matrix.</summary>
    public bool Shows(in Matrix4x4 viewProjection)
    {
        for (int i = 0; i < Count; i++) if (_views[i].ViewProjection == viewProjection) return true;
        return false;
    }

    public static implicit operator GraphicsShadowCascades(GraphicsDirectionalShadowFrame view) => new([view]);

    public void Validate()
    {
        if (Count == 0) throw new ArgumentException("A shadow pass needs at least one view.");
        for (int i = 0; i < Count; i++)
        {
            _views[i].Validate();
            if (_views[i].Strength != _views[0].Strength || _views[i].ContactStrength != _views[0].ContactStrength ||
                _views[i].DepthRange != _views[0].DepthRange || !SameAxes(i))
                throw new ArgumentException("Shadow views must share direction, depth range and strength.");
        }
    }

    /// <summary>Offset (x, y) and scale (z) that turn a position in the first view into one of this view.</summary>
    internal Vector3 FromFirst(int cascade)
    {
        Matrix4x4 first = _views[0].ViewProjection, view = this[cascade].ViewProjection;
        float scale = cascade == 0 ? 1 : _views[0].Radius / _views[cascade].Radius;
        return new(view.M41 - first.M41 * scale, view.M42 - first.M42 * scale, scale);
    }

    private bool SameAxes(int cascade)
    {
        if (cascade == 0) return true;
        Matrix4x4 a = _views[0].ViewProjection, b = _views[cascade].ViewProjection;
        float scale = _views[0].Radius / _views[cascade].Radius;
        // Shader positions are exact to a small part of a texel, so the views must be as well.
        return Close(a.M11 * scale, b.M11) && Close(a.M21 * scale, b.M21) && Close(a.M31 * scale, b.M31) &&
            Close(a.M12 * scale, b.M12) && Close(a.M22 * scale, b.M22) && Close(a.M32 * scale, b.M32) &&
            a.M13 == b.M13 && a.M23 == b.M23 && a.M33 == b.M33 && a.M43 == b.M43 &&
            a.M14 == b.M14 && a.M24 == b.M24 && a.M34 == b.M34 && a.M44 == b.M44;

        static bool Close(float expected, float actual) => MathF.Abs(expected - actual) <= 1e-6f * MathF.Max(1, MathF.Abs(actual));
    }

    public bool Equals(GraphicsShadowCascades other)
    {
        if (Count != other.Count) return false;
        for (int i = 0; i < Count; i++) if (_views[i] != other._views[i]) return false;
        return true;
    }
    public override bool Equals(object? obj) => obj is GraphicsShadowCascades other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Count, _views[0]);
    public static bool operator ==(GraphicsShadowCascades left, GraphicsShadowCascades right) => left.Equals(right);
    public static bool operator !=(GraphicsShadowCascades left, GraphicsShadowCascades right) => !left.Equals(right);
}
