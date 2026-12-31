using ForgeLine.Graphics;

namespace ForgeLine.Presentation.WorldTables;

internal static class WorldTableShaders
{
    internal const int InstanceConstants = 9;

    internal static IGraphicsComputePipeline CreateChanges(IGraphicsPipelineFactory graphics) =>
        graphics.CreateComputePipeline(new(Compile("WorldTableChanges.cs.hlsl")) { ConstantCount = 2, BufferCount = 1, WritableBufferCount = 1 });

    /// <param name="keepsPlaces">Also remembers the place of every part, for the motion of the next picture.</param>
    internal static IGraphicsComputePipeline CreateInstances(IGraphicsPipelineFactory graphics, bool keepsPlaces) =>
        graphics.CreateComputePipeline(new(Compile("WorldInstances.cs.hlsl", keepsPlaces ? "#define KEEPS_PLACES 1\n" : "#define KEEPS_PLACES 0\n"))
        { ConstantCount = InstanceConstants, BufferCount = 4, WritableBufferCount = keepsPlaces ? 2 : 1 });

    internal static IGraphicsComputePipeline CreateMotion(IGraphicsPipelineFactory graphics) =>
        graphics.CreateComputePipeline(new(Compile("WorldMotion.cs.hlsl")) { ConstantCount = 1, BufferCount = 3, WritableBufferCount = 1 });

    internal const int SelectionSteps = 7;

    /// <summary>The steps are described at the start of the shader.</summary>
    internal static IGraphicsComputePipeline CreateSelection(IGraphicsPipelineFactory graphics, int step)
    {
        (int buffers, int writable) = step switch { 0 => (2, 1), 1 => (5, 3), 2 => (1, 1), 3 => (8, 3), 4 => (2, 3), 5 => (8, 3), _ => (4, 3) };
        return graphics.CreateComputePipeline(new(Compile("WorldSelection.cs.hlsl", $"#define STEP {step}\n")) { BufferCount = buffers, WritableBufferCount = writable, TextureCount = step == 6 ? 1 : 0 });
    }

    internal const int ScenerySteps = 5;

    /// <summary>The steps are described at the start of the shader.</summary>
    internal static IGraphicsComputePipeline CreateScenery(IGraphicsPipelineFactory graphics, int step)
    {
        (int buffers, int writable) = step switch { 0 => (7, 2), 1 => (1, 1), 2 => (6, 2), 3 => (2, 3), _ => (6, 3) };
        return graphics.CreateComputePipeline(new(Compile("ScenerySelection.cs.hlsl", $"#define STEP {step}\n")) { BufferCount = buffers, WritableBufferCount = writable });
    }

    private static GraphicsShaderBytecode Compile(string file, string defines = "") =>
        GraphicsShaders.Default.Compile(defines + PresentationShaders.Text(file), GraphicsShaderStage.Compute, "CSMain", file);
}
