using System.Diagnostics;
using System.Reflection;
using ForgeLine.Graphics.RenderContracts;
using Vortice.Direct3D12;
using Xunit;
using Fixture = ForgeLine.Graphics.Tests.ResourceScheduling.NativeUploadSchedulingTests.NativeFixture;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12GraphicsMemoryTests(ITestOutputHelper output)
{
    [Fact]
    public void LoadingAThousandMeshesWithinTheLimitNeverWaitsAndReturnsAllMemory()
    {
        using var fixture = new Fixture(true);
        D3D12GraphicsDevice device = fixture.Device;
        using IGraphicsBuffer triangle = device.CreateInitializedStaticBuffer(new(36, StaticGraphicsBufferUsage.Vertex), Fixture.Vertices());
        using IGraphicsTexture white = device.CreateTexture(Texture(1, 255));
        fixture.Capture(triangle, white);
        device.WaitForIdle();
        long waits = device.UploadDiagnostics.BackpressureWaits, queueWaits = device.UploadDiagnostics.QueueWaits;
        var loaded = new List<IDisposable>();
        var random = new Random(7);
        var quiet = new List<double>();
        var busy = new List<double>();
        for (int i = 0; i < 60; i++) quiet.Add(Frame());

        int meshes = 0, textures = 0;
        byte[] data = new byte[64 * 1_024];
        GraphicsTextureData[] pictures = [.. Enumerable.Range(5, 4).Select(power => Texture(1 << power, 128))];
        while (meshes < 1_000)
        {
            busy.Add(Frame(() =>
            {
                while (meshes < 1_000 && device.UploadBytesLeft > 0)
                {
                    int vertices = random.Next(2, 60) * 1_024, indices = random.Next(1, 12) * 1_024;
                    loaded.Add(device.CreateInitializedStaticBuffer(new((ulong)vertices, StaticGraphicsBufferUsage.Vertex), data.AsSpan(0, vertices)));
                    loaded.Add(device.CreateInitializedStaticBuffer(new((ulong)indices, StaticGraphicsBufferUsage.Index), data.AsSpan(0, indices)));
                    if (++meshes % 5 != 0) continue;
                    loaded.Add(device.CreateTexture(pictures[random.Next(pictures.Length)]));
                    textures++;
                }
            }));
        }
        quiet.Sort();
        output.WriteLine($"{meshes} meshes and {textures} textures in {busy.Count} frames; frame median {quiet[quiet.Count / 2]:F2} ms, frame data on the card: {device.MemoryUse.FrameDataOnCard}, longest quiet frame {quiet[^1]:F2} ms, loading frames {string.Join(' ', busy.Select(x => Math.Round(x, 1)))}");

        Assert.Equal(200, textures);
        Assert.True(busy.Count > 1);
        Assert.Equal(queueWaits, device.UploadDiagnostics.QueueWaits);
        Assert.Equal(waits, device.UploadDiagnostics.BackpressureWaits);
        GraphicsMemoryUse use = device.MemoryUse;
        Assert.Equal(2_001, use.Meshes.PlacedResources);
        Assert.Equal(201, use.Textures.PlacedResources + (use.Textures.OwnMemoryBytes > 0 ? 1 : 0));
        Assert.True(use.Meshes.PlacedBytes >= .85 * use.Meshes.HeapBytes, $"{use.Meshes}");
        Assert.True(use.Staging > 0 && use.Targets > 0);

        foreach (IDisposable resource in loaded) resource.Dispose();
        device.WaitForIdle();
        Assert.Equal((1, 1), (device.MemoryUse.Meshes.PlacedResources, device.MemoryUse.Textures.PlacedResources));
        Assert.Equal(0, device.Diagnostics.Debug.ErrorCount);

        double Frame(Action? load = null)
        {
            long start = Stopwatch.GetTimestamp();
            load?.Invoke();
            device.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                fixture.BindSolidPipeline(context);
                context.SetVertexBuffer(triangle, 12);
                context.SetPixelTexture(0, white);
                context.Draw(3);
            });
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }

    [Fact]
    public void AFrameThatNeedsARunningCopyLetsTheGraphicsCardWaitForIt()
    {
        using var fixture = new Fixture(true);
        D3D12GraphicsDevice device = fixture.Device;
        using IGraphicsBuffer triangle = device.CreateInitializedStaticBuffer(new(36, StaticGraphicsBufferUsage.Vertex), Fixture.Vertices());
        using IGraphicsTexture first = device.CreateTexture(Texture(1, 10));
        fixture.Capture(triangle, first);
        long waits = device.UploadDiagnostics.QueueWaits;
        using ID3D12Fence gate = Field<ID3D12Device>(device, "_device").CreateFence(0);
        Field<ID3D12CommandQueue>(device, "_copyQueue").Wait(gate, 1).CheckError();
        using IGraphicsTexture second = device.CreateTexture(Texture(1, 200));

        // Another frame that does not need the new texture is drawn while the copy cannot run.
        device.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            fixture.BindSolidPipeline(context);
            context.SetVertexBuffer(triangle, 12);
            context.SetPixelTexture(0, first);
            context.Draw(3);
        });
        Assert.Equal(waits, device.UploadDiagnostics.QueueWaits);

        var open = new Thread(() => { Thread.Sleep(100); gate.Signal(1); }) { IsBackground = true };
        open.Start();
        byte[] picture = fixture.Capture(triangle, second);
        Assert.True(open.Join(5_000));
        Assert.Equal(waits + 1, device.UploadDiagnostics.QueueWaits);
        Assert.Equal(200, picture[(32 * device.Diagnostics.Surface.Width + 32) * 4]);
        Assert.Equal(0, device.Diagnostics.Debug.ErrorCount);
    }

    [Fact]
    public void AFrameDataBufferInReusedMemoryStartsWithZeros()
    {
        using var fixture = new Fixture(false);
        D3D12GraphicsDevice device = fixture.Device;
        using IGraphicsBuffer neighbour = device.CreateBuffer(new(256, GraphicsBufferMemory.Upload));
        IGraphicsBuffer old = device.CreateBuffer(new(4_096, GraphicsBufferMemory.Upload));
        old.SetData<byte>(Enumerable.Repeat((byte)255, 4_096).ToArray());
        ulong address = ((D3D12GraphicsBuffer)old).Resource.GPUVirtualAddress;
        old.Dispose();
        device.WaitForIdle();
        using IGraphicsBuffer reused = device.CreateBuffer(new(4_096, GraphicsBufferMemory.Upload));
        Assert.Equal(address, ((D3D12GraphicsBuffer)reused).Resource.GPUVirtualAddress);

        using IGraphicsBuffer copy = device.CreateBuffer(new(4_096, GraphicsBufferMemory.Readback));
        device.RenderFrame(GraphicsColor.ForgeLineClear, context => context.CopyBuffer(reused, copy, 4_096));
        device.WaitForIdle();
        var values = new byte[4_096];
        copy.GetData(values.AsSpan());
        Assert.All(values, value => Assert.Equal(0, value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShutdownAndDeviceRemovalLeaveNoMemoryBehind(bool removed)
    {
        using var fixture = new Fixture(false);
        D3D12GraphicsDevice device = fixture.Device;
        IGraphicsBuffer mesh = device.CreateInitializedStaticBuffer(new(36, StaticGraphicsBufferUsage.Vertex), Fixture.Vertices());
        IGraphicsBuffer large = device.CreateInitializedStaticBuffer(new(3 * 1024 * 1024, StaticGraphicsBufferUsage.Vertex), new byte[3 * 1024 * 1024]);
        IGraphicsTexture texture = device.CreateTexture(Texture(64, 50));
        IGraphicsBuffer data = device.CreateBuffer(new(256, GraphicsBufferMemory.Upload));
        fixture.Capture(mesh);
        device.Resize(80, 72);
        device.RenderFrame(GraphicsColor.ForgeLineClear);
        if (removed)
        {
            using ID3D12Device5? native = Field<ID3D12Device>(device, "_device").QueryInterfaceOrNull<ID3D12Device5>();
            Assert.SkipWhen(native is null, "This device cannot be removed on purpose.");
            native.RemoveDevice();
            Assert.SkipWhen(!Field<ID3D12Device>(device, "_device").DeviceRemovedReason.Failure, "This driver ignores the removal.");
            Assert.ThrowsAny<Exception>(() => device.RenderFrame(GraphicsColor.ForgeLineClear));
        }
        device.Dispose();
        Assert.Equal(0, Field<GraphicsResourceRetirement>(device, "_resources").LiveCount);
        foreach (string pool in new[] { "_meshMemory", "_textureMemory", "_frameDataMemory", "_computedMemory", "_readbackMemory" })
        {
            var memory = Field<D3D12MemoryPool>(device, pool);
            Assert.Equal(0, memory.LiveCount);
            Assert.Equal(default, memory.Use);
        }
        foreach (IDisposable wrapper in new IDisposable[] { mesh, large, texture, data }) wrapper.Dispose();
    }

    private static GraphicsTextureData Texture(int size, byte value)
    {
        var pixels = new byte[size * size * 4];
        Array.Fill(pixels, value);
        return new(new(size, size, GraphicsTextureFormat.Rgba8Unorm, GraphicsTextureColorSpace.Linear, 1) { DeferUploadWait = true },
            [new GraphicsTextureMipData(size, size, size * 4, pixels)]);
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
}
