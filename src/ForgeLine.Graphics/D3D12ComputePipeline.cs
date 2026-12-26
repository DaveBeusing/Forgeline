using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

internal sealed class D3D12ComputePipeline : IGraphicsComputePipeline
{
    private readonly ID3D12RootSignature _rootSignature;
    private readonly ID3D12PipelineState _pipelineState;

    internal D3D12ComputePipeline(D3D12GraphicsDevice owner, GraphicsComputePipelineDescription description,
        ID3D12RootSignature rootSignature, ID3D12PipelineState pipelineState)
    {
        Owner = owner;
        Description = description;
        _rootSignature = rootSignature;
        _pipelineState = pipelineState;
        Lifetime = owner.RegisterResource(() =>
        {
            pipelineState.Dispose();
            rootSignature.Dispose();
        });
    }

    public GraphicsComputePipelineDescription Description { get; }
    internal D3D12GraphicsDevice Owner { get; }
    internal GraphicsResourceRetirement.Resource Lifetime { get; }
    internal ID3D12RootSignature RootSignature { get { Lifetime.ThrowIfDisposed(); return _rootSignature; } }
    internal ID3D12PipelineState PipelineState { get { Lifetime.ThrowIfDisposed(); return _pipelineState; } }

    // The parameters of the root signature, in this order.
    internal uint BufferParameter(int slot) => (uint)((Description.ConstantCount > 0 ? 1 : 0) + slot);
    internal uint WritableBufferParameter(int slot) => BufferParameter(Description.BufferCount + slot);
    internal uint TextureParameter(int slot) => WritableBufferParameter(Description.WritableBufferCount + slot);
    internal uint WritableTextureParameter(int slot) => TextureParameter(Description.TextureCount + slot);

    public void Dispose() => Owner.RetireResource(Lifetime);
}
