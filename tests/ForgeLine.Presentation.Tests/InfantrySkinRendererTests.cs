using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class InfantrySkinRendererTests
{
    [Fact]
    public void ThousandsOfFiguresSharePoseUploadsAndShadowColorAndRemainBounded()
    {
        RuntimeMeshVertex[] vertices=[new(.1f,0,0,0,1,0,0,0,1,0,0,1),new(0,.1f,0,0,1,0,0,0,1,0,0,1),new(0,0,.1f,0,1,0,0,0,1,0,0,1)];
        var data=new RuntimeMeshData(RuntimeMeshAttributes.Normal|RuntimeMeshAttributes.Uv0|RuntimeMeshAttributes.Tangent,vertices,[0,1,2],[],[new(0,3,-1)]);
        SkinJoint[] joints=[new("root",-1,Vector3.Zero,Quaternion.Identity,Matrix4x4.Identity)];
        var skin=new RuntimeSkinData(data,joints,Enumerable.Repeat(new SkinInfluence(0,0,0,0,new(1,0,0,0)),3).ToArray(),[]);
        var names=new[]{"idle","walk","run","aim","fire","reload","hit","suppression","death","cover","pinned","crouch_fire","crouch_walk"};
        var clips=names.Select(name=>new RuntimeAnimationData(name,[new AnimationNode("root",-1)],
            [new AnimationChannel(0,AnimationPath.Translation,AnimationInterpolation.Linear,[0,1],[Vector4.Zero,new(.1f,0,0,0)])],RuntimeSkinData.RigSignature(joints)));
        var device=new FakeDevice();var bindVertex=device.CreateBuffer(new(144,GraphicsBufferMemory.Upload));var index=device.CreateBuffer(new(12,GraphicsBufferMemory.Upload));
        var mesh=new RuntimeMeshBuffers(bindVertex,index,48,3,data.Attributes,default,false,false,1){Skin=new(skin,clips)};
        using(var cache=new SkinFrameCache(device))
        {
            var pose=new InfantryAnimationPose(true,InfantryAction.Walk,.5,true);var id=AssetId.Parse("unit.test.infantry");
            cache.Begin(0,true);var first=cache.Resolve(id,mesh,pose,1,out int variant);Assert.Equal(0,variant);
            for(int i=0;i<4000;i++)Assert.Same(first.VertexBuffer,cache.Resolve(id,mesh,pose,1,out _).VertexBuffer);
            Assert.Equal(1,cache.EvaluatedPoses);Assert.Equal(144,cache.ResidentBytes);
            cache.Begin(0,false);Assert.Same(first.VertexBuffer,cache.Resolve(id,mesh,pose,1,out _).VertexBuffer);Assert.Equal(1,cache.EvaluatedPoses);
            Assert.Same(mesh.VertexBuffer,cache.Resolve(id,mesh,pose,0,out _).VertexBuffer);
            for(int i=0;i<40;i++)cache.Resolve(id,mesh,pose with{Phase=i/48.0},1,out _);
            Assert.Equal(SkinFrameCache.SharedVariants,cache.EvaluatedPoses);Assert.True(cache.ApproximatedPoses>0);
            // Actions that are not drawn yet still get their own pose, up to the fixed limit.
            foreach(var action in Enum.GetValues<InfantryAction>())Assert.NotSame(mesh.VertexBuffer,cache.Resolve(id,mesh,pose with{Action=action},1,out _).VertexBuffer);
            Assert.Equal(SkinFrameCache.MaximumVariants,cache.EvaluatedPoses);Assert.Equal(0,cache.StaticFallbacks);
            Assert.Same(mesh.VertexBuffer,cache.Resolve(AssetId.Parse("unit.test.other"),mesh,pose,1,out _).VertexBuffer);Assert.Equal(1,cache.StaticFallbacks);
            var other=first.VertexBuffer;cache.Begin(1,false);Assert.NotSame(other,cache.Resolve(id,mesh,pose,1,out _).VertexBuffer);
            cache.Begin(0,false);Assert.Same(other,cache.Resolve(id,mesh,pose,1,out _).VertexBuffer);
            Assert.Throws<ArgumentOutOfRangeException>(()=>cache.Begin(4,false));
        }
        Assert.All(device.Buffers.Skip(2),b=>Assert.True(b.Disposed));Assert.False(((FakeBuffer)bindVertex).Disposed);Assert.False(((FakeBuffer)index).Disposed);
        mesh.Dispose();Assert.All(device.Buffers,b=>Assert.True(b.Disposed));
    }
    [Fact]
    public void BlendedPoseLiesBetweenBothActionsAndIsSharedBySquadsThatChangeTogether()
    {
        var device = new FakeDevice();
        using var mesh = CreateMesh(device, 0.6f);
        using var cache = new SkinFrameCache(device);
        var id = AssetId.Parse("unit.test.infantry");
        cache.Begin(0, false);
        float X(InfantryAnimationPose pose) => MemoryMarshal.Cast<byte, RuntimeMeshVertex>(
            Assert.IsType<FakeBuffer>(cache.Resolve(id, mesh, pose, 1, out _).VertexBuffer).Upload)[1].X;
        var pinned = new InfantryAnimationPose(true, InfantryAction.Pinned, 1, false) { From = InfantryAction.Walk, FromPhase = 0, FromLoop = true };
        Assert.Equal(.6f, X(pinned), 3);
        Assert.Equal(.4f, X(pinned with { FromShare = 1 / 3d }), 3);
        Assert.Equal(.2f, X(pinned with { FromShare = 2 / 3d }), 3);
        int evaluated = cache.EvaluatedPoses;
        X(pinned with { FromShare = .7, FromPhase = .1 });
        Assert.Equal(evaluated, cache.EvaluatedPoses);
    }
    [Fact]
    public void RetainedPoseCrossesFrameSlotsWithoutSharingUploadsAndAssetReplacementInvalidatesIt()
    {
        var device = new FakeDevice();
        using var mesh = CreateMesh(device, 0.1f);
        using var replacement = CreateMesh(device, 0.8f);
        using var cache = new SkinFrameCache(device);
        var id = AssetId.Parse("unit.test.infantry");
        var pose = new InfantryAnimationPose(true, InfantryAction.Walk, 0.5, true);
        cache.Begin(0, false);
        var first = cache.Resolve(id, mesh, pose, 1, out _);
        var firstUpload = Assert.IsType<FakeBuffer>(first.VertexBuffer);
        Assert.Equal(1, firstUpload.UploadCount);
        Assert.Equal(1, cache.DeformationEvaluations);
        byte[] original = firstUpload.Upload.ToArray();

        cache.Begin(1, false);
        var second = cache.Resolve(id, mesh, pose, 1, out _);
        var secondUpload = Assert.IsType<FakeBuffer>(second.VertexBuffer);
        Assert.NotSame(firstUpload, secondUpload);
        Assert.Equal(original, secondUpload.Upload);
        Assert.Equal(1, secondUpload.UploadCount);
        Assert.Equal(0, cache.DeformationEvaluations);
        Assert.Equal(1, cache.ReusedPoses);
        Assert.Equal(1, firstUpload.UploadCount);

        cache.Begin(0, false);
        Assert.Same(firstUpload, cache.Resolve(id, mesh, pose with { Phase = 0.50001 }, 1, out _).VertexBuffer);
        Assert.Equal(1, firstUpload.UploadCount);
        Assert.Equal(1, cache.ReusedUploads);
        Assert.Equal(0, cache.DeformationEvaluations);

        cache.Begin(0, false);
        var changed = cache.Resolve(id, replacement, pose, 1, out _);
        Assert.Equal(1, cache.DeformationEvaluations);
        Assert.False(original.AsSpan().SequenceEqual(Assert.IsType<FakeBuffer>(changed.VertexBuffer).Upload));
        // Replacing the current slot cannot write into a different in-flight slot.
        Assert.Equal(original, secondUpload.Upload);
        Assert.Equal(1, secondUpload.UploadCount);
        Assert.False(secondUpload.Disposed);

        cache.Begin(1, false);
        cache.Resolve(id, mesh, pose with { Phase = 0.75 }, 1, out _);
        Assert.Equal(1, cache.DeformationEvaluations);
        Assert.Equal(2, secondUpload.UploadCount);
        Assert.False(original.AsSpan().SequenceEqual(secondUpload.Upload));
    }

    private static RuntimeMeshBuffers CreateMesh(FakeDevice device, float translation)
    {
        RuntimeMeshVertex[] vertices =
        [new(.1f, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1),
         new(0, .1f, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1),
         new(0, 0, .1f, 0, 1, 0, 0, 0, 1, 0, 0, 1)];
        var data = new RuntimeMeshData(RuntimeMeshAttributes.Normal | RuntimeMeshAttributes.Uv0 | RuntimeMeshAttributes.Tangent,
            vertices, [0, 1, 2], [], [new(0, 3, -1)]);
        SkinJoint[] joints = [new("root", -1, Vector3.Zero, Quaternion.Identity, Matrix4x4.Identity)];
        var skin = new RuntimeSkinData(data, joints,
            Enumerable.Repeat(new SkinInfluence(0, 0, 0, 0, new(1, 0, 0, 0)), 3).ToArray(), []);
        string[] names = ["idle", "walk", "run", "aim", "fire", "reload", "hit", "suppression", "death", "cover", "pinned", "crouch_fire", "crouch_walk"];
        var clips = names.Select(name => new RuntimeAnimationData(name, [new AnimationNode("root", -1)],
            [new AnimationChannel(0, AnimationPath.Translation, AnimationInterpolation.Linear, [0, 1],
                [Vector4.Zero, new(translation, 0, 0, 0)])], RuntimeSkinData.RigSignature(joints)));
        return new RuntimeMeshBuffers(device.CreateBuffer(new(144, GraphicsBufferMemory.Upload)),
            device.CreateBuffer(new(12, GraphicsBufferMemory.Upload)), 48, 3, data.Attributes, default, false, false, 1)
            { Skin = new(skin, clips) };
    }

    private sealed class FakeDevice : IGraphicsDevice
    {
        public List<FakeBuffer> Buffers { get; } = [];
        public GraphicsDiagnostics Diagnostics => throw new NotSupportedException();
        public IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description) => new FakePipeline(description);
        public IGraphicsBuffer CreateBuffer(GraphicsBufferDescription description) { var buffer = new FakeBuffer(description); Buffers.Add(buffer); return buffer; }
        public IGraphicsTexture CreateTexture(GraphicsTextureData texture) => new FakeTexture(texture.Description);
        public void RenderFrame(GraphicsColor color, Action<IGraphicsCommandContext>? commands = null) => throw new NotSupportedException();
        public void Resize(int width, int height) { }
        public void WaitForIdle() { }
        public void Dispose() { }
    }
    private sealed class FakeBuffer(GraphicsBufferDescription description) : IGraphicsBuffer
    {
        public GraphicsBufferDescription Description => description;
        public byte[] Upload { get; private set; } = [];
        public bool Disposed { get; private set; }
        public int UploadCount { get; private set; }
        public void SetData<T>(ReadOnlySpan<T> data, int offsetInBytes = 0) where T : unmanaged
        {
            UploadCount++;
            Upload = MemoryMarshal.AsBytes(data).ToArray();
        }
        public void Dispose() => Disposed = true;
    }
    private sealed class FakePipeline(GraphicsPipelineDescription description) : IGraphicsPipeline
    { public GraphicsPipelineDescription Description => description; public void Dispose() { } }
    private sealed class FakeTexture(GraphicsTextureDescription description) : IGraphicsTexture
    { public GraphicsTextureDescription Description => description; public void Dispose() { } }
    private sealed class FakeContext : IGraphicsCommandContext
    {
        public int Width => 1920; public int Height => 1080; public int FrameIndex => 0;
        public int Instances { get; private set; }
        public FakeBuffer? InstanceBuffer { get; private set; }
        public void SetViewport(float x, float y, float width, float height) { }
        public void SetScissor(int left, int top, int right, int bottom) { }
        public void SetPipeline(IGraphicsPipeline pipeline) { }
        public void SetVertexBuffer(IGraphicsBuffer buffer, int strideInBytes, int offsetInBytes = 0, int inputSlot = 0) { if (inputSlot == 1) InstanceBuffer = (FakeBuffer)buffer; }
        public void SetIndexBuffer(IGraphicsBuffer buffer, GraphicsIndexFormat format, int offsetInBytes = 0) { }
        public void SetVertexConstants(ReadOnlySpan<float> values) { }
        public void SetPixelTexture(int slot, IGraphicsTexture texture) { }
        public void Draw(int vertexCount, int startVertex = 0) { }
        public void DrawIndexed(int indexCount, int startIndex = 0, int baseVertex = 0) { }
        public void DrawIndexedInstanced(int indexCount, int instanceCount, int startIndex = 0, int baseVertex = 0, int startInstance = 0) => Instances += instanceCount;
    }
}
