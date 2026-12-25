using System.Numerics;

namespace ForgeLine.Presentation;

/// <summary>
/// Shared visual colors for the interactive frontend and battlefield HUD.
/// Colors are expressed in the renderer's existing normalized RGBA space.
/// Gameplay states also retain their geometric focus and warning markers.
/// Neutral charcoal carries every surface; amber is reserved for focus, selection and primary actions.
/// </summary>
internal static class ForgeLineUiPalette
{
    public static readonly Vector4 Background = new(0.043f, 0.046f, 0.050f, 1f);
    public static readonly Vector4 BackgroundDeep = new(0.020f, 0.022f, 0.025f, 1f);
    public static readonly Vector4 BackgroundRaised = new(0.075f, 0.079f, 0.085f, 1f);

    public static readonly Vector4 Surface = new(0.050f, 0.053f, 0.058f, 0.90f);
    public static readonly Vector4 SurfaceRaised = new(0.088f, 0.093f, 0.100f, 0.94f);
    public static readonly Vector4 SurfaceHover = new(0.135f, 0.141f, 0.149f, 0.96f);
    public static readonly Vector4 SurfaceActive = new(0.196f, 0.158f, 0.082f, 0.96f);
    public static readonly Vector4 SurfacePressed = new(0.150f, 0.121f, 0.064f, 0.96f);
    public static readonly Vector4 SurfaceDisabled = new(0.058f, 0.061f, 0.066f, 0.82f);

    public static readonly Vector4 Border = new(0.245f, 0.253f, 0.264f, 0.95f);
    public static readonly Vector4 BorderSubtle = new(0.150f, 0.156f, 0.164f, 1f);
    public static readonly Vector4 Accent = new(0.949f, 0.722f, 0.263f, 1f);
    public static readonly Vector4 AccentDim = new(0.470f, 0.358f, 0.145f, 1f);

    public static readonly Vector4 TextPrimary = new(0.945f, 0.945f, 0.925f, 1f);
    public static readonly Vector4 TextSecondary = new(0.690f, 0.700f, 0.692f, 1f);
    public static readonly Vector4 TextMuted = new(0.545f, 0.555f, 0.552f, 1f);
    public static readonly Vector4 TextDisabled = new(0.375f, 0.382f, 0.386f, 1f);
    public static readonly Vector4 Warning = new(0.965f, 0.545f, 0.180f, 1f);
    public static readonly Vector4 Critical = new(0.930f, 0.290f, 0.250f, 1f);
}
