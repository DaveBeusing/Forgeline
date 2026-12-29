using System.Numerics;

namespace ForgeLine.Graphics;

/// <summary>The color mood of a scene, applied after tone mapping. The default changes nothing.</summary>
public readonly record struct GraphicsColorLook
{
    public GraphicsColorLook() { }
    /// <summary>Exponent below middle grey, so that dark places never clip to black. Brighter places get a third of it.</summary>
    public float Contrast { get; init; } = 1;
    public float Saturation { get; init; } = 1;
    /// <summary>Factors for dark and for bright places. Everything between is blended.</summary>
    public Vector3 ShadowTint { get; init; } = Vector3.One;
    public Vector3 HighlightTint { get; init; } = Vector3.One;
    /// <summary>How far the exposure may follow the brightness of the scene.</summary>
    public GraphicsExposureRange Exposure { get; init; }
    public static GraphicsColorLook Neutral => new();

    public void Validate()
    {
        Exposure.Validate();
        Require(Contrast, .8f, 2.5f, nameof(Contrast));
        Require(Saturation, .5f, 1.3f, nameof(Saturation));
        foreach (float value in (ReadOnlySpan<float>)[ShadowTint.X, ShadowTint.Y, ShadowTint.Z]) Require(value, .7f, 1.3f, nameof(ShadowTint));
        foreach (float value in (ReadOnlySpan<float>)[HighlightTint.X, HighlightTint.Y, HighlightTint.Z]) Require(value, .7f, 1.3f, nameof(HighlightTint));
    }

    private static void Require(float value, float minimum, float maximum, string name)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum) throw new ArgumentOutOfRangeException(name);
    }
}
