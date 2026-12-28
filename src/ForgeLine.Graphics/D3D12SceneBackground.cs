namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    private D3D12GraphicsPipeline? _sceneBackgroundPipeline;
    private int _backgroundDrawCalls, _submittedBackgroundDrawCalls;

    private D3D12GraphicsPipeline CreateSceneBackground() => (D3D12GraphicsPipeline)SceneBackgroundShader.CreatePipeline(this);

    private void DrawSceneBackground(D3D12GraphicsCommandContext context, GraphicsColor color)
    {
        _backgroundDrawCalls = 0;
        if (!_sceneOutput.Enabled || color == GraphicsColor.ForgeLineClear) return;
        var clear = RenderTargetClearColor(color, true);
        Span<float> constants = stackalloc float[4] { clear.R, clear.G, clear.B, clear.A };
        context.SetPipeline(_sceneBackgroundPipeline!);
        context.SetVertexConstants(constants);
        context.DrawSceneBackground();
    }

    internal void RecordSceneBackgroundDraw(D3D12GraphicsPipeline? pipeline)
    {
        if (!_sceneOutput.Enabled || !ReferenceEquals(pipeline, _sceneBackgroundPipeline) ||
            _framePosition != _frame!.Graph.PositionOf(_frame.IndexOf(GameFramePass.Clear)) || _backgroundDrawCalls != 0)
            throw new InvalidOperationException("Scene background requires its own pipeline during the initial clear pass exactly once.");
        _backgroundDrawCalls = 1;
    }
}

/// <summary>Fills the existing scene target with its per-frame background without changing depth.</summary>
public static class SceneBackgroundShader
{
    public static IGraphicsPipeline CreatePipeline(IGraphicsPipelineFactory graphics)
    {
        const string vertex = """
            cbuffer Constants : register(b0) { float4 Color; };
            struct Output { float4 Position : SV_Position; nointerpolation float4 Color : COLOR; };
            Output VSMain(uint id : SV_VertexID) {
                Output o; float2 uv = float2((id << 1) & 2, id & 2);
                o.Position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
                o.Color = Color; return o;
            }
            """;
        const string pixel = """
            float4 PSMain(float4 position : SV_Position, nointerpolation float4 color : COLOR) : SV_Target { return color; }
            """;
        var shaders = GraphicsShaders.Default;
        return graphics.CreateGraphicsPipeline(new(
            shaders.Compile(vertex, GraphicsShaderStage.Vertex, "VSMain", "SceneBackgroundVertex.hlsl"),
            shaders.Compile(pixel, GraphicsShaderStage.Pixel, "PSMain", "SceneBackgroundPixel.hlsl"))
        { CullMode = GraphicsCullMode.None, TargetFormat = GraphicsFrameTargetFormat.Rgba16Float, VertexRootConstantCount = 4 });
    }

}
