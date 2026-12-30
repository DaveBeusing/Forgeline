using System.Numerics;

namespace ForgeLine.Presentation;

/// <summary>
/// Shared visual colors for the interactive frontend and battlefield HUD.
/// Colors are expressed in the renderer's existing normalized RGBA space.
/// Gameplay states also retain their geometric focus and warning markers.
/// Values follow docs/MilitaryInterface.md: grey surfaces, white marks for focus and activity,
/// and colour only for sides and states.
/// </summary>
internal static class ForgeLineUiPalette
{
    public static readonly Vector4 Background = new(0.039f, 0.055f, 0.063f, 1f);
    public static readonly Vector4 BackgroundDeep = new(0.022f, 0.031f, 0.036f, 1f);
    public static readonly Vector4 BackgroundRaised = new(0.098f, 0.133f, 0.149f, 1f);

    public static readonly Vector4 Surface = new(0.055f, 0.078f, 0.090f, 0.97f);
    public static readonly Vector4 SurfaceRaised = new(0.098f, 0.133f, 0.149f, 0.97f);
    public static readonly Vector4 SurfaceHover = new(0.149f, 0.196f, 0.216f, 0.96f);
    public static readonly Vector4 SurfaceActive = new(0.200f, 0.259f, 0.282f, 0.96f);
    public static readonly Vector4 SurfacePressed = new(0.247f, 0.318f, 0.345f, 0.96f);
    public static readonly Vector4 SurfaceDisabled = new(0.055f, 0.078f, 0.090f, 0.82f);

    public static readonly Vector4 Border = new(0.275f, 0.333f, 0.353f, 1f);
    public static readonly Vector4 BorderSubtle = new(0.165f, 0.208f, 0.224f, 1f);
    /// <summary>Corner marks, key ticks and scale divisions.</summary>
    public static readonly Vector4 Edge = new(0.541f, 0.612f, 0.624f, 1f);
    /// <summary>Focus and activity. An active key is filled with it and carries <see cref="TextInverse"/>.</summary>
    public static readonly Vector4 Accent = new(0.914f, 0.937f, 0.925f, 1f);

    public static readonly Vector4 TextPrimary = new(0.914f, 0.937f, 0.925f, 1f);
    public static readonly Vector4 TextSecondary = new(0.667f, 0.722f, 0.718f, 1f);
    public static readonly Vector4 TextMuted = new(0.580f, 0.640f, 0.645f, 1f);
    public static readonly Vector4 TextDisabled = new(0.498f, 0.557f, 0.565f, 1f);
    public static readonly Vector4 TextInverse = new(0.039f, 0.055f, 0.063f, 1f);

    public static readonly Vector4 Own = new(0.471f, 0.784f, 0.918f, 1f);
    public static readonly Vector4 Enemy = new(1.000f, 0.459f, 0.396f, 1f);
    public static readonly Vector4 Neutral = new(0.624f, 0.847f, 0.627f, 1f);
    public static readonly Vector4 Unknown = new(0.941f, 0.831f, 0.353f, 1f);

    public static readonly Vector4 Ready = new(0.455f, 0.812f, 0.545f, 1f);
    /// <summary>Caution: something is slowed down or missing.</summary>
    public static readonly Vector4 Warning = new(0.957f, 0.773f, 0.192f, 1f);
    /// <summary>Warning in the sense of the design rules: act now, or something is lost.</summary>
    public static readonly Vector4 Critical = new(1.000f, 0.337f, 0.278f, 1f);
}
