using System.Numerics;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

[Collection("Native postprocessing")]
public sealed class D3D12ReversedDepthTests
{
    private const float RoadHeight = .03f;

    [Theory]
    [InlineData(1_000, 50)]
    [InlineData(7_000, 350)]
    public void ARoadNeverFlickersOnTheGroundWhileTheCameraMoves(float distance, float nearPlane)
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Reversed Depth", 320, 240));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableDebugLayer = false, EnableVSync = false });
        var compiler = new DxcShaderCompiler();
        var vertex = compiler.Compile("""
            cbuffer View : register(b0) { float4 Row0, Row1, Row2, Row3; float Height; };
            float4 VSMain(uint id : SV_VertexID) : SV_Position {
                static const float2 corners[6] = { float2(0,0), float2(1,0), float2(0,1), float2(0,1), float2(1,0), float2(1,1) };
                float2 ground = (corners[id] * 2 - 1) * 20000;
                return ground.x * Row0 + Height * Row1 + ground.y * Row2 + Row3;
            }
            """, GraphicsShaderStage.Vertex, "VSMain", "RoadVertex.hlsl");
        using var road = Pipeline("float4(0,1,0,1)");
        using var ground = Pipeline("float4(1,0,0,1)");
        for (int step = 0; step < 6; step++)
        {
            // Small steps, as in a slow pan and zoom, change how every depth is rounded.
            Vector3 target = new(step * .37f, 0, step * .53f);
            Vector3 position = target + Vector3.Normalize(new Vector3(.2f, 1.2f, 1)) * (distance + step * .71f);
            Matrix4x4 view = Matrix4x4.CreateLookAt(position, target, Vector3.UnitY) *
                GraphicsDepth.CreatePerspectiveFieldOfView(.96f, 320f / 240, nearPlane, 40_000);
            byte[] pixels = graphics.CaptureFrame(new(0, 0, 0, 1), context =>
            {
                Draw(context, road, view, RoadHeight);
                Draw(context, ground, view, 0);
            });
            for (int offset = 0; offset < pixels.Length; offset += 4)
                Assert.True(pixels[offset] == 0 && pixels[offset + 1] == 255, $"The ground covers the road at pixel {offset / 4} in step {step}.");
        }

        IGraphicsPipeline Pipeline(string color) => graphics.CreateGraphicsPipeline(new(vertex,
            compiler.Compile($"float4 PSMain() : SV_Target0 {{ return {color}; }}", GraphicsShaderStage.Pixel, "PSMain", "RoadPixel.hlsl"))
        {
            DepthEnabled = true, CullMode = GraphicsCullMode.None, VertexRootConstantCount = 17
        });
    }

    private static void Draw(IGraphicsCommandContext context, IGraphicsPipeline pipeline, Matrix4x4 view, float height)
    {
        context.SetPipeline(pipeline);
        context.SetVertexConstants([view.M11, view.M12, view.M13, view.M14, view.M21, view.M22, view.M23, view.M24,
            view.M31, view.M32, view.M33, view.M34, view.M41, view.M42, view.M43, view.M44, height]);
        context.Draw(6);
    }
}
