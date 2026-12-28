using System.Text.Json;
using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Presentation.Tests.WorldSelection;

/// <summary>How long the graphics card needs to choose from a growing world. The frame draws nothing else.</summary>
[Collection("Native scene output")]
public sealed class CardSelectionMeasurementTests
{
    private const string Output = "FORGELINE_SELECTION_BENCHMARK_OUTPUT";
    public static bool Enabled => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Output));

    [Fact(Skip = "Set " + Output + " to measure on a graphics card.", SkipUnless = nameof(Enabled))]
    public void MeasuresTheSelectionOnTheGraphicsCard()
    {
        bool software = Environment.GetEnvironmentVariable("FORGELINE_SELECTION_BENCHMARK_SOFTWARE") == "1";
        int samples = software ? 40 : 600;
        var runs = new List<object>();
        GraphicsDeviceInfo? device = null;
        foreach (int objects in new[] { 1_000, 10_000, 50_000, 100_000 })
        {
            using var stage = new SelectionStage(DirectionalShadowQuality.High, software);
            using SimpleInstanceRenderer renderer = stage.CreateRenderer();
            var battle = new SelectionBattle(objects, half: MathF.Sqrt(objects) * 6);
            var camera = new RtsCamera(new() { InitialDistance = 260 });
            var milliseconds = new List<double>();
            ulong fence = 0;
            for (int frame = -10; frame < samples; frame++)
            {
                stage.Select(renderer, new(camera, battle.World, (frame + 12) % 4 / 4f, (frame + 10) * .02));
                GraphicsDiagnostics diagnostics = stage.Graphics.Diagnostics;
                if (frame < 0 || diagnostics.Frame is not { } measured || measured.GpuSubmissionFence <= fence) continue;
                fence = measured.GpuSubmissionFence;
                if (diagnostics.GpuFrameMilliseconds is { } time) milliseconds.Add(time);
            }
            milliseconds.Sort();
            Assert.NotEmpty(milliseconds);
            device = stage.Graphics.Diagnostics.Device;
            runs.Add(new { objects, samples = milliseconds.Count, p50 = milliseconds[milliseconds.Count / 2], p95 = milliseconds[(int)(milliseconds.Count * .95)],
                visible = renderer.Selector!.Counts.Visible, graphicsBytes = renderer.TableGraphicsBytes });
        }
        File.WriteAllText(Environment.GetEnvironmentVariable(Output)!, JsonSerializer.Serialize(new { schemaVersion = 1, device, unit = "ms", views = 5, runs }));
    }
}
