using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>The shaders in the folder Shaders. Files ending in .hlsli are only included by others.</summary>
internal static class PresentationShaders
{
    internal static string Text(string name) => GraphicsShaderText.Read(typeof(PresentationShaders).Assembly, name);

    internal static GraphicsShaderBytecode Vertex(string file, string sourceName, string defines = "") =>
        GraphicsShaders.Default.Compile(defines + Text(file), GraphicsShaderStage.Vertex, "VSMain", sourceName);

    internal static GraphicsShaderBytecode Pixel(string file, string sourceName, string defines = "") =>
        GraphicsShaders.Default.Compile(defines + Text(file), GraphicsShaderStage.Pixel, "PSMain", sourceName);

    /// <summary>What every material needs to know about the scene it is drawn into.</summary>
    internal static string SceneDefines(IGraphicsPipelineFactory graphics) =>
        (graphics.SceneOutput.Enabled ? "#define LINEAR_SCENE 1\n" : "#define LINEAR_SCENE 0\n") +
        (graphics.DirectionalShadows.Enabled ? "#define DIRECTIONAL_SHADOWS 1\n" : "#define DIRECTIONAL_SHADOWS 0\n") +
        (graphics.AmbientOcclusion.Enabled ? "#define AMBIENT_SHARE 1\n" : "");

    internal static GraphicsFrameTargetFormat SceneFormat(IGraphicsPipelineFactory graphics) =>
        graphics.SceneOutput.Enabled ? GraphicsFrameTargetFormat.Rgba16Float : GraphicsFrameTargetFormat.Rgba8Unorm;
}
