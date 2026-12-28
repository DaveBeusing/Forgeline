using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12CasingTests
{
    [Fact]
    public void ProceduralCasingsTumbleFadeAndExpireWithoutAllocatingTextures()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Procedural Casing Contract", 320, 240));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new()
            { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        int textures = graphics.Diagnostics.Resources.LoadedTextureCount;
        using var renderer = new GpuParticleRenderer(graphics, 512);
        GraphicsParticle casing = new(new(0, 0, .25f, .1f), new(0, 0, 0, 1.3f), new(1, .6f, .1f, 1), new(.4f, 0, 14, 0));
        byte[] empty = Capture([]);
        byte[] early = Capture([casing]);
        byte[] late = Capture([casing with { OriginAge = casing.OriginAge with { W = 1.2f } }]);
        byte[] expired = Capture([casing with { OriginAge = casing.OriginAge with { W = 1.3f } }]);
        Assert.True(Energy(early) > 0);
        Assert.True(Energy(early) > Energy(late) * 2);
        Assert.Equal(empty, expired);
        Assert.Equal(early, Capture([casing]));
        Assert.Equal(textures, graphics.Diagnostics.Resources.LoadedTextureCount);
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);

        long Energy(byte[] pixels)
        {
            long result = 0;
            for (int i = 0; i < pixels.Length; i += 4)
                result += Math.Abs(pixels[i] - empty[i]) + Math.Abs(pixels[i + 1] - empty[i + 1]) + Math.Abs(pixels[i + 2] - empty[i + 2]);
            return result;
        }

        byte[] Capture(GraphicsParticle[] particles) => graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
        {
            renderer.Render(context, particles, Matrix4x4.Identity, Vector3.UnitX, Vector3.UnitY, 1, -1, 1, false, false);
            context.BeginPass(GraphicsFramePass.Overlay);
        });
    }
}
