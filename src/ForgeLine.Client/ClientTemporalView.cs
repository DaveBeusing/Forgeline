using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

internal static class ClientTemporalView
{
    /// <summary>The camera for temporal antialiasing, or null while another mode is set.</summary>
    internal static GraphicsTemporalView? From(IGraphicsDevice graphics, RtsCamera camera, RenderWorld world, int width, int height)
    {
        if (!graphics.TemporalAntialiasing) return null;
        CameraMatrices matrices = camera.GetMatrices(width, height);
        return new(matrices.ViewProjection, new(-matrices.Projection.M33, matrices.Projection.M43), camera.Position, camera.Distance,
            world.CurrentSnapshot?.SessionId.Value ?? 0);
    }
}
