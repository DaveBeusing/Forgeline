using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

/// <summary>What the display with the window can show, from the drawing thread to the settings.</summary>
internal static class ShownDisplay
{
    private static object s_current = default(GraphicsDisplay);

    internal static GraphicsDisplay Current => (GraphicsDisplay)Volatile.Read(ref s_current);
    /// <summary>Before the first answer the settings are offered.</summary>
    internal static bool OffersHdr => Current.Hdr is GraphicsHdrState.Available or GraphicsHdrState.Unknown;

    internal static void Publish(GraphicsDisplay display)
    {
        if (display != Current) Volatile.Write(ref s_current, display);
    }

    /// <summary>Shows a brightness while it is being chosen.</summary>
    internal static GraphicsPresentationSettings Preview(FramePresentationSettings settings, FrontendSurfaceView? view) =>
        view?.HdrPreview is { } preview ? settings.Graphics with { Hdr = preview } : settings.Graphics;

    internal static GraphicsHdrCalibration? Calibration(FrontendSurfaceView? view, int width, int height, float userScale = 1, float dpi = 96)
    {
        if (view is not { HdrCalibration: true } shown) return null;
        var place = (shown.Layout ?? FrontendGeometry.Resolve(width, height, userScale, dpi)).HdrCalibration;
        return place.Width > 0 ? new((int)place.X, (int)place.Y, (int)place.Width, (int)place.Height) : null;
    }
}
