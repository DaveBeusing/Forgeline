using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12MaterialTableTests
{
    private const int Side = 8, Materials = Side * Side;

    [Fact]
    public void OneDrawShowsSixtyFourMaterials()
    {
        using var fixture = new Fixture();
        using var set = new MaterialSet(fixture.Device, Materials);
        byte[] picture = fixture.Capture(set.Entries);
        for (int i = 0; i < Materials; i++) Assert.Equal(Expected(i), fixture.ColorOf(picture, i));
        Assert.Equal(0, fixture.Device.Diagnostics.Resources.TextureBindingFailureCount);
        Assert.Equal(0, fixture.Device.Diagnostics.Debug.ErrorCount);
    }

    [Fact]
    public void AChangedEntryShowsFromTheNextFrameAndLeavesTheOthersAlone()
    {
        using var fixture = new Fixture();
        using var set = new MaterialSet(fixture.Device, Materials);
        fixture.Capture(set.Entries);
        using IGraphicsTexture white = fixture.Device.CreateTexture(Pixel(255, 255, 255));
        set.Entries[5].Update(set.Entries[5].Description with { BaseColor = white });
        for (int frame = 0; frame < 3; frame++)
        {
            byte[] picture = fixture.Capture(set.Entries);
            for (int i = 0; i < Materials; i++) Assert.Equal(i == 5 ? (255, 255, 255) : Expected(i), fixture.ColorOf(picture, i));
        }
        set.Entries[5].Update(set.Entries[5].Description with { BaseColor = set.Textures[5] });
    }

    [Fact]
    public void ANumberIsReusedOnlyAfterTheFramesThatReadIt()
    {
        using var fixture = new Fixture();
        D3D12GraphicsDevice device = fixture.Device;
        using IGraphicsTexture kept = device.CreateTexture(Pixel(1, 2, 3));
        IGraphicsTexture texture = device.CreateTexture(Pixel(9, 9, 9));
        IGraphicsMaterial material = device.CreateMaterial(new(texture, kept, kept, kept));
        int number = material.Index, descriptor = texture.TableIndex;
        IGraphicsMaterial? early = null; IGraphicsTexture? earlyTexture = null;
        device.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            fixture.Draw(context, [material]);
            // The frame that was just recorded still reads both.
            material.Dispose(); texture.Dispose();
            earlyTexture = device.CreateTexture(Pixel(7, 7, 7));
            early = device.CreateMaterial(new(earlyTexture, kept, kept, kept));
        });
        Assert.NotEqual(number, early!.Index);
        Assert.NotEqual(descriptor, earlyTexture!.TableIndex);
        Assert.Equal((uint)descriptor, device.MaterialEntries[number].BaseColor);
        Assert.Throws<ObjectDisposedException>(() => material.Update(material.Description));

        device.WaitForIdle();
        device.RenderFrame(GraphicsColor.ForgeLineClear);
        Assert.Equal(device.EmptyTexture, device.MaterialEntries[number].BaseColor);
        using IGraphicsTexture late = device.CreateTexture(Pixel(8, 8, 8));
        using IGraphicsMaterial reused = device.CreateMaterial(new(late, kept, kept, kept));
        Assert.Equal(number, reused.Index);
        early.Dispose(); earlyTexture.Dispose();
    }

    [Fact]
    public void TenThousandLoadsAndReleasesLeaveNoOldEntry()
    {
        using var fixture = new Fixture();
        D3D12GraphicsDevice device = fixture.Device;
        using var set = new MaterialSet(device, Materials);
        fixture.Capture(set.Entries);
        int materials = device.MaterialCount, descriptors = device.Diagnostics.Resources.ShaderResourceDescriptorsUsed;
        var shown = new IGraphicsMaterial[Materials];
        for (int cycle = 0; cycle < 10_000 / Materials + 1; cycle++)
        {
            // Every batch gets the numbers of an earlier one, and has to show its own colors.
            using var loaded = new MaterialSet(device, Materials, cycle + 1);
            for (int i = 0; i < Materials; i++) shown[i] = loaded.Entries[Materials - 1 - i];
            if (cycle % 16 != 0) { device.RenderFrame(GraphicsColor.ForgeLineClear, context => fixture.Draw(context, shown)); continue; }
            byte[] picture = fixture.Capture(shown);
            for (int i = 0; i < Materials; i++) Assert.Equal(Expected(Materials - 1 - i, cycle + 1), fixture.ColorOf(picture, i));
        }
        device.WaitForIdle();
        device.RenderFrame(GraphicsColor.ForgeLineClear);
        Assert.Equal(materials, device.MaterialCount);
        Assert.Equal(descriptors, device.Diagnostics.Resources.ShaderResourceDescriptorsUsed);
        Assert.Equal(1, device.Diagnostics.Resources.WorkDescriptorsUsed);
        var kept = set.Entries.Select(entry => entry.Index).ToHashSet();
        for (int number = 0; number < D3D12GraphicsDevice.MaterialCapacity; number++)
            if (!kept.Contains(number)) Assert.Equal(device.EmptyTexture, device.MaterialEntries[number].BaseColor);
        byte[] last = fixture.Capture(set.Entries);
        for (int i = 0; i < Materials; i++) Assert.Equal(Expected(i), fixture.ColorOf(last, i));
        Assert.Equal(0, device.Diagnostics.Debug.ErrorCount);
    }

    private static (int Red, int Green, int Blue) Expected(int index, int variant = 0) =>
        ((index * 4 + variant) % 256, (index * 37 + variant * 5) % 256, 255 - index);

    private static GraphicsTextureData Pixel(int red, int green, int blue) => new(
        new GraphicsTextureDescription(1, 1, GraphicsTextureFormat.Rgba8Unorm, GraphicsTextureColorSpace.Linear, 1) { DeferUploadWait = true },
        [new GraphicsTextureMipData(1, 1, 4, [(byte)red, (byte)green, (byte)blue, 255])]);

    private sealed class MaterialSet : IDisposable
    {
        internal IGraphicsTexture[] Textures { get; }
        internal IGraphicsMaterial[] Entries { get; }

        internal MaterialSet(D3D12GraphicsDevice device, int count, int variant = 0)
        {
            Textures = new IGraphicsTexture[count];
            Entries = new IGraphicsMaterial[count];
            for (int i = 0; i < count; i++)
            {
                var (red, green, blue) = Expected(i, variant);
                Textures[i] = device.CreateTexture(Pixel(red, green, blue));
                Entries[i] = device.CreateMaterial(new(Textures[i], Textures[i], Textures[i], Textures[i]));
            }
        }

        public void Dispose()
        {
            foreach (IGraphicsMaterial entry in Entries) entry.Dispose();
            foreach (IGraphicsTexture texture in Textures) texture.Dispose();
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly IWindow _window;
        private readonly IGraphicsPipeline _pipeline;
        private readonly IGraphicsBuffer _indices;
        private readonly Dictionary<int, IGraphicsBuffer> _instances = [];

        internal D3D12GraphicsDevice Device { get; }

        internal Fixture()
        {
            _window = _platform.CreateWindow(new("FORGELINE Material Table Test", 320, 320, false, WindowMode.Windowed));
            Device = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(_window,
                new() { ForceSoftwareAdapter = true, EnableDebugLayer = false, EnableVSync = false });
            var compiler = new DxcShaderCompiler();
            _pipeline = Device.CreateGraphicsPipeline(new(
                compiler.Compile("""
                    struct Output { float4 Position : SV_Position; nointerpolation uint Material : MATERIAL; };
                    Output VSMain(uint corner : SV_VertexID, uint instance : SV_InstanceID, uint4 material : MATERIAL)
                    {
                        float2 place = float2(instance % 8, instance / 8) + float2(corner & 1, corner >> 1);
                        Output output;
                        output.Position = float4(place.x / 4 - 1, 1 - place.y / 4, 0.5, 1);
                        output.Material = material.x;
                        return output;
                    }
                    """, GraphicsShaderStage.Vertex, "VSMain", "MaterialTableVertex.hlsl"),
                compiler.Compile("""
                    struct Material { uint4 Textures; float4 First; float4 Second; };
                    Texture2D Textures[] : register(t0, space1);
                    StructuredBuffer<Material> Materials : register(t0, space2);
                    SamplerState Sampler : register(s0);
                    float4 PSMain(float4 position : SV_Position, nointerpolation uint material : MATERIAL) : SV_Target0
                    {
                        uint image = Materials[material].Textures.x;
                        return Textures[NonUniformResourceIndex(image)].SampleLevel(Sampler, float2(0.5, 0.5), 0);
                    }
                    """, GraphicsShaderStage.Pixel, "PSMain", "MaterialTablePixel.hlsl"))
            {
                MaterialTable = true,
                CullMode = GraphicsCullMode.None,
                VertexElements = [new("MATERIAL", 0, GraphicsVertexElementFormat.UInt4, 0, 1, GraphicsVertexInputRate.PerInstance, 1)]
            });
            _indices = Device.CreateBuffer(new(12, GraphicsBufferMemory.Upload));
            _indices.SetData<ushort>([0, 1, 2, 2, 1, 3]);
        }

        internal void Draw(IGraphicsCommandContext context, IGraphicsMaterial[] materials)
        {
            if (!_instances.TryGetValue(context.FrameIndex, out IGraphicsBuffer? buffer))
                _instances.Add(context.FrameIndex, buffer = Device.CreateBuffer(new(Materials * 16, GraphicsBufferMemory.Upload)));
            var numbers = new int[materials.Length * 4];
            for (int i = 0; i < materials.Length; i++) numbers[i * 4] = materials[i].Index;
            buffer.SetData<int>(numbers);
            context.SetPipeline(_pipeline);
            context.SetVertexBuffer(buffer, 16, inputSlot: 1);
            context.SetIndexBuffer(_indices, GraphicsIndexFormat.SixteenBit);
            context.DrawIndexedInstanced(6, materials.Length);
        }

        internal byte[] Capture(IGraphicsMaterial[] materials) =>
            Device.CaptureFrame(GraphicsColor.ForgeLineClear, context => Draw(context, materials));

        internal (int, int, int) ColorOf(byte[] picture, int index)
        {
            int width = Device.Diagnostics.Surface.Width, height = Device.Diagnostics.Surface.Height;
            int x = (index % Side * 2 + 1) * width / (Side * 2), y = (index / Side * 2 + 1) * height / (Side * 2);
            int at = (y * width + x) * 4;
            return (picture[at], picture[at + 1], picture[at + 2]);
        }

        public void Dispose()
        {
            foreach (IGraphicsBuffer buffer in _instances.Values) buffer.Dispose();
            _indices.Dispose();
            _pipeline.Dispose();
            Device.Dispose();
            _window.Dispose();
            _platform.Dispose();
        }
    }
}
