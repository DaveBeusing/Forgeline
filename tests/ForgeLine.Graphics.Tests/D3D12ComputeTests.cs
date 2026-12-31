using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12ComputeTests : IDisposable
{
    private const string Fill = """
        cbuffer Constants : register(b0) { uint Count; uint Offset; };
        StructuredBuffer<uint2> Source : register(t0);
        ByteAddressBuffer Raw : register(t1);
        RWStructuredBuffer<uint> Target : register(u0);
        [numthreads(4, 1, 1)]
        void CSMain(uint3 id : SV_DispatchThreadID)
        {
            if (id.x < Count) Target[id.x] += Source[id.x].x * Source[id.x].y + Raw.Load(id.x * 4) + Offset;
        }
        """;

    private const string Count = """
        cbuffer Constants : register(b0) { uint Limit; };
        RWByteAddressBuffer Counter : register(u0);
        [numthreads(8, 8, 1)]
        void CSMain(uint3 id : SV_DispatchThreadID)
        {
            uint before;
            if (id.x + id.y * 8 < Limit) Counter.InterlockedAdd(0, 1, before);
        }
        """;

    private const string WriteTexture = """
        RWTexture2D<float4> Target : register(u0, space1);
        [numthreads(1, 1, 1)]
        void CSMain(uint3 id : SV_DispatchThreadID) { Target[id.xy] = float4(id.x / 4.0, id.y / 4.0, 0.5, 1); }
        """;

    // Each command draws one column of four, taken from the instance number.
    private const string WriteDraws = """
        struct Command { uint IndexCount, InstanceCount, StartIndex; int BaseVertex; uint StartInstance; };
        cbuffer Constants : register(b0) { uint Draws; };
        RWStructuredBuffer<Command> Commands : register(u0);
        RWByteAddressBuffer DrawCount : register(u1);
        RWStructuredBuffer<float2> Columns : register(u2);
        [numthreads(4, 1, 1)]
        void CSMain(uint3 id : SV_DispatchThreadID)
        {
            Command command = { 6, 1, 0, 0, id.x };
            Commands[id.x] = command;
            Columns[id.x] = float2(-1 + id.x * 0.5, 0.5);
            if (id.x == 0) DrawCount.Store(0, Draws);
        }
        """;

    private readonly WindowsPlatform _platform = new();
    private readonly IWindow _window;
    private readonly IGraphicsDevice _graphics;

    public D3D12ComputeTests()
    {
        _window = _platform.CreateWindow(new WindowConfiguration("FORGELINE Compute Test", 64, 64));
        // Without the optional debug layer of Windows the tests still run, only with fewer checks.
        _graphics = GraphicsDeviceFactory.CreateForWindow(_window, new()
        {
            ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = true, EnableGpuValidation = true
        });
    }

    public void Dispose()
    {
        try
        {
            _graphics.WaitForIdle();
            Assert.Equal(0, _graphics.Diagnostics.Debug.ErrorCount);
            Assert.Equal(0, _graphics.Diagnostics.Debug.WarningCount);
        }
        finally
        {
            // Validation belongs to the process. A device that stays behind makes every later test fail as well.
            _graphics.Dispose();
            _window.Dispose();
            _platform.Dispose();
        }
    }

    [Fact]
    public void DispatchReadsAndWritesBuffersInTheOrderOfTheCalls()
    {
        using IGraphicsComputePipeline fill = Pipeline(Fill, new(Empty) { ConstantCount = 2, BufferCount = 2, WritableBufferCount = 1 });
        using IGraphicsBuffer source = Upload<uint>([9, 9, 1, 2, 3, 4, 5, 6, 7, 8]);
        using IGraphicsBuffer raw = Upload<uint>([10, 20, 30, 40]);
        using IGraphicsBuffer target = Writable(16);
        using IGraphicsBuffer second = Writable(16);
        uint[] values = Run(context =>
        {
            context.ClearBuffer(target, 100);
            context.ClearBuffer(second);
            context.SetComputePipeline(fill);
            context.SetComputeConstants([4, 1000]);
            context.SetComputeBuffer(0, source, offsetInBytes: 8);
            context.SetComputeBuffer(1, raw);
            context.SetComputeWritableBuffer(0, target);
            context.Dispatch(1);
            context.Dispatch(1);
            // The first result is now an input.
            context.SetComputeConstants([3, 0]);
            context.SetComputeBuffer(1, target);
            context.SetComputeWritableBuffer(0, second);
            context.Dispatch(1);
            context.Dispatch(0);
        }, (target, 16), (second, 16));
        uint[] once = [2 + 10 + 1000, 12 + 20 + 1000, 30 + 30 + 1000, 56 + 40 + 1000];
        uint[] twice = [.. once.Select(value => 100 + 2 * value)];
        Assert.Equal([.. twice, 2 + twice[0], 12 + twice[1], 30 + twice[2], 0], values);
    }

    // Adds up the lights of a place twice: through the lists as every material does, and over all lights.
    private const string AddLights = """
        ByteAddressBuffer Source : register(t1);
        RWByteAddressBuffer Target : register(u0);
        float3 Add(LocalLight light, float3 position)
        {
            float3 way = light.Position - position;
            float share = dot(way, way) / (light.Radius * light.Radius);
            return share < 1 ? light.Color * (LocalLightFade(share) * LocalLightVisibility(light, position)) : 0;
        }
        [numthreads(32, 1, 1)]
        void CSMain(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= Places) return;
            float3 position = asfloat(Source.Load3(id.x * 12)), listed = 0, all = 0;
            LocalLight light;
            LocalLightWalk walk = FindLocalLights(position);
            uint steps = 0;
            [loop] while (NextLocalLight(walk, light)) { listed += Add(light, position); steps++; }
            [loop] for (uint i = 0; i < (uint)LocalLightSlices.z; i++)
            {
                LocalLightWalk one = (LocalLightWalk)0;
                one.Group = i / 32;
                one.Bits = 1u << (i % 32);
                NextLocalLight(one, light);
                all += Add(light, position);
            }
            Target.Store4(id.x * 32, asuint(float4(listed, steps)));
            Target.Store4(id.x * 32 + 16, asuint(float4(all, 0)));
        }
        """;

    [Theory]
    [InlineData(1, 11)]
    [InlineData(1024, 12)]
    public void LightClustersGiveTheSameLightAsADirectCalculation(int count, int seed)
    {
        var (frame, view) = LocalLightClusterTests.Create(count, seed);
        for (int i = 0; i < Math.Min(count, GraphicsLocalLightSettings.MaximumShadows); i++)
            frame.AddShadow(i, .75f, [new(frame.Lights[i].Position + new Vector3(frame.Lights[i].Radius * .4f, 0, 0), 2, Vector2.UnitX, new(1, 3))]);
        Vector3[] places = [.. LocalLightClusterTests.VisiblePlaces(frame, view, count == 1 ? 400 : 3, seed)];
        byte[] lights = new byte[GraphicsLocalLightFrame.UploadBytes];
        frame.WriteLists(lights);
        float[] header = new float[GraphicsLocalLightFrame.HeaderBytes / 4];
        frame.WriteHeader(header);
        float[] sorting = new float[GraphicsLocalLightFrame.DispatchBytes / 4];
        frame.WriteDispatch(sorting, marks: false);
        uint[] constants = MemoryMarshal.Cast<float, uint>(header).ToArray();
        string lookup = Text("LocalLightFrame.hlsli") + "cbuffer Constants : register(b0) { LOCAL_LIGHT_FRAME uint Places; };\n" +
            Text("LocalLightLists.hlsli").Replace("register(t0, space3)", "register(t0)", StringComparison.Ordinal);
        using IGraphicsComputePipeline enter = LocalLightClusters.CreatePipeline(_graphics);
        using IGraphicsComputePipeline add = Pipeline(lookup + AddLights, new(Empty) { ConstantCount = constants.Length + 1, BufferCount = 2, WritableBufferCount = 1 });
        using IGraphicsBuffer upload = Upload<byte>(lights);
        using IGraphicsBuffer source = Upload<Vector3>(places);
        using IGraphicsBuffer lists = Writable(GraphicsLocalLightFrame.ByteCount);
        using IGraphicsBuffer target = Writable(places.Length * 32);
        float[] values = MemoryMarshal.Cast<uint, float>(Run(context =>
        {
            context.ClearBuffer(lists);
            context.CopyBuffer(upload, lists, GraphicsLocalLightFrame.UploadBytes);
            context.SetComputePipeline(enter);
            context.SetComputeConstants(MemoryMarshal.Cast<float, uint>(sorting));
            context.SetComputeWritableBuffer(0, lists);
            context.Dispatch((count + LocalLightClusters.GroupSize - 1) / LocalLightClusters.GroupSize);
            context.SetComputePipeline(add);
            context.SetComputeConstants([.. constants, (uint)places.Length]);
            context.SetComputeBuffer(0, lists);
            context.SetComputeBuffer(1, source);
            context.SetComputeWritableBuffer(0, target);
            context.Dispatch((places.Length + 31) / 32);
        }, (target, places.Length * 32))).ToArray();
        double steps = 0;
        for (int i = 0; i < places.Length; i++)
        {
            Assert.Equal(values[(i * 8 + 4)..(i * 8 + 7)], values[(i * 8)..(i * 8 + 3)]);
            steps += values[i * 8 + 3];
        }
        Assert.Contains(values, value => value > 0);
        Assert.InRange(steps / places.Length, 1, Math.Max(1, count / 5));
    }

    private static string Text(string name) => GraphicsShaderText.Read(typeof(LocalLightClusters).Assembly, name);

    // The marks around a place: through the lists, and all of them.
    private const string CountMarks = """
        ByteAddressBuffer Source : register(t1);
        RWByteAddressBuffer Target : register(u0);
        bool Reaches(uint number, float3 position)
        {
            float4 mark = asfloat(LocalLightBuffer.Load4(SurfaceMarks + number * 48));
            return distance(mark.xyz, position) < mark.w;
        }
        [numthreads(32, 1, 1)]
        void CSMain(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= Places) return;
            float3 position = asfloat(Source.Load3(id.x * 12));
            float4 frame = asfloat(LocalLightBuffer.Load4(SurfaceMarkFrame));
            LocalLightWalk walk = FindInCluster(position, frame.xy, SurfaceMarkLists);
            uint number, listed = 0, all = 0, steps = 0, i;
            [loop] while (NextInCluster(walk, number)) { listed += Reaches(number, position) ? number + 1 : 0; steps++; }
            [loop] for (i = 0; i < (uint)frame.z; i++) all += Reaches(i, position) ? i + 1 : 0;
            Target.Store4(id.x * 16, uint4(listed, all, steps, LocalLightBuffer.Load(SurfaceMarkGround + 4)));
        }
        """;

    [Fact]
    public void EveryMarkIsInTheListsOfThePlacesThatItReachesBesideTheLights()
    {
        const int count = GraphicsSurfaceMarks.MaximumMarks;
        var (balls, view) = LocalLightClusterTests.Create(count, 21);
        var (frame, _) = LocalLightClusterTests.Create(64, 22);
        foreach (GraphicsLocalLight ball in balls.Lights) frame.Marks.Add(new(ball.Position, ball.Radius, Vector3.UnitY, ball.Radius, 0, 0, 1, 0));
        using IGraphicsTexture ground = _graphics.CreateTexture(new(new(4, 4, GraphicsTextureFormat.Bc5Unorm, GraphicsTextureColorSpace.Linear, 1), [new(4, 4, 16, new byte[16])]));
        frame.Marks.BeginGround(-5, 7, 256);
        Assert.True(frame.Marks.SetGround(-4, 7, ground));
        Assert.False(frame.Marks.SetGround(-6, 7, ground));
        Vector3[] places = [.. LocalLightClusterTests.VisiblePlaces(balls, view, 3, 21)];
        byte[] data = new byte[GraphicsLocalLightFrame.UploadBytes];
        frame.WriteLists(data);
        float[] header = new float[GraphicsLocalLightFrame.HeaderBytes / 4], sorting = new float[GraphicsLocalLightFrame.DispatchBytes / 4];
        frame.WriteHeader(header);
        Assert.Equal(1, header[^1]);
        string lookup = Text("LocalLightFrame.hlsli") + "cbuffer Constants : register(b0) { LOCAL_LIGHT_FRAME uint Places; };\n" +
            Text("LocalLightLists.hlsli").Replace("register(t0, space3)", "register(t0)", StringComparison.Ordinal);
        using IGraphicsComputePipeline enter = LocalLightClusters.CreatePipeline(_graphics);
        using IGraphicsComputePipeline add = Pipeline(lookup + CountMarks, new(Empty) { ConstantCount = header.Length + 1, BufferCount = 2, WritableBufferCount = 1 });
        using IGraphicsBuffer upload = Upload<byte>(data);
        using IGraphicsBuffer source = Upload<Vector3>(places);
        using IGraphicsBuffer lists = Writable(GraphicsLocalLightFrame.ByteCount);
        using IGraphicsBuffer target = Writable(places.Length * 16);
        uint[] values = Run(context =>
        {
            context.ClearBuffer(lists);
            context.CopyBuffer(upload, lists, GraphicsLocalLightFrame.UploadBytes);
            context.SetComputePipeline(enter);
            foreach (bool marks in (bool[])[false, true])
            {
                frame.WriteDispatch(sorting, marks);
                context.SetComputeConstants(MemoryMarshal.Cast<float, uint>(sorting));
                context.SetComputeWritableBuffer(0, lists);
                context.Dispatch(((marks ? count : frame.Count) + LocalLightClusters.GroupSize - 1) / LocalLightClusters.GroupSize);
            }
            context.SetComputePipeline(add);
            context.SetComputeConstants([.. MemoryMarshal.Cast<float, uint>(header), (uint)places.Length]);
            context.SetComputeBuffer(0, lists);
            context.SetComputeBuffer(1, source);
            context.SetComputeWritableBuffer(0, target);
            context.Dispatch((places.Length + 31) / 32);
        }, (target, places.Length * 16));
        var clusters = new uint[GraphicsLocalLightFrame.ClusterBytes / 4];
        frame.WriteMarkClusters(clusters);
        double steps = 0;
        for (int i = 0; i < places.Length; i++)
        {
            Assert.Equal(values[i * 4 + 1], values[i * 4]);
            Assert.Equal((uint)ground.TableIndex + 1, values[i * 4 + 3]);
            steps += values[i * 4 + 2];
            // Frames that cannot compute get the same lists from the processor.
            int start = frame.MarkClusterAt(places[i]) * GraphicsLocalLightFrame.WordsPerCluster;
            Assert.Equal(values[i * 4 + 2], (uint)Enumerable.Range(1, GraphicsLocalLightFrame.WordsPerCluster - 1).Sum(word => BitOperations.PopCount(clusters[start + word])));
        }
        Assert.InRange(steps / places.Length, 1, count / 5);
    }

    [Fact]
    public void InvalidMarksAreRejected()
    {
        var marks = new GraphicsSurfaceMarks();
        GraphicsSurfaceMark good = new(Vector3.Zero, 2, Vector3.UnitY, 2, 0, 0, 1, 0);
        for (int i = 0; i < GraphicsSurfaceMarks.MaximumMarks; i++) marks.Add(good);
        Assert.Throws<InvalidOperationException>(() => marks.Add(good));
        marks.Clear();
        Assert.False(marks.Any);
        Assert.Throws<ArgumentException>(() => marks.Add(good with { Normal = Vector3.Zero }));
        Assert.Throws<ArgumentException>(() => marks.Add(good with { Reach = float.NaN }));
        Assert.Throws<ArgumentException>(() => marks.Add(good with { Strength = 2 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsLocalLightSettings(0) { Marks = GraphicsSurfaceMarks.MaximumMarks + 1 }.Validate());
        Assert.True(new GraphicsLocalLightSettings(0) { Marks = 1 }.HasLists);
    }

    [Fact]
    public void CountersStartAtTheirClearValueAndKeepItAcrossFrames()
    {
        using IGraphicsComputePipeline count = Pipeline(Count, new(Empty) { ConstantCount = 1, WritableBufferCount = 1 });
        using IGraphicsBuffer counter = Writable(8);
        void Add(IGraphicsCommandContext context, uint limit)
        {
            context.SetComputePipeline(count);
            context.SetComputeConstants([limit]);
            context.SetComputeWritableBuffer(0, counter);
            context.Dispatch(1);
        }
        Assert.Equal([12u, 7u], Run(context => { context.ClearBuffer(counter, 7); Add(context, 5); }, (counter, 8)));
        Assert.Equal([45u, 7u], Run(context => Add(context, 33), (counter, 8)));
    }

    [Theory]
    [InlineData(0u, 0u)]
    [InlineData(3u, 192u)]
    public void IndirectDispatchTakesItsSizeFromABuffer(uint groups, uint expected)
    {
        using IGraphicsComputePipeline count = Pipeline(Count, new(Empty) { ConstantCount = 1, WritableBufferCount = 1 });
        using IGraphicsBuffer counter = Writable(4);
        using IGraphicsBuffer arguments = Writable(16);
        using IGraphicsBuffer size = Upload<uint>([0, groups, 1, 1]);
        Assert.Equal([expected], Run(context =>
        {
            context.ClearBuffer(counter);
            context.CopyBuffer(size, arguments, 16);
            context.SetComputePipeline(count);
            context.SetComputeConstants([uint.MaxValue]);
            context.SetComputeWritableBuffer(0, counter);
            context.DispatchIndirect(arguments, offsetInBytes: 4);
        }, (counter, 4)));
    }

    [Theory]
    [InlineData(0u, 0)]
    [InlineData(2u, 2)]
    [InlineData(9u, 3)]
    public void IndirectDrawsFollowTheCountUpToTheMaximum(uint count, int expectedColumns)
    {
        using IGraphicsComputePipeline write = Pipeline(WriteDraws, new(Empty) { ConstantCount = 1, WritableBufferCount = 3 });
        using IGraphicsPipeline draw = ColumnPipeline();
        using IGraphicsBuffer corners = Upload<float>([0, -1, 0, 1, 1, 1, 1, -1]);
        using IGraphicsBuffer indices = Upload<ushort>([0, 1, 2, 0, 2, 3]);
        using IGraphicsBuffer commands = Writable(4 * GraphicsDrawIndexedArguments.SizeInBytes);
        using IGraphicsBuffer drawCount = Writable(4);
        using IGraphicsBuffer columns = Writable(32);
        byte[] picture = _graphics.CaptureFrame(new(0, 0, 0, 1), context =>
        {
            context.SetComputePipeline(write);
            context.SetComputeConstants([count]);
            context.SetComputeWritableBuffer(0, commands);
            context.SetComputeWritableBuffer(1, drawCount);
            context.SetComputeWritableBuffer(2, columns);
            context.Dispatch(1);
            context.SetPipeline(draw);
            context.SetVertexBuffer(corners, 8);
            context.SetVertexBuffer(columns, 8, inputSlot: 1);
            context.SetIndexBuffer(indices, GraphicsIndexFormat.SixteenBit);
            context.DrawIndexedIndirect(commands, 3, count: drawCount);
        });
        Assert.Equal(Enumerable.Range(0, 4).Select(column => column < expectedColumns), Columns(picture));
    }

    [Fact]
    public void IndirectDrawsWithoutACountUseEveryCommandOfTheRange()
    {
        using IGraphicsPipeline draw = ColumnPipeline();
        using IGraphicsBuffer corners = Upload<float>([0, -1, 0, 1, 1, 1, 0, -1, 1, 1, 1, -1]);
        using IGraphicsBuffer columns = Upload<float>([-1, .5f, -.5f, .5f, 0, .5f, .5f, .5f]);
        using IGraphicsBuffer commands = Upload<GraphicsDrawArguments>([new(6, 1, 0, 0), new(6, 1, 0, 1), new(6, 0, 0, 2), new(6, 1, 0, 3)]);
        byte[] picture = _graphics.CaptureFrame(new(0, 0, 0, 1), context =>
        {
            context.SetPipeline(draw);
            context.SetVertexBuffer(corners, 8);
            context.SetVertexBuffer(columns, 8, inputSlot: 1);
            context.DrawIndirect(commands, 3, offsetInBytes: GraphicsDrawArguments.SizeInBytes);
        });
        Assert.Equal([false, true, false, true], Columns(picture));
    }

    [Fact]
    public void OneIndirectCallCountsAsOneShadowDrawHoweverManyMeshesItHolds()
    {
        _graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        const int meshes = 600;
        Assert.True(meshes > _graphics.DirectionalShadows.MaximumDraws);
        using IGraphicsPipeline draw = _graphics.CreateGraphicsPipeline(new(
            Shader("float4 VSMain(float2 corner : POSITION) : SV_Position { return float4(corner, 0.5, 1); }", GraphicsShaderStage.Vertex, "VSMain"),
            Shader("void PSMain() { }", GraphicsShaderStage.Pixel, "PSMain"))
        {
            CullMode = GraphicsCullMode.None, DepthEnabled = true, TargetFormat = GraphicsFrameTargetFormat.Depth32Float,
            VertexElements = [new("POSITION", 0, GraphicsVertexElementFormat.Float2, 0)]
        });
        using IGraphicsBuffer corners = Upload<float>([0, -1, 0, 1, 1, 1]);
        using IGraphicsBuffer commands = Upload<GraphicsDrawArguments>([.. Enumerable.Repeat(new GraphicsDrawArguments(3, 1, 0, 0), meshes)]);
        _graphics.RenderFrame(new(0, 0, 0, 1), context =>
        {
            context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1));
            context.SetPipeline(draw);
            context.SetVertexBuffer(corners, 8);
            for (int i = 0; i < _graphics.DirectionalShadows.MaximumDraws; i++) context.DrawIndirect(commands, i == 0 ? meshes : 1);
            Assert.Throws<InvalidOperationException>(() => context.DrawIndirect(commands));
            context.EndDirectionalShadowPass();
            context.BeginPass(GraphicsFramePass.Overlay);
        });
        Assert.Equal(_graphics.DirectionalShadows.MaximumDraws, _graphics.Diagnostics.DirectionalShadows!.Value.DrawCalls);
    }

    [Theory]
    [InlineData(GraphicsWritableTextureFormat.Rgba8Unorm)]
    [InlineData(GraphicsWritableTextureFormat.Rgba16Float)]
    public void TexturesAreWrittenCopiedAndDrawn(GraphicsWritableTextureFormat format)
    {
        using IGraphicsComputePipeline write = Pipeline(WriteTexture, new(Empty) { WritableTextureCount = 1 });
        using IGraphicsWritableTexture texture = _graphics.CreateWritableTexture(new(4, 4, format));
        using IGraphicsPipeline draw = _graphics.CreateGraphicsPipeline(new(
            Shader("void VSMain(uint id : SV_VertexID, out float4 position : SV_Position, out float2 place : PLACE) { place = float2(id == 1 ? 8 : 0, id == 2 ? -4 : 4); position = float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1); }", GraphicsShaderStage.Vertex, "VSMain"),
            Shader("Texture2D<float4> Color : register(t0); float4 PSMain(float4 position : SV_Position, float2 place : PLACE) : SV_Target0 { return Color.Load(int3(place, 0)); }", GraphicsShaderStage.Pixel, "PSMain"))
        { CullMode = GraphicsCullMode.None, PixelTextureCount = 1 });
        using IGraphicsBuffer copy = _graphics.CreateBuffer(new((ulong)texture.Description.CopyBytes(0) + 512, GraphicsBufferMemory.Readback));
        byte[] picture = _graphics.CaptureFrame(new(0, 0, 0, 1), context =>
        {
            context.SetComputePipeline(write);
            context.SetComputeWritableTexture(0, texture);
            context.Dispatch(4, 4);
            context.CopyTexture(texture, 0, copy, 512);
            context.SetPipeline(draw);
            context.SetPixelTexture(0, texture);
            context.Draw(3);
        });
        _graphics.WaitForIdle();
        var row = new byte[16];
        copy.GetData(row.AsSpan(), 512 + 3 * texture.Description.CopyRowPitch(0));
        if (format == GraphicsWritableTextureFormat.Rgba8Unorm) Assert.Equal([64, 191, 128, 255], row[4..8]);
        else Assert.Equal([(Half).25f, (Half).75f, (Half).5f, (Half)1f], MemoryMarshal.Cast<byte, Half>(row)[4..8].ToArray());
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
            {
                int pixel = Pixel((x + .5f) / 4, (y + .5f) / 4);
                Assert.InRange(picture[pixel], x * 64 - 1, x * 64);
                Assert.InRange(picture[pixel + 1], y * 64 - 1, y * 64);
            }
    }

    [Theory]
    [InlineData(16, 16, false)]
    [InlineData(37, 21, false)]
    [InlineData(37, 21, true)]
    [InlineData(5, 1, true)]
    public void DepthPyramidKeepsTheFarthestDepthOfEveryArea(int width, int height, bool farthestIsSmallest)
    {
        const string random = """
            RWTexture2D<float> Target : register(u0, space1);
            [numthreads(1, 1, 1)]
            void CSMain(uint3 id : SV_DispatchThreadID) { Target[id.xy] = ((id.x * 7919 + id.y * 104729 + id.x * id.y * 31) % 1009) / 1009.0; }
            """;
        using IGraphicsComputePipeline fill = Pipeline(random, new(Empty) { WritableTextureCount = 1 });
        using var pyramid = new DepthPyramid(_graphics);
        var description = new GraphicsWritableTextureDescription(width, height, GraphicsWritableTextureFormat.R32Float,
            GraphicsWritableTextureDescription.FullMipCount(width, height));
        using IGraphicsWritableTexture depth = _graphics.CreateWritableTexture(description);
        IGraphicsBuffer[] copies = [.. Enumerable.Range(0, description.MipCount).Select(mip =>
            _graphics.CreateBuffer(new((ulong)description.CopyBytes(mip), GraphicsBufferMemory.Readback)))];
        // The second frame starts with the states that the first one left.
        for (int frame = 0; frame < 2; frame++)
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.SetComputePipeline(fill);
                context.SetComputeWritableTexture(0, depth);
                context.Dispatch(width, height);
                pyramid.Build(context, depth, farthestIsSmallest);
                for (int mip = 0; mip < copies.Length; mip++) context.CopyTexture(depth, mip, copies[mip]);
            });
        _graphics.WaitForIdle();
        float[,] expected = Read(0);
        for (int mip = 1; mip < description.MipCount; mip++)
        {
            expected = Halve(expected, farthestIsSmallest);
            Assert.Equal(expected, Read(mip));
        }
        foreach (IGraphicsBuffer copy in copies) copy.Dispose();

        float[,] Read(int mip)
        {
            var values = new float[description.MipHeight(mip), description.MipWidth(mip)];
            for (int y = 0; y < values.GetLength(0); y++)
                copies[mip].GetData(MemoryMarshal.CreateSpan(ref values[y, 0], values.GetLength(1)), y * description.CopyRowPitch(mip));
            return values;
        }
    }

    [Fact]
    public void MistakesAreReportedBeforeTheyReachTheGraphicsCard()
    {
        using IGraphicsComputePipeline fill = Pipeline(Fill, new(Empty) { ConstantCount = 2, BufferCount = 2, WritableBufferCount = 1 });
        using IGraphicsPipeline draw = ColumnPipeline();
        using IGraphicsBuffer upload = Upload<uint>([1, 2, 3, 4]);
        using IGraphicsBuffer target = Writable(16);
        using IGraphicsBuffer readback = _graphics.CreateBuffer(new(16, GraphicsBufferMemory.Readback));
        Assert.Throws<ArgumentException>(() => _graphics.CreateBuffer(new(16, GraphicsBufferMemory.Upload) { Writable = true }));
        Assert.Throws<ArgumentOutOfRangeException>(() => _graphics.CreateBuffer(new(6) { Writable = true }));
        Assert.Throws<ArgumentOutOfRangeException>(() => _graphics.CreateWritableTexture(new(4, 4, GraphicsWritableTextureFormat.R32Float, 4)));
        Assert.Throws<ArgumentException>(() => _graphics.CreateComputePipeline(new(Shader("float4 PSMain() : SV_Target0 { return 1; }", GraphicsShaderStage.Pixel, "PSMain"))));
        Assert.Throws<InvalidOperationException>(() => target.GetData(new uint[1].AsSpan()));
        _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            Assert.Throws<InvalidOperationException>(() => context.Dispatch(1));
            Assert.Throws<ArgumentException>(() => context.ClearBuffer(upload));
            Assert.Throws<InvalidOperationException>(() => context.DrawIndirect(upload));
            context.SetComputePipeline(fill);
            Assert.Throws<ArgumentException>(() => context.SetComputeConstants([1]));
            Assert.Throws<InvalidOperationException>(() => context.Dispatch(1));
            context.SetComputeConstants([4, 0]);
            Assert.Throws<ArgumentOutOfRangeException>(() => context.SetComputeBuffer(2, upload));
            Assert.Throws<ArgumentException>(() => context.SetComputeBuffer(0, upload, 2));
            Assert.Throws<ArgumentException>(() => context.SetComputeBuffer(0, readback));
            Assert.Throws<ArgumentException>(() => context.SetComputeWritableBuffer(0, upload));
            context.SetComputeBuffer(0, upload);
            Assert.Throws<InvalidOperationException>(() => context.Dispatch(1));
            context.SetComputeBuffer(1, target);
            context.SetComputeWritableBuffer(0, target);
            Assert.Throws<InvalidOperationException>(() => context.Dispatch(1));
            Assert.Throws<ArgumentOutOfRangeException>(() => context.Dispatch(-1));
            Assert.Throws<ArgumentException>(() => context.DispatchIndirect(upload, 8));
            Assert.Throws<ArgumentException>(() => context.CopyBuffer(target, upload, 4));
            Assert.Throws<ArgumentOutOfRangeException>(() => context.CopyBuffer(upload, target, 20));
            Assert.Throws<InvalidOperationException>(() => context.SetVertexConstants([1]));
            context.SetPipeline(draw);
            Assert.Throws<InvalidOperationException>(() => context.Dispatch(1));
            Assert.Throws<ArgumentOutOfRangeException>(() => context.DrawIndirect(upload, 0));
            Assert.Throws<ArgumentException>(() => context.DrawIndirect(upload, 2));
        });
    }

    [Fact]
    public void ReleasedComputeResourcesSurviveTheirFrameAndReturnTheirViews()
    {
        int before = _graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed;
        for (int frame = 0; frame < 6; frame++)
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                using IGraphicsComputePipeline write = Pipeline(WriteTexture, new(Empty) { WritableTextureCount = 1 });
                using IGraphicsWritableTexture texture = _graphics.CreateWritableTexture(new(8, 8, GraphicsWritableTextureFormat.Rgba8Unorm, 4));
                using IGraphicsBuffer buffer = Writable(64);
                context.ClearBuffer(buffer);
                context.SetComputePipeline(write);
                context.SetComputeWritableTexture(0, texture, 1);
                context.Dispatch(4, 4);
            });
        _graphics.WaitForIdle();
        Assert.Equal(before, _graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed);
        Assert.Equal(0, _graphics.Diagnostics.Resources.WorkDescriptorsUsed);
        Assert.Equal(0, _graphics.Diagnostics.Health.LiveResourceCount);
    }

    // The shader of the description is replaced by the compiled one.
    private static GraphicsShaderBytecode Empty { get; } = Shader("[numthreads(1, 1, 1)] void CSMain() { }", GraphicsShaderStage.Compute, "CSMain");

    private IGraphicsComputePipeline Pipeline(string source, GraphicsComputePipelineDescription description) =>
        _graphics.CreateComputePipeline(description with { Shader = Shader(source, GraphicsShaderStage.Compute, "CSMain") });

    private IGraphicsPipeline ColumnPipeline() => _graphics.CreateGraphicsPipeline(new(
        Shader("float4 VSMain(float2 corner : POSITION, float2 column : COLUMN) : SV_Position { return float4(column.x + corner.x * column.y, corner.y, 0, 1); }", GraphicsShaderStage.Vertex, "VSMain"),
        Shader("float4 PSMain() : SV_Target0 { return 1; }", GraphicsShaderStage.Pixel, "PSMain"))
    {
        CullMode = GraphicsCullMode.None,
        VertexElements = [new("POSITION", 0, GraphicsVertexElementFormat.Float2, 0),
            new("COLUMN", 0, GraphicsVertexElementFormat.Float2, 0) { InputSlot = 1, InputRate = GraphicsVertexInputRate.PerInstance, InstanceStepRate = 1 }]
    });

    private static GraphicsShaderBytecode Shader(string source, GraphicsShaderStage stage, string entry) => GraphicsShaders.Default.Compile(source, stage, entry, "ComputeTest.hlsl");

    private bool[] Columns(byte[] picture) =>
        [.. Enumerable.Range(0, 4).Select(column => picture[Pixel((column + .5f) / 4, .5f)] == 255)];

    // The window system may refuse the requested size.
    private int Pixel(float x, float y)
    {
        GraphicsSurfaceInfo surface = _graphics.Diagnostics.Surface;
        return ((int)(y * surface.Height) * surface.Width + (int)(x * surface.Width)) * 4;
    }

    private IGraphicsBuffer Writable(int sizeInBytes) => _graphics.CreateBuffer(new((ulong)sizeInBytes) { Writable = true });

    private IGraphicsBuffer Upload<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        IGraphicsBuffer buffer = _graphics.CreateBuffer(new((ulong)MemoryMarshal.AsBytes(values).Length, GraphicsBufferMemory.Upload));
        buffer.SetData(values);
        return buffer;
    }

    // Records one frame and returns the given buffers behind each other.
    private uint[] Run(Action<IGraphicsCommandContext> record, params (IGraphicsBuffer Buffer, int Bytes)[] results)
    {
        int total = results.Sum(result => result.Bytes);
        using IGraphicsBuffer copy = _graphics.CreateBuffer(new((ulong)total, GraphicsBufferMemory.Readback));
        _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            record(context);
            int offset = 0;
            foreach (var (buffer, bytes) in results)
            {
                context.CopyBuffer(buffer, copy, bytes, targetOffsetInBytes: offset);
                offset += bytes;
            }
        });
        _graphics.WaitForIdle();
        var values = new uint[total / 4];
        copy.GetData(values.AsSpan());
        return values;
    }

    private static float[,] Halve(float[,] source, bool smallest)
    {
        int height = source.GetLength(0), width = source.GetLength(1);
        var target = new float[Math.Max(1, height / 2), Math.Max(1, width / 2)];
        for (int y = 0; y < target.GetLength(0); y++)
            for (int x = 0; x < target.GetLength(1); x++)
            {
                int endY = y == target.GetLength(0) - 1 ? height : y * 2 + 2, endX = x == target.GetLength(1) - 1 ? width : x * 2 + 2;
                float value = source[y * 2, x * 2];
                for (int row = y * 2; row < endY; row++)
                    for (int column = x * 2; column < endX; column++)
                        value = smallest ? Math.Min(value, source[row, column]) : Math.Max(value, source[row, column]);
                target[y, x] = value;
            }
        return target;
    }
}
