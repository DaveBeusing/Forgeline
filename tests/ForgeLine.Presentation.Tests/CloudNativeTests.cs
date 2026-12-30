using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Graphics.RenderContracts;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>The picture shows the light of the sun on flat ground, from above. Its width is the size of the cloud map.</summary>
[Collection("Native scene output")]
public sealed class CloudNativeTests
{
    private const int Size = 256;

    [Fact]
    public void ShadowsRepeatAtTheSameTimeMoveWithTheWindAndStayQuiet()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Clouds", Size, Size));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        const string vertex = "struct O { float4 P : SV_Position; float2 Uv : TEXCOORD0; }; O VSMain(uint id : SV_VertexID) { O o; o.Uv = float2((id << 1) & 2, id & 2); o.P = float4(o.Uv * float2(2, -2) + float2(-1, 1), 0, 1); return o; }";
        string pixel = "#define DIRECTIONAL_SHADOWS 1\n" + PresentationShaders.Text("SceneShadow.hlsli") +
            "\nfloat4 PSMain(float4 p : SV_Position, float2 uv : TEXCOORD0) : SV_Target0 { return float4(SampleDirectionalShadow(float3(uv.x * 3200, 0, uv.y * 3200), float3(0, 1, 0), float3(0, 1, 0)).xxx, 1); }";
        var compiler = new DxcShaderCompiler();
        using var ground = graphics.CreateGraphicsPipeline(new(compiler.Compile(vertex, GraphicsShaderStage.Vertex, "VSMain", "CloudGround.hlsl"),
            compiler.Compile(pixel, GraphicsShaderStage.Pixel, "PSMain", "CloudGroundPixel.hlsl")) { CullMode = GraphicsCullMode.None, DirectionalShadowReceiver = true, VertexConstantsInBuffer = true, VertexRootConstantCount = 4 });
        SceneLightingSettings day = SceneLightingSettings.Default with { CloudShadow = .3f };
        using var clouds = new CloudRenderer(graphics, day, enabled: true);
        using var off = new CloudRenderer(graphics, day, enabled: false);

        Assert.All(Capture(off, 0), static light => Assert.Equal(255, light));
        byte[] first = Capture(clouds, 100), later = Capture(clouds, 103);
        Assert.Equal(first, Capture(clouds, 100));
        // A frame without clouds does not keep those of the frame before.
        Assert.All(Capture(null, 0), static light => Assert.Equal(255, light));
        Assert.InRange(first.Min(), (byte)(255 * .7f - 1), (byte)190);
        double covered = first.Count(static light => light < 217) / (double)first.Length;
        TestContext.Current.TestOutputHelper?.WriteLine($"darkest {first.Min()}, covered {covered:F3}");
        Assert.InRange(covered, .15, .5);
        Assert.Equal(255, first.Max());

        // Three seconds move the pattern by 42 meters. The best match lies there, and not against the wind.
        double along = Difference(1), against = Difference(-1), still = Difference(0);
        Assert.True(along < still * .6 && along < against * .4, $"along {along}, against {against}, still {still}");
        // The map has no seam, and no edge is as sharp as the one of a house.
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                Assert.InRange(Math.Abs(first[y * Size + x] - first[y * Size + (x + 1) % Size]), 0, 25);
                Assert.InRange(Math.Abs(first[y * Size + x] - first[(y + 1) % Size * Size + x]), 0, 25);
            }

        double Difference(int direction)
        {
            int moveX = (int)MathF.Round(WindField.Direction.X * 42 * direction / 12.5f), moveY = (int)MathF.Round(WindField.Direction.Z * 42 * direction / 12.5f);
            double sum = 0;
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                    sum += Math.Abs(first[y * Size + x] - later[(y + moveY + Size) % Size * Size + (x + moveX + Size) % Size]);
            return sum;
        }

        byte[] Capture(CloudRenderer? renderer, double seconds)
        {
            byte[] picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.BeginPass(GraphicsFramePass.World);
                Matrix4x4 sun = Matrix4x4.CreateLookAt(new(0, 200, 0), Vector3.Zero, -Vector3.UnitZ) * Matrix4x4.CreateOrthographic(400, 400, 0, 400);
                context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(sun, Vector3.Zero, 200, 400));
                context.EndDirectionalShadowPass();
                renderer?.Prepare(context, seconds);
                context.SetPipeline(ground);
                context.SetVertexConstants(stackalloc float[4]);
                context.Draw(3);
            });
            return [.. Enumerable.Range(0, Size * Size).Select(i => picture[i * 4])];
        }
    }

    [Fact]
    public void ThinCloudsLieBelowAHighCameraAndNeverHideTheGround()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Cloud Layer", Size, Size));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, 1.2f, true));
        using var clouds = new CloudRenderer(graphics, SceneLightingSettings.Default with { CloudShadow = .3f }, enabled: true);
        byte[] near = Capture(CloudRenderer.LayerStartMeters), high = Capture(2600), empty = Capture(2600, draws: false);
        Assert.Equal(empty, near);
        Assert.Equal(high, Capture(2600));
        int most = 0, touched = 0;
        for (int i = 0; i < high.Length; i += 4)
        {
            most = Math.Max(most, high[i] - empty[i]);
            if (high[i] - empty[i] > 4) touched++;
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"ground {empty[0]}, most {most}, touched {touched / (Size * Size * 1.0):F3}");
        Assert.InRange(most, 15, 110);
        Assert.InRange(touched / (Size * Size * 1.0), .15, .7);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);

        byte[] Capture(float distance, bool draws = true)
        {
            var camera = new RtsCamera(new() { InitialDistance = distance, MaximumDistance = 4000 });
            return graphics.CaptureFrame(new GraphicsColor(.45f, .46f, .36f, 1), context =>
            {
                context.BeginPass(GraphicsFramePass.World);
                if (draws && clouds.Render(context, camera, 50)) context.EndParticlePass();
            });
        }
    }
}
