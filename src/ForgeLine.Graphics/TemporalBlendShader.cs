using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

/// <summary>Blends the picture of this frame with the ones before.</summary>
public static class TemporalBlendShader
{
    internal const int ConstantCount = 28;

    public static IGraphicsPipeline CreatePipeline(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        bool occlusion = graphics.AmbientOcclusion.Enabled;
        return Create(graphics, "TemporalBlend.ps.hlsl", "TemporalBlendPixel.hlsl", (occlusion ? "#define OCCLUSION 1\n" : "#define OCCLUSION 0\n") + Enlarge(graphics), occlusion ? 5 : 4);
    }

    public static IGraphicsPipeline CreateCopy(IGraphicsPipelineFactory graphics) =>
        Create(graphics, "TemporalCopy.ps.hlsl", "TemporalCopyPixel.hlsl", Enlarge(graphics), graphics.EnlargesOverTime ? 2 : 1, depth: graphics.EnlargesOverTime);

    /// <summary>Writes the constants in the layout of the shaders.</summary>
    internal static void Write(in TemporalPicture picture, Span<float> constants)
    {
        MemoryMarshal.Cast<float, Matrix4x4>(constants[..16])[0] = picture.View.To(picture.Earlier);
        constants[16] = picture.WorldSize.X; constants[17] = picture.WorldSize.Y; constants[18] = picture.Shift.X; constants[19] = picture.Shift.Y;
        constants[20] = 1f / (picture.Blended + 1); constants[21] = picture.StartsOver ? 0 : 1;
        constants[22] = picture.View.DepthRange.X; constants[23] = picture.View.DepthRange.Y;
        constants[24] = picture.Size.X; constants[25] = picture.Size.Y; constants[26] = picture.Size.X / picture.WorldSize.X;
    }

    private static string Enlarge(IGraphicsPipelineFactory graphics) => graphics.EnlargesOverTime ? "#define ENLARGE 1\n" : "";

    private static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, string pixel, string name, string defines, int textures, bool depth = false)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        var assembly = typeof(TemporalBlendShader).Assembly;
        return graphics.CreateGraphicsPipeline(new(
            GraphicsShaders.Default.Compile(Enlarge(graphics) + GraphicsShaderText.Read(assembly, "TemporalBlend.vs.hlsl"), GraphicsShaderStage.Vertex, "VSMain", "TemporalBlendVertex.hlsl"),
            GraphicsShaders.Default.Compile(defines + GraphicsShaderText.Read(assembly, pixel), GraphicsShaderStage.Pixel, "PSMain", name))
        {
            CullMode = GraphicsCullMode.None, DepthEnabled = depth, DepthAlwaysPass = depth, PixelTextureCount = textures, VertexRootConstantCount = ConstantCount,
            TargetFormat = GraphicsFrameTargetFormat.Rgba16Float
        });
    }
}
