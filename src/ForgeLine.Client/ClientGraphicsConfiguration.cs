using ForgeLine.Graphics;

namespace ForgeLine.Client;

internal static class ClientGraphicsConfiguration
{
    /// <summary>The configuration of the running game. Captures and measurements choose their own.</summary>
    internal static GraphicsConfiguration Game => GraphicsConfiguration.FromEnvironment() with
    {
        KeepsInterfaceShare = true,
        PipelineCacheDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FORGELINE", "Cache", "Pipelines")
    };
}
