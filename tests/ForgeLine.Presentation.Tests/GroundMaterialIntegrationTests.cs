using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class GroundMaterialIntegrationTests
{
    [Fact]
    public void TableHeightsRowsAndWetnessReachActualTerrainPixels()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Ground Materials", 256, 256));
        using var device = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        var resources = new List<IDisposable>();
        try
        {
            IGraphicsTexture Texture(byte r, byte g, byte b, byte a = 255)
            {
                var texture = device.CreateTexture(new(new(1, 1, GraphicsTextureFormat.Rgba8Unorm, GraphicsTextureColorSpace.Linear, 1), [new(1, 1, 4, [r, g, b, a])]));
                resources.Add(texture); return texture;
            }
            var normal = Texture(128, 128, 255); var black = Texture(0, 0, 0);
            var low = Texture(255, 255, 64); var high = Texture(255, 255, 191);
            var colors = new[] { Texture(220, 30, 30), Texture(30, 220, 30), Texture(30, 30, 220), Texture(120, 120, 120) };
            var materials = new IGraphicsMaterial[4];
            for (int i = 0; i < 4; i++)
            {
                materials[i] = device.CreateMaterial(new(colors[i], normal, i == 1 ? high : low, black) { Roughness = 1, Metallic = 0 });
                resources.Add(materials[i]);
            }
            var control = Texture(128, 128, 0, 0);
            // Same colors, normals, AO, roughness and metallic; only the two ORM.b heights exchange places.
            var swapped = new IGraphicsMaterial[4];
            for (int i = 0; i < 4; i++)
            {
                swapped[i] = device.CreateMaterial(new(colors[i], normal, i == 0 ? high : low, black) { Roughness = 1, Metallic = 0 });
                resources.Add(swapped[i]);
            }
            using var index = device.CreateBuffer(new(12, GraphicsBufferMemory.Upload));
            index.SetData<ushort>([0, 1, 2, 2, 1, 3]);
            byte[] near = Capture(2, Vector4.UnitX, true), plain = Capture(2, Vector4.UnitX, false);
            Assert.NotEqual(plain, near); // Material.Metallic is zero: ORM.b must still influence the blend.
            Assert.Equal(near, Capture(2, Vector4.UnitX, true));
            byte[] greenHigh = Capture(2, Vector4.UnitX, true, neutralBlend: true);
            byte[] redHigh = Capture(2, Vector4.UnitX, true, swapHeights: true, neutralBlend: true);
            int center = (128 * 256 + 128) * 4;
            Assert.True(greenHigh[center + 1] > greenHigh[center], "The higher green material must win the near blend.");
            Assert.True(redHigh[center] > redHigh[center + 1], "Exchanging only ORM.b must make red win instead.");
            byte[] far = Capture(256, Vector4.UnitX, true);
            // Orthographic world span512 /256 pixels gives2 m/pixel everywhere, beyond the .5m height fade.
            Assert.Equal(Capture(256, Vector4.UnitX, true, neutralBlend: true), Capture(256, Vector4.UnitX, true, swapHeights: true, neutralBlend: true));
            Assert.Equal(plain, Capture(2, Vector4.UnitX, false, swapHeights: true));
            Assert.True(Difference(near, plain) > Difference(far, Capture(256, Vector4.UnitX, false)));
            Assert.NotEqual(near, Capture(2, new(1, 1, 0, -.8f), true));
            Assert.NotEqual(Capture(2, new(1, 1, 0, -.8f), true), Capture(2, new(1, -1, 0, -.8f), true));
            Assert.NotEqual(near, Capture(2, new(1, 0, 0, 1), true));
            Assert.Equal(plain, Capture(2, new(1, 1, 0, 1), false));
            Assert.False((new RenderQualitySettings { Quality = RenderQuality.Low }).Resolve(true, false, 256, 256, 3).TerrainDetail.Enabled);
            Assert.Equal(0, device.Diagnostics.Resources.TextureBindingFailureCount);
            Assert.Equal(0, device.Diagnostics.Health.SubmissionFaultCount);
            string folder = Path.Combine(Root(), "artifacts/pr649-conflict-repair/native"); Directory.CreateDirectory(folder);
            TerrainCaptureImage.WritePng(Path.Combine(folder, "controlled-ground-warp.png"), 256, 256, Capture(2, new(1, 1, 0, -.8f), true));

            byte[] Capture(float extent, Vector4 ground, bool detail, bool swapHeights = false, bool neutralBlend = false)
            {
                using var pipeline = TerrainMaterialPipeline.CreateTerrainPipeline(device, TerrainSurfaceDetailSettings.Default with { Enabled = detail }, new());
                Assert.True(pipeline.Description.MaterialTable); Assert.Equal(0, pipeline.Description.PixelTextureCount);
                Assert.Equal(TerrainMaterialPipeline.RootConstantCount, pipeline.Description.VertexRootConstantCount);
                // 34 declared constants plus the material-table root parameters cost 37 DWORDs unshadowed.
                Assert.Equal(37, pipeline.Description.VertexRootConstantCount + 3);
                using var vertices = device.CreateBuffer(new(4 * 48, GraphicsBufferMemory.Upload));
                vertices.SetData<Vertex>([new(new(-extent,0,-extent), Vector3.UnitY, new(0,0), ground), new(new(extent,0,-extent), Vector3.UnitY, new(1,0), ground),
                    new(new(-extent,0,extent), Vector3.UnitY, new(0,1), ground), new(new(extent,0,extent), Vector3.UnitY, new(1,1), ground)]);
                IGraphicsMaterial[] selected = swapHeights ? swapped : materials;
                uint[] chunk = [(uint)control.TableIndex, neutralBlend ? 0x03040303u : 0x03020100u, 0, 0, (uint)selected[0].Index, (uint)selected[1].Index, (uint)selected[2].Index, (uint)selected[3].Index,
                    0,0,0,0,0,0,0,0,0x3fffffff,0x3fffffff,0x3fffffff,0x3fffffff];
                for(int i=8;i<16;i++) chunk[i]=BitConverter.SingleToUInt32Bits(1);
                Assert.Equal(80, chunk.Length * sizeof(uint));
                using var chunks = device.CreateBuffer(new(80, GraphicsBufferMemory.Upload)); chunks.SetData<uint>(chunk);
                return device.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
                {
                    Span<float> constants = stackalloc float[TerrainMaterialPipeline.RootConstantCount];
                    var matrix = new Matrix4x4 { M11 = 1/extent, M32 = 1/extent, M43 = .5f, M44 = 1 };
                    MemoryMarshal.Cast<float, Matrix4x4>(constants[..16])[0] = matrix;
                    constants[18]=10; SceneLightingSettings.Default.WriteShaderConstants(constants[20..]);
                    context.SetPipeline(pipeline); context.SetVertexConstants(constants);
                    context.SetVertexBuffer(vertices,48); context.SetVertexBuffer(chunks,80,inputSlot:1);
                    context.SetIndexBuffer(index,GraphicsIndexFormat.SixteenBit); context.DrawIndexedInstanced(6,1);
                    context.BeginPass(GraphicsFramePass.Overlay);
                });
            }
        }
        finally { for(int i=resources.Count-1;i>=0;i--) resources[i].Dispose(); }
    }
    private static long Difference(byte[] a, byte[] b) { long difference=0; for(int i=0;i<a.Length;i++) difference+=Math.Abs(a[i]-b[i]); return difference; }
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector4 Ground);
    private static string Root() { for(var d=new DirectoryInfo(AppContext.BaseDirectory);d is not null;d=d.Parent) if(File.Exists(Path.Combine(d.FullName,"ForgeLine.sln"))) return d.FullName; throw new DirectoryNotFoundException(); }
}
