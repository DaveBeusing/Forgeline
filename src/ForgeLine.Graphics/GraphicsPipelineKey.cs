using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ForgeLine.Graphics;

/// <summary>Names a pipeline by everything that decides about it.</summary>
internal static class GraphicsPipelineKey
{
    internal static string Create(GraphicsComputePipelineDescription description) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Create(CultureInfo.InvariantCulture, $"compute {Convert.ToHexString(SHA256.HashData(description.Shader.Data.Span))} {description.ConstantCount} ") +
        string.Create(CultureInfo.InvariantCulture, $"{description.BufferCount} {description.WritableBufferCount} {description.TextureCount} {description.WritableTextureCount}"))));

    internal static string Create(GraphicsPipelineDescription description)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture,
            $"{Convert.ToHexString(SHA256.HashData(description.VertexShader.Data.Span))} {Convert.ToHexString(SHA256.HashData(description.PixelShader.Data.Span))} ")
            .Append(CultureInfo.InvariantCulture, $"{description.VertexRootConstantCount} {description.PixelTextureCount} {description.PrimitiveTopology} {description.CullMode} ")
            .Append(CultureInfo.InvariantCulture, $"{description.DepthEnabled} {description.DepthAlwaysPass} {description.DepthTest} {description.AlphaBlendEnabled} ")
            .Append(CultureInfo.InvariantCulture, $"{description.SceneDepthReceiver} {description.SceneColorReceiver} {description.LocalLightReceiver} {description.FadesSurfaceAlpha} {description.VertexConstantsInBuffer} {description.DirectionalShadowReceiver} {description.MaterialTable} {description.VertexTextures} {description.TargetFormat}");
        if (description.VertexShaderBuffer) text.Append(" vertex-buffer");
        if (description.OverlaysLayer) text.Append(" layer");
        if (description.AddsShare) text.Append(" share");
        if (description.TextureLevelBias != 0) text.Append(CultureInfo.InvariantCulture, $" bias {description.TextureLevelBias}");
        foreach (GraphicsVertexElement element in description.VertexElements)
            text.Append(CultureInfo.InvariantCulture, $" {element.SemanticName}{element.SemanticIndex} {element.Format} {element.OffsetInBytes} {element.InputSlot} {element.InputRate} {element.InstanceStepRate}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
