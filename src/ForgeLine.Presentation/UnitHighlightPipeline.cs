using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Flat unit colors for hidden silhouettes and outlines. Neither pipeline writes depth.</summary>
internal static class UnitHighlightPipeline
{
    // ViewProjection and the camera position.
    internal const int RootConstantCount = 20;

    internal const string VertexSource = """
        cbuffer HighlightFrame : register(b0)
        {
            row_major float4x4 ViewProjection;
            float4 Camera;
        };
        struct Input
        {
            float3 Position : POSITION;
            float4 R0 : INSTANCEWORLD0; float4 R1 : INSTANCEWORLD1;
            float4 R2 : INSTANCEWORLD2; float4 R3 : INSTANCEWORLD3;
            float4 Color : INSTANCECOLOR0;
            float4 Placement : INSTANCEMATERIAL0; // xy: offset in clip space, z: depth tolerance in meters
        };
        struct Output { float4 Position : SV_Position; nointerpolation float4 Color : COLOR0; };
        Output VSMain(Input input)
        {
            Output output;
            float4 world = mul(float4(input.Position, 1), float4x4(input.R0, input.R1, input.R2, input.R3));
            float4 position = mul(world, ViewProjection);
            // Compare depth as if the unit stood slightly closer. Ground under wheels and small overlaps
            // then hide nothing.
            float3 view = Camera.xyz - world.xyz;
            float viewLength = max(length(view), 0.001f);
            float pull = min(input.Placement.z, viewLength * 0.5f);
            float4 closer = mul(float4(world.xyz + view / viewLength * pull, 1), ViewProjection);
            position.z = closer.z / max(closer.w, 0.0001f) * position.w;
            position.xy += input.Placement.xy * position.w;
            output.Position = position;
            output.Color = input.Color;
            return output;
        }
        """;

    // A negative alpha tells the scene composition that this is a display color, without fog or tone mapping.
    internal const string PixelSource = """
        float4 PSMain(float4 position : SV_Position, nointerpolation float4 color : COLOR0) : SV_Target0
        {
            return float4(color.rgb, LINEAR_SCENE ? -1.0f : 1.0f);
        }
        """;

    internal static IGraphicsPipeline Create(IGraphicsDevice graphics, bool hiddenOnly)
    {
        var compiler = new DxcShaderCompiler();
        var elements = new List<GraphicsVertexElement> { new("POSITION", 0, GraphicsVertexElementFormat.Float3, 0) };
        for (int row = 0; row < 4; row++) elements.Add(PerInstance("INSTANCEWORLD", row, row * 16));
        elements.Add(PerInstance("INSTANCECOLOR", 0, 64));
        elements.Add(PerInstance("INSTANCEMATERIAL", 0, 80));
        return graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            compiler.Compile(VertexSource, GraphicsShaderStage.Vertex, "VSMain", "UnitHighlightVertex.hlsl"),
            compiler.Compile((graphics.SceneOutput.Enabled ? "#define LINEAR_SCENE 1\n" : "#define LINEAR_SCENE 0\n") + PixelSource,
                GraphicsShaderStage.Pixel, "PSMain", "UnitHighlightPixel.hlsl"))
        {
            TargetFormat = graphics.SceneOutput.Enabled ? GraphicsFrameTargetFormat.Rgba16Float : GraphicsFrameTargetFormat.Rgba8Unorm,
            VertexElements = elements,
            VertexRootConstantCount = RootConstantCount,
            DepthEnabled = true,
            DepthTest = hiddenOnly ? GraphicsDepthTest.HiddenReadOnly : GraphicsDepthTest.VisibleReadOnly
        });

        static GraphicsVertexElement PerInstance(string semantic, int index, int offset) =>
            new(semantic, index, GraphicsVertexElementFormat.Float4, offset, 1, GraphicsVertexInputRate.PerInstance, 1);
    }
}
