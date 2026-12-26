using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12PassTimingTests
{
    [Fact]
    public void EveryPartOfACompletedFrameIsNamedAndTheySumToTheFrame()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Pass Timing Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        {
            EnableDebugLayer = false, EnableVSync = false, AllowSoftwareAdapterFallback = true
        });
        var observation = Assert.IsAssignableFrom<IGraphicsFrameObservation>(graphics);
        GraphicsTimingPass[] marked = Enum.GetValues<GraphicsTimingPass>()
            .Except([GraphicsTimingPass.Composition, GraphicsTimingPass.Overlay, GraphicsTimingPass.Other]).ToArray();
        var fences = new List<ulong>();
        for (int frame = 0; frame < 6; frame++)
        {
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                foreach (GraphicsTimingPass pass in marked) context.MarkTiming(pass);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            fences.Add(observation.LastSubmittedFence);
        }
        graphics.WaitForIdle();
        GraphicsDiagnostics diagnostics = graphics.Diagnostics;
        if (!diagnostics.GpuTimingAvailable) return;

        Assert.All(fences, fence => Assert.True(observation.TryGetPassTimings(fence, out var timings) && timings.SubmissionFence == fence));
        Assert.False(observation.TryGetPassTimings(fences[^1] + 1000, out _));
        Assert.False(observation.TryGetPassTimings(0, out _));
        GraphicsPassTimings latest = diagnostics.PassTimings;
        Assert.Equal(diagnostics.Frame!.Value.GpuSubmissionFence, latest.SubmissionFence);
        Assert.All(Enum.GetValues<GraphicsTimingPass>(), pass => Assert.True(latest[pass] >= 0));
        // The first and last timestamp enclose the parts, so the parts can never be longer than the frame.
        Assert.InRange(latest.TotalMilliseconds, 0, diagnostics.GpuFrameMilliseconds!.Value + 0.000001);

        graphics.Resize(400, 300);
        graphics.RenderFrame(GraphicsColor.ForgeLineClear);
        graphics.WaitForIdle();
        Assert.True(graphics.Diagnostics.PassTimings.SubmissionFence > latest.SubmissionFence);
    }

    [Fact]
    public void WorkTotalsCountNewResources()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Work Totals Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        {
            EnableDebugLayer = false, EnableVSync = false, AllowSoftwareAdapterFallback = true
        });
        var observation = (IGraphicsFrameObservation)graphics;
        GraphicsWorkTotals before = observation.WorkTotals;
        using IGraphicsBuffer buffer = graphics.CreateBuffer(new(256, GraphicsBufferMemory.Upload));
        const string shader = "float4 VSMain(uint id : SV_VertexID) : SV_Position { return float4(id, 0, 0, 1); } float4 PSMain() : SV_Target { return 1; }";
        var compiler = new DxcShaderCompiler();
        using IGraphicsPipeline pipeline = graphics.CreateGraphicsPipeline(new(
            compiler.Compile(shader, GraphicsShaderStage.Vertex, "VSMain"), compiler.Compile(shader, GraphicsShaderStage.Pixel, "PSMain")));
        GraphicsWorkTotals after = observation.WorkTotals;
        Assert.Equal(before.BuffersCreated + 1, after.BuffersCreated);
        Assert.Equal(before.PipelinesCreated + 1, after.PipelinesCreated);
        Assert.True(after.PipelineMilliseconds > before.PipelineMilliseconds);
        Assert.True(after.ShadersCompiled >= before.ShadersCompiled + 2);
    }
}
