namespace ForgeLine.Graphics;

/// <summary>The steps that finish the picture: glow, exposure, color table, and the output with crisp edges.</summary>
public static class SceneFinishShaders
{
    internal const int ConstantCount = 40, AirConstantCount = 8, OutputConstantCount = 8, WideConstantCount = 12, TableSize = 32, BrightnessBins = 64;

    /// <summary>All compute steps. Haze of single places is written into the shader and not part of this list.</summary>
    public static void CreateAll(IGraphicsPipelineFactory graphics)
    {
        foreach (string step in (ReadOnlySpan<string>)["GlowStart", "GlowShrink", "GlowGrow", "BrightnessCount", "BrightnessAdapt", "LookTable"]) CreateStep(graphics, step);
        foreach (bool wide in (ReadOnlySpan<bool>)[false, true])
        foreach (bool haze in (ReadOnlySpan<bool>)[false, true])
            foreach (bool occlusion in (ReadOnlySpan<bool>)[false, true])
            {
                GraphicsAtmosphereSettings atmosphere = GraphicsAtmosphereSettings.Default with { Quality = haze ? AtmosphereQuality.Height : AtmosphereQuality.Disabled };
                CreateColors(graphics, atmosphere, occlusion, wide);
                if (haze) CreateColors(graphics, atmosphere with { Air = AirLightQuality.Normal }, occlusion, wide);
            }
    }

    internal static IGraphicsComputePipeline CreateStep(IGraphicsPipelineFactory graphics, string step)
    {
        (int constants, int textures, int buffers) = step switch
        {
            "GlowStart" => (7, 1, 0),
            "GlowShrink" => (4, 1, 0),
            "GlowGrow" => (5, 2, 0),
            "BrightnessCount" => (4, 1, 1),
            "BrightnessAdapt" => (4, 0, 2),
            "LookTable" => (16, 0, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(step))
        };
        return graphics.CreateComputePipeline(new(Compile("", step + ".cs.hlsl"))
        {
            ConstantCount = constants, TextureCount = textures, WritableBufferCount = buffers, WritableTextureCount = buffers > 0 ? 0 : 1
        });
    }

    internal static IGraphicsComputePipeline CreateColors(IGraphicsPipelineFactory graphics, GraphicsAtmosphereSettings atmosphere, bool occlusion, bool wide = false) =>
        graphics.CreateComputePipeline(new(Compile((wide ? Wide : "") + (atmosphere.Enabled ? atmosphere.LocalHaze?.ShaderConstants() + "#define ATMOSPHERE 1\n" : "") + (atmosphere.LightsAir ? "#define AIR 1\n" : "") +
            (occlusion ? "#define OCCLUSION 1\n" : ""), "SceneFinish.cs.hlsl"))
        {
            ConstantCount = ConstantCount + (atmosphere.LightsAir ? AirConstantCount : 0), BufferCount = 1,
            TextureCount = 3 + (atmosphere.Enabled ? 1 : 0) + (occlusion ? 1 : 0) + (atmosphere.LightsAir ? 1 : 0), WritableTextureCount = 1
        });

    public static IGraphicsPipeline CreateOutput(IGraphicsPipelineFactory graphics, bool wide = false)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        bool scaled = graphics.SceneOutput.ResolutionScale < 1 && !graphics.TemporalAntialiasing;
        string text = GraphicsShaderText.Read(typeof(SceneFinishShaders).Assembly, "FinishOutput.hlsl");
        return graphics.CreateGraphicsPipeline(new(
            GraphicsShaders.Default.Compile(text, GraphicsShaderStage.Vertex, "VSMain", "FinishOutputVertex.hlsl"),
            GraphicsShaders.Default.Compile((scaled ? "#define UPSAMPLE 1\n" : "") + (wide ? Wide : "") + text, GraphicsShaderStage.Pixel, "PSMain", "FinishOutputPixel.hlsl"))
        {
            CullMode = GraphicsCullMode.None, PixelTextureCount = scaled ? 2 : 1, DepthEnabled = scaled, DepthAlwaysPass = scaled,
            VertexRootConstantCount = OutputConstantCount
        });
    }

    /// <summary>The last step for a display with a wide range, with a scene or only with the interface.</summary>
    public static IGraphicsPipeline CreateWideOutput(IGraphicsPipelineFactory graphics, bool scene)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        string text = (scene ? "#define SCENE 1\n" : "") + GraphicsShaderText.Read(typeof(SceneFinishShaders).Assembly, "WideOutput.hlsl");
        return graphics.CreateGraphicsPipeline(new(
            GraphicsShaders.Default.Compile(text, GraphicsShaderStage.Vertex, "VSMain", "WideOutputVertex.hlsl"),
            GraphicsShaders.Default.Compile(text, GraphicsShaderStage.Pixel, "PSMain", "WideOutputPixel.hlsl"))
        {
            CullMode = GraphicsCullMode.None, PixelTextureCount = scene ? 2 : 1, VertexRootConstantCount = WideConstantCount,
            TargetFormat = GraphicsFrameTargetFormat.Rgb10A2Unorm
        });
    }

    private const string Wide = "#define WIDE 1\n";

    private static GraphicsShaderBytecode Compile(string defines, string file) => GraphicsShaders.Default.Compile(
        defines + GraphicsShaderText.Read(typeof(SceneFinishShaders).Assembly, file), GraphicsShaderStage.Compute, "CSMain", file);
}
